using System;
using System.Collections.Generic;
using Hybridizer.Runtime.CUDAImports;
using InFine.QuantFinance.ClosedForm;
using InFine.QuantFinance.Models.Concepts;
using InFine.QuantFinance.Models.Diffusion;
using InFine.QuantFinance.Payoffs.Concepts;
using InFine.QuantFinance.Payoffs.Equity;
using InFine.QuantFinance.Random;
using InFine.QuantFinance.Random.QuasiRandom;
using InFine.QuantFinance.Scheduling;
using InFine.QuantFinance.TestSupport;
using InFine.QuantFinance.Volatility;
using Xunit;
using Xunit.Abstractions;

namespace InFine.QuantFinance.Coherence.Tests
{
    /// <summary>
    /// Dupire local volatility through the Monte Carlo kernels: <see cref="LocalVolatilityGrid"/> read by
    /// <see cref="EquityDiffusion{Volatility,Rate,LogSpot,Brownian,Schedule}"/> (via <see cref="LocalVolatilityDiffusion{Rate,LogSpot,Brownian,Schedule}"/>),
    /// then the <see cref="EuropeanCallOption{Discounting,Spot,Schedule,Premium}"/> payoff kernel.
    /// <para>
    /// The main check reprices European options on an arbitrage-free SSVI surface: the Monte Carlo price, converted to a
    /// Black implied volatility, must match the surface's implied volatility. The reference is the surface itself, not a
    /// copy of the pricer.
    /// </para>
    /// </summary>
    public class Test_LocalVolatility
    {
        private const double Spot = 100.0, Rate = 0.03, Dividend = 0.015;

        // Arbitrage-free SSVI (eta (1 + |rho|) = 1.26 <= 2, gamma in (0, 1/2], increasing thetas), the surface of the local volatility tests.
        private static readonly SsviParameters Parameters = new SsviParameters(-0.4, 0.9, 0.4);
        private static readonly double[] Pillars = { 182.0 / 365, 1.0, 2.0, 3.0 };
        private static readonly double[] Thetas = { 0.02, 0.045, 0.10, 0.17 };

        private readonly ITestOutputHelper _output;

        public Test_LocalVolatility(ITestOutputHelper output)
        {
            _output = output;
        }

        private sealed class CarryForward : IForwardCurve
        {
            public double Forward(double t) => Spot * Math.Exp((Rate - Dividend) * t);
        }

        /// <summary>w(t, k) = sigma^2 t: the Black-Scholes smile, whose local volatility is sigma everywhere.</summary>
        private sealed class FlatSurface : VolatilitySurface
        {
            private readonly double _sigma;
            public FlatSurface(double sigma) : base(new CarryForward()) { _sigma = sigma; }
            public override ITotalVarianceSlice Slice(double t) => new FlatSlice(_sigma * _sigma * t);

            private readonly struct FlatSlice : ITotalVarianceSlice
            {
                private readonly double _w;
                public FlatSlice(double w) { _w = w; }
                public double TotalVariance(double k) => _w;
                public double TotalVarianceDerivative(double k) => 0.0;
                public double TotalVarianceSecondDerivative(double k) => 0.0;
            }
        }

        private static SsviVolatilitySurface Ssvi() =>
            new SsviVolatilitySurface(new CarryForward(), Parameters, Pillars, Thetas, SsviThetaInterpolation.MonotoneCubic);

        private static LocalVolatilityGrid GridOf(LocalVolatilityTable table) =>
            new LocalVolatilityGrid(table.Values, table.RowCount, table.NodeCount, table.LnSMin, table.LnSMax);

        // ------------------------------------------------------------------ the indexer

        [HybridizerFact]
        public void Grid_AtTheNodes_IsTheSurfaceLocalVolatility_AndBetweenThemWithinTheInterpolationBound()
        {
            var local = new LocalVolatilitySurface(Ssvi());
            double[] times = new double[25];
            for (int i = 0; i < times.Length; i++) times[i] = 3.0 * i / 24;
            var table = LocalVolatilityTable.Build(local, times);
            LocalVolatilityGrid grid = GridOf(table);
            Assert.Equal(table.RowCount, grid.RowCount);
            Assert.Equal(table.NodeCount, grid.NodeCount);
            Assert.Equal(table.LnSMin, grid.LnSMin);
            Assert.InRange(grid.LnSMax, table.LnSMax - 1e-12, table.LnSMax + 1e-12);

            // At a node the grid returns the stored number up to the rounding of the position u = (x - origin) / h
            // (u = j +- 1e-13, so the convex combination moves by 1e-13 times a neighbouring difference below 0.01): 1e-12.
            // The stored number is the surface's floored local volatility at the evaluation time of the row, which is
            // asserted against LocalVolatilitySurface.LocalVolatility(t, S) with S = exp(ln S): 1e-12 relative.
            foreach (int row in new[] { 0, 3, 11, 23 })
            {
                double tau = table.EvaluationTime(row);
                for (int node = 0; node < grid.NodeCount; node += 41)
                {
                    double lnS = table.LogSpot(node);
                    double direct = local.LocalVolatility(tau, Math.Exp(lnS));
                    double read = grid[lnS, 0, row];
                    Assert.True(Math.Abs(read - direct) <= 1e-12 + 1e-12 * direct, $"row {row} node {node}: grid {read:R}, surface {direct:R}");
                }
            }

            // Between nodes: |error| <= h^2 max|sigma''| / 8, with sigma'' from the second difference of the surface (step h / 2) at the
            // ends and the middle of the interval, times 1.5 for the variation of sigma'' inside it.
            double h = grid.Step;
            double worst = 0.0;
            foreach (int row in new[] { 2, 9, 17, 23 })
            {
                double tau = table.EvaluationTime(row);
                double Direct(double x) => local.LocalVolatility(tau, Math.Exp(x));
                for (int node = 0; node < grid.NodeCount - 1; node += 7)
                {
                    double x0 = table.LogSpot(node), mid = x0 + 0.5 * h;
                    double sd = 0.0;
                    foreach (double x in new[] { x0, mid, x0 + h })
                        sd = Math.Max(sd, Math.Abs((Direct(x + 0.5 * h) - 2.0 * Direct(x) + Direct(x - 0.5 * h)) / (0.25 * h * h)));
                    double error = Math.Abs(grid[mid, 0, row] - Direct(mid));
                    double bound = h * h / 8.0 * 1.5 * sd;
                    Assert.True(error <= bound + 1e-13, $"row {row} node {node}: error {error:E3} above bound {bound:E3}");
                    worst = Math.Max(worst, error);
                }
            }
            _output.WriteLine($"{grid.NodeCount} nodes, h = {h:E3}: worst mid-node interpolation error {worst:E2} (volatilities of order 0.2)");

            // The alignedindex overload is the same function as the int one.
            alignedindex id = 3;
            Assert.Equal(grid[table.LogSpot(100) + 0.3 * h, 3, 5], grid[table.LogSpot(100) + 0.3 * h, id, 5]);
        }

        [HybridizerFact]
        public void Grid_IsFlatOutsideTheRange_ClampsTheTimeIndex_AndValidatesItsInputs()
        {
            var values = new double[] { 0.10, 0.20, 0.30, 0.40, 0.50, 0.60 }; // 2 rows x 3 nodes on ln S in [0, 2]
            var grid = new LocalVolatilityGrid(values, 2, 3, 0.0, 2.0);
            Assert.Equal(0.10, grid[-9.0, 0, 0]);
            Assert.Equal(0.30, grid[9.0, 0, 0]);
            Assert.Equal(0.20, grid[1.0, 7, 0]); // the simulation index is ignored
            Assert.Equal(0.15, grid[0.5, 0, 0], 12);
            Assert.Equal(0.40, grid[-1.0, 0, 1]);
            Assert.Equal(0.60, grid[3.0, 0, 1]);
            // A time index outside [0, rows - 1] reads the nearest row instead of reading outside the table.
            Assert.Equal(grid[1.0, 0, 0], grid[1.0, 0, -4]);
            Assert.Equal(grid[1.0, 0, 1], grid[1.0, 0, 2]);
            Assert.Equal(grid[1.0, 0, 1], grid[1.0, 0, int.MaxValue]);
            Assert.Equal(grid[1.0, 0, 0], grid[1.0, 0, int.MinValue]);
            // Rows are not mixed: the last node of row 0 and the first of row 1 are neighbours in memory.
            Assert.Equal(0.30, grid[2.0, 0, 0]);
            Assert.Equal(0.40, grid[0.0, 0, 1]);

            Assert.Throws<ArgumentNullException>(() => new LocalVolatilityGrid(null, 1, 2, 0.0, 1.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new LocalVolatilityGrid(values, 0, 3, 0.0, 1.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new LocalVolatilityGrid(values, 6, 1, 0.0, 1.0));
            Assert.Throws<ArgumentException>(() => new LocalVolatilityGrid(values, 2, 2, 0.0, 1.0)); // 4 values expected
            Assert.Throws<ArgumentException>(() => new LocalVolatilityGrid(values, 2, 3, 1.0, 1.0));
            Assert.Throws<ArgumentException>(() => new LocalVolatilityGrid(values, 2, 3, 0.0, double.PositiveInfinity));
            Assert.Throws<ArgumentException>(() => new LocalVolatilityGrid(new[] { 0.1, -0.2, 0.3, 0.4 }, 2, 2, 0.0, 1.0));
            Assert.Throws<ArgumentException>(() => new LocalVolatilityGrid(new[] { 0.1, double.NaN, 0.3, 0.4 }, 2, 2, 0.0, 1.0));

            // The grid copies the table: changing the caller's array afterwards changes nothing.
            values[0] = 9.0;
            Assert.Equal(0.10, grid[-9.0, 0, 0]);
        }

        // ------------------------------------------------------------------ the host simulator

        [HybridizerFact]
        public void HostSimulator_ReproducesTheKernelDiffusion()
        {
            // LocalVolatilityMonteCarlo (Volatility, no Hybridizer type) is the host twin of LocalVolatilityDiffusion: same table, same
            // LinearFlat lookup, same log-Euler step with the drift ln(F(t_{i+1}) / F(t_i)) in place of (r - q) dt. On the same Philox
            // draws the log-spot differs only by the rounding of exp, log and sqrt, a few ulps per step (measured 1.6e-14 on a log-spot
            // of order 5 over 72 steps): 1e-12 absolute, a margin of 60.
            const int steps = 72;
            double[] times = new double[steps + 1];
            for (int i = 0; i <= steps; i++) times[i] = 3.0 * i / steps;
            var host = new LocalVolatilityMonteCarlo(new LocalVolatilitySurface(Ssvi()), times);

            var schedule = new PrecalculatedSchedule(times);
            var brownian = Allocation.Prime(new ArrayBrownian(Market.Paths, steps));
            new PhiloxBrownianFill<ArrayBrownian>(Market.Seed, Market.SpotStream, steps, brownian).Simulate(0, Market.Paths);
            ArrayDoubleSpot logSpot = NewLogSpot(Market.Paths, steps);
            new LocalVolatilityDiffusion<ConstantRate, ArrayDoubleSpot, ArrayBrownian, PrecalculatedSchedule>(
                GridOf(host.Table), new ConstantRate(Rate - Dividend), logSpot, brownian, schedule).Simulate(0, Market.Paths);

            var z = new double[steps];
            var path = new double[steps + 1];
            double worst = 0.0;
            for (int p = 0; p < Market.Paths; p++)
            {
                for (int t = 0; t < steps; t++) z[t] = brownian[p, t];
                host.SimulatePath(z, path);
                for (int t = 0; t <= steps; t++)
                    worst = Math.Max(worst, Math.Abs(Math.Log(path[t]) - logSpot[p, t]));
            }
            Assert.True(worst <= 1e-12, $"max |ln S host - ln S kernel| = {worst:E2}");
            _output.WriteLine($"host simulator vs kernel diffusion: max |delta ln S| = {worst:E2} over {Market.Paths} paths x {steps} steps");
        }

        // ------------------------------------------------------------------ flat surface: Black-Scholes

        [HybridizerFact]
        public void FlatLocalVolatility_GivesTheBlackScholesMertonPathsToRounding()
        {
            // A table holding a constant is the constant volatility: the diffusion must agree with BlackScholesMerton (same Philox
            // draws, same drift). The only difference is the interpolation (1 - w) v + w v, which is v up to one rounding per step:
            // 48 steps on a log-spot of order 5 stay within 1e-12.
            const int steps = 48;
            const double sigma = 0.25;
            double[] times = Market.Dates(steps);
            var schedule = new PrecalculatedSchedule(times);
            var grid = new LocalVolatilityGrid(Filled(steps * 64, sigma), steps, 64, 3.0, 6.0);

            var brownian = Allocation.Prime(new ArrayBrownian(Market.Paths, steps));
            new PhiloxBrownianFill<ArrayBrownian>(Market.Seed, Market.SpotStream, steps, brownian).Simulate(0, Market.Paths);
            ArrayDoubleSpot local = NewLogSpot(Market.Paths, steps);
            ArrayDoubleSpot reference = NewLogSpot(Market.Paths, steps);
            new LocalVolatilityDiffusion<ConstantRate, ArrayDoubleSpot, ArrayBrownian, PrecalculatedSchedule>(
                grid, new ConstantRate(Rate - Dividend), local, brownian, schedule).Simulate(0, Market.Paths);
            new BlackScholesMerton<ArrayDoubleSpot, ArrayBrownian, PrecalculatedSchedule>(
                new ConstantVolatility(sigma), new ConstantRate(Rate - Dividend), reference, brownian, schedule).Simulate(0, Market.Paths);

            double worst = 0.0;
            for (int t = 0; t <= steps; t++)
                for (int p = 0; p < Market.Paths; p++)
                    worst = Math.Max(worst, Math.Abs(local[p, t] - reference[p, t]));
            Assert.True(worst <= 1e-12, $"max |ln S local - ln S Black-Scholes| = {worst:E2}");
            _output.WriteLine($"constant table vs BlackScholesMerton: max |delta ln S| = {worst:E2} over {Market.Paths} paths x {steps} steps");
        }

        [HybridizerFact]
        public void FlatSurface_PricesTheEuropeanCallAtTheBlackScholesPrice()
        {
            // Flat surface -> constant table -> log-normal terminal spot. Monte Carlo (Philox, i.i.d. paths, 100003 of them) within
            // 3 standard errors of the Black-76 price with the forward S exp((r - q) T) and the discount factor exp(-r T).
            const int steps = 48, paths = 100003;
            const double sigma = 0.22, strike = 105.0;
            double[] times = Market.Dates(steps);
            var table = LocalVolatilityTable.Build(new LocalVolatilitySurface(new FlatSurface(sigma)), times);
            Assert.Equal(0, table.FlaggedNodeCount);

            var schedule = new PrecalculatedSchedule(times);
            var brownian = Allocation.Prime(new ArrayBrownian(paths, steps));
            new PhiloxBrownianFill<ArrayBrownian>(Market.Seed, Market.SpotStream, steps, brownian).Simulate(0, paths);
            ArrayDoubleSpot logSpot = NewLogSpot(paths, steps);
            new LocalVolatilityDiffusion<ConstantRate, ArrayDoubleSpot, ArrayBrownian, PrecalculatedSchedule>(
                GridOf(table), new ConstantRate(Rate - Dividend), logSpot, brownian, schedule).Simulate(0, paths);

            var premium = Allocation.Prime(new ArrayPremium(paths));
            new EuropeanCallOption<ConstantRateDiscounting, LogBasedSpot<ArrayDoubleSpot>, PrecalculatedSchedule, ArrayPremium>(
                new LogBasedSpot<ArrayDoubleSpot>(logSpot), new ConstantRateDiscounting(Rate, schedule), schedule, premium, steps, strike).Simulate(0, paths);
            double sum = 0.0, sumSq = 0.0;
            for (int p = 0; p < paths; p++) { sum += premium[p]; sumSq += premium[p] * premium[p]; }
            double price = sum / paths, standardError = Math.Sqrt((sumSq / paths - price * price) / (paths - 1.0));

            double forward = Spot * Math.Exp((Rate - Dividend) * Market.Maturity);
            double closedForm = Black76Kernels.Price(1, forward, strike, Math.Exp(-Rate * Market.Maturity), Market.Maturity, sigma);
            _output.WriteLine($"flat {sigma:P0}: Monte Carlo {price:F5} +/- {standardError:F5} vs Black-Scholes {closedForm:F5} ({(price - closedForm) / standardError:F2} SE)");
            Assert.InRange(standardError, 1e-3, 0.1);
            Assert.True(Math.Abs(price - closedForm) <= 3.0 * standardError,
                $"Monte Carlo {price} vs Black-Scholes {closedForm}: {(price - closedForm) / standardError:F2} standard errors");
        }

        // ------------------------------------------------------------------ SSVI repricing

        [HybridizerFact]
        public void SsviSurface_IsRepricedByMonteCarloUnderItsLocalVolatility()
        {
            // Dupire: the model with sigma_loc(t, S) of an arbitrage-free surface has that surface's European prices. Reprice
            // 20 options (4 maturities, 5 strikes K = F exp(k), k in {-0.3, -0.15, 0, 0.15, 0.3}: OTM puts then calls) and compare
            // implied volatilities.
            //
            // Variance. Scrambled Sobol (linear matrix + digital shift) with Brownian bridge, 32 independent replications of
            // 2^14 paths. The standard error comes from the spread of the replication means (the i.i.d. formula is meaningless
            // for quasi-random points), 31 degrees of freedom.
            //
            // Bias. The scheme freezes sigma over each step, so the weak error is first order in the step: measured, halving the
            // steps halves it (the deepest short-dated put is -19 bp on the coarse grid, -10 bp on the fine one). Each path is
            // therefore run on the grid and on the grid with every other pillar removed, driven by the same Brownian path, and
            // the Richardson combination 2 P_fine - P_coarse, whose first-order term cancels, is what is checked:
            //  - every error within 4 standard errors of that combination;
            //  - every error within 5 bp wherever the standard error is below 2 bp (a far out-of-the-money option with a standard
            //    error of several bp cannot show a 5 bp bias);
            //  - the mean of the 20 squared normalised errors below 2: the sharper consistency test, since it averages 1 for
            //    unbiased errors with correct standard errors, and 20 values reach a mean above 2 with probability about 0.5%.
            // A per-point limit of 3 standard errors would fail a correct pricer about once in 6 runs (20 points, 31 degrees of
            // freedom); the seed is fixed, so the outcome is deterministic, not a coin flip. The fine grid alone is only held to
            // 12 bp.
            const int log2Paths = 14, replications = 32;
            int[] gaps = { 96, 48, 48, 24 }; // fine steps on [0, .5], [.5, 1], [1, 2], [2, 3]: even, so the maturities are coarse pillars
            double[] edges = { 0.0, 0.5, 1.0, 2.0, 3.0 };
            double[] fine = GradedTimes(edges, gaps);
            double[] coarse = Decimate(fine);
            int[] maturityIndex = MaturityIndices(gaps);
            double[] moneyness = { -0.3, -0.15, 0.0, 0.15, 0.3 };

            SsviVolatilitySurface surface = Ssvi();
            var local = new LocalVolatilitySurface(surface);
            LocalVolatilityTable fineTable = LocalVolatilityTable.Build(local, fine);
            LocalVolatilityTable coarseTable = LocalVolatilityTable.Build(local, coarse);
            Assert.Equal(0, fineTable.FlaggedNodeCount);
            Assert.Equal(0, coarseTable.FlaggedNodeCount);

            int options = maturityIndex.Length * moneyness.Length;
            var fineEstimates = new double[options][];
            var richardson = new double[options][];
            for (int o = 0; o < options; o++) { fineEstimates[o] = new double[replications]; richardson[o] = new double[replications]; }
            var coarseEstimates = new double[options][];
            for (int o = 0; o < options; o++) coarseEstimates[o] = new double[replications];

            ExecutorBackend backend = ExecutorBackends.Reference;
            for (int replication = 0; replication < replications; replication++)
            {
                SobolIncrements(fine, log2Paths, (uint)replication, out double[] fineIncrements, out double[] coarseIncrements);
                int paths = 1 << log2Paths;
                var fineRun = new LocalVolatilityRun(backend, GridOf(fineTable), fine, fineIncrements, paths);
                var coarseRun = new LocalVolatilityRun(backend, GridOf(coarseTable), coarse, coarseIncrements, paths);
                for (int m = 0; m < maturityIndex.Length; m++)
                    for (int s = 0; s < moneyness.Length; s++)
                    {
                        double maturity = fine[maturityIndex[m]];
                        double forward = Spot * Math.Exp((Rate - Dividend) * maturity);
                        double strike = forward * Math.Exp(moneyness[s]);
                        int o = m * moneyness.Length + s;
                        double pf = fineRun.UndiscountedOption(maturityIndex[m], strike, moneyness[s] >= 0.0);
                        double pc = coarseRun.UndiscountedOption(maturityIndex[m] / 2, strike, moneyness[s] >= 0.0);
                        fineEstimates[o][replication] = pf;
                        coarseEstimates[o][replication] = pc;
                        richardson[o][replication] = 2.0 * pf - pc;
                    }
            }

            _output.WriteLine("T      k      coarse(bp)  fine(bp)  fine/SE | Richardson(bp)  SE(bp)  err/SE");
            double worstRatio = 0.0, worstBp = 0.0, worstFineBp = 0.0, sumSquares = 0.0;
            var failures = new List<string>();
            for (int m = 0; m < maturityIndex.Length; m++)
                for (int s = 0; s < moneyness.Length; s++)
                {
                    int o = m * moneyness.Length + s;
                    double maturity = fine[maturityIndex[m]];
                    double forward = Spot * Math.Exp((Rate - Dividend) * maturity);
                    double strike = forward * Math.Exp(moneyness[s]);
                    int sign = moneyness[s] >= 0.0 ? 1 : -1;
                    double model = surface.ImpliedVolatility(maturity, strike);
                    double vega = Black76Kernels.NormalisedVega(forward, strike, model * Math.Sqrt(maturity)) * Math.Sqrt(maturity); // dPrice/dsigma
                    double fineError = ImpliedVolatility(sign, forward, strike, maturity, Mean(fineEstimates[o])) - model;
                    double coarseError = ImpliedVolatility(sign, forward, strike, maturity, Mean(coarseEstimates[o])) - model;
                    double error = ImpliedVolatility(sign, forward, strike, maturity, Mean(richardson[o])) - model;
                    double standardError = StandardError(richardson[o]) / vega;
                    double fineStandardError = StandardError(fineEstimates[o]) / vega;
                    double ratio = error / standardError;
                    _output.WriteLine($"{maturity,4:F1} {moneyness[s],6:F2} {coarseError * 1e4,10:F2} {fineError * 1e4,9:F2} {fineError / fineStandardError,8:F2} | {error * 1e4,14:F2} {standardError * 1e4,7:F2} {ratio,7:F2}");
                    string where = $"T = {maturity}, k = {moneyness[s]}";
                    if (Math.Abs(ratio) > 4.0) failures.Add($"{where}: implied vol error {error * 1e4:F2} bp, {ratio:F2} standard errors ({standardError * 1e4:F2} bp)");
                    if (standardError < 2e-4 && Math.Abs(error) > 5e-4) failures.Add($"{where}: implied vol error {error * 1e4:F2} bp above 5 bp");
                    if (Math.Abs(fineError) > 12e-4) failures.Add($"{where}: fine-grid implied vol error {fineError * 1e4:F2} bp above 12 bp");
                    worstRatio = Math.Max(worstRatio, Math.Abs(ratio));
                    worstBp = Math.Max(worstBp, Math.Abs(error));
                    worstFineBp = Math.Max(worstFineBp, Math.Abs(fineError));
                    sumSquares += ratio * ratio;
                }
            double meanSquare = sumSquares / options;
            _output.WriteLine($"{replications} x {1 << log2Paths} Sobol paths, {fine.Length - 1} fine / {coarse.Length - 1} coarse steps: Richardson worst |error| {worstBp * 1e4:F2} bp, "
                + $"worst {worstRatio:F2} standard errors, mean squared normalised error {meanSquare:F2}; fine grid alone worst {worstFineBp * 1e4:F2} bp");
            if (meanSquare >= 2.0) failures.Add($"mean squared normalised error {meanSquare:F2} (expected about 1)");
            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        }

        // ------------------------------------------------------------------ device

        [CudaBackendFact]
        public void Cuda_LocalVolatilityDiffusion_MatchesTheManagedReference()
        {
            // Same table, same Philox draws, diffusion on the device. The interpolation is multiplications and additions (identical
            // on both sides); the difference is the device exp/sqrt inside the step, so the tolerance is that of the other CUDA
            // coherence tests: absolute 1e-11 on a log-spot of order 5.
            const int steps = 72;
            double[] times = new double[steps + 1];
            for (int i = 0; i <= steps; i++) times[i] = 3.0 * i / steps;
            LocalVolatilityGrid grid = GridOf(LocalVolatilityTable.Build(new LocalVolatilitySurface(Ssvi()), times));

            double[] Paths(ExecutorBackend backend)
            {
                var schedule = new PrecalculatedSchedule(times);
                var brownian = Allocation.Prime(new ArrayBrownian(Market.Paths, steps));
                new PhiloxBrownianFill<ArrayBrownian>(Market.Seed, Market.SpotStream, steps, brownian).Simulate(0, Market.Paths);
                ArrayDoubleSpot logSpot = NewLogSpot(Market.Paths, steps);
                backend.Simulate(new LocalVolatilityDiffusion<ConstantRate, ArrayDoubleSpot, ArrayBrownian, PrecalculatedSchedule>(
                    grid, new ConstantRate(Rate - Dividend), logSpot, brownian, schedule), 0, Market.Paths);
                return Matrices.Snapshot((p, t) => logSpot[p, t], Market.Paths, steps + 1);
            }

            int launches = CudaLauncher.DeviceLaunches;
            double[] reference = Paths(ExecutorBackends.Reference);
            double[] device = Paths(ExecutorBackends.Cuda);
            Assert.Equal(launches + 1, CudaLauncher.DeviceLaunches);
            Assert.Equal(reference.Length, device.Length);
            double worst = 0.0;
            for (int k = 0; k < reference.Length; k++)
            {
                double error = Math.Abs(device[k] - reference[k]);
                Assert.True(error <= 1e-11, $"element {k}: device {device[k]:R}, host {reference[k]:R}");
                worst = Math.Max(worst, error);
            }
            _output.WriteLine($"local volatility log-spot: max |device - host| = {worst:E2} over {reference.Length} values");
        }

        // ------------------------------------------------------------------ helpers

        private static double[] Filled(int count, double value)
        {
            var values = new double[count];
            Array.Fill(values, value);
            return values;
        }

        private static ArrayDoubleSpot NewLogSpot(int paths, int steps)
        {
            ArrayDoubleSpot logSpot = Allocation.PrimeLogSpot(new ArrayDoubleSpot(paths, steps + 1));
            for (int p = 0; p < paths; p++) logSpot[p, 0] = Math.Log(Spot);
            return logSpot;
        }

        /// <summary>Pillar times: <c>gaps[g]</c> equal steps on [edges[g], edges[g + 1]].</summary>
        private static double[] GradedTimes(double[] edges, int[] gaps)
        {
            var times = new List<double>();
            for (int g = 0; g < gaps.Length; g++)
                for (int j = 0; j < gaps[g]; j++)
                    times.Add(edges[g] + (edges[g + 1] - edges[g]) * j / gaps[g]);
            times.Add(edges[edges.Length - 1]);
            return times.ToArray();
        }

        private static int[] MaturityIndices(int[] gaps)
        {
            var index = new int[gaps.Length];
            int running = 0;
            for (int g = 0; g < gaps.Length; g++) { running += gaps[g]; index[g] = running; }
            return index;
        }

        /// <summary>Every other pillar, starting with the first.</summary>
        private static double[] Decimate(double[] times)
        {
            var coarse = new double[(times.Length - 1) / 2 + 1];
            for (int i = 0; i < coarse.Length; i++) coarse[i] = times[2 * i];
            return coarse;
        }

        /// <summary>
        /// Standard normal increments of one scrambled Sobol replication with Brownian bridge: for each path the increments of the
        /// fine grid (<c>fine</c>, steps columns) and, from the same Brownian motion, those of the grid with every other pillar
        /// removed. Row-major <c>[path * steps + t]</c>.
        /// </summary>
        private static void SobolIncrements(double[] fine, int log2Paths, uint replication, out double[] fineIncrements, out double[] coarseIncrements)
        {
            int steps = fine.Length - 1, coarseSteps = steps / 2, paths = 1 << log2Paths;
            var bridge = new BrownianBridge(new ReadOnlySpan<double>(fine, 1, steps));
            var generator = new SobolGenerator(steps, SobolScramblingKind.LinearMatrixAndDigitalShift, 0x51D5EEDUL, replication, skipZeroPoint: false);
            fineIncrements = new double[paths * steps];
            coarseIncrements = new double[paths * coarseSteps];
            var z = new double[steps];
            var w = new double[steps]; // W(t_1) .. W(t_steps)
            for (int p = 0; p < paths; p++)
            {
                generator.NextGaussians(z);
                bridge.BuildPath(z, w);
                for (int t = 0; t < steps; t++)
                    fineIncrements[p * steps + t] = (w[t] - (t == 0 ? 0.0 : w[t - 1])) / Math.Sqrt(fine[t + 1] - fine[t]);
                for (int c = 0; c < coarseSteps; c++)
                {
                    double dW = w[2 * c + 1] - (c == 0 ? 0.0 : w[2 * c - 1]);
                    coarseIncrements[p * coarseSteps + c] = dW / Math.Sqrt(fine[2 * c + 2] - fine[2 * c]);
                }
            }
        }

        /// <summary>
        /// Local volatility paths from given standard normal increments on a backend, with the undiscounted price of
        /// a European option read through the library's call payoff kernel.
        /// </summary>
        private sealed class LocalVolatilityRun
        {
            private readonly PrecalculatedSchedule _schedule;
            private readonly ExecutorBackend _backend;
            private readonly ArrayDoubleSpot _logSpot;
            private readonly int _paths;
            private readonly ConstantRateDiscounting _discounting;

            public LocalVolatilityRun(ExecutorBackend backend, LocalVolatilityGrid grid, double[] times, double[] increments, int paths)
            {
                int steps = times.Length - 1;
                _backend = backend;
                _paths = paths;
                _schedule = new PrecalculatedSchedule(times);
                _discounting = new ConstantRateDiscounting(Rate, _schedule);
                ArrayBrownian brownian = Allocation.Prime(new ArrayBrownian(paths, steps));
                for (int p = 0; p < paths; p++)
                    for (int t = 0; t < steps; t++)
                        brownian[p, t] = increments[p * steps + t];
                _logSpot = NewLogSpot(paths, steps);
                backend.Simulate(new LocalVolatilityDiffusion<ConstantRate, ArrayDoubleSpot, ArrayBrownian, PrecalculatedSchedule>(
                    grid, new ConstantRate(Rate - Dividend), _logSpot, brownian, _schedule), 0, paths);
            }

            /// <summary>
            /// Mean undiscounted payoff of a call (<paramref name="call"/>) or of the put with the same strike, at pillar
            /// <paramref name="pillar"/>. The call comes from <see cref="EuropeanCallOption{Discounting,Spot,Schedule,Premium}"/>
            /// (discounted, divided back here); the put is the pathwise identity max(K - S, 0) = max(S - K, 0) - (S - K).
            /// </summary>
            public double UndiscountedOption(int pillar, double strike, bool call)
            {
                var spot = new LogBasedSpot<ArrayDoubleSpot>(_logSpot);
                var premium = Allocation.Prime(new ArrayPremium(_paths));
                _backend.Simulate(new EuropeanCallOption<ConstantRateDiscounting, LogBasedSpot<ArrayDoubleSpot>, PrecalculatedSchedule, ArrayPremium>(
                    spot, _discounting, _schedule, premium, pillar, strike), 0, _paths);
                double discount = _discounting[0, pillar];
                double calls = 0.0, spots = 0.0;
                for (int p = 0; p < _paths; p++)
                {
                    calls += premium[p];
                    spots += spot[p, pillar];
                }
                double meanCall = calls / _paths / discount;
                return call ? meanCall : meanCall - (spots / _paths - strike);
            }
        }

        private static double Mean(double[] values)
        {
            double sum = 0.0;
            foreach (double v in values) sum += v;
            return sum / values.Length;
        }

        private static double StandardError(double[] replicationMeans)
        {
            double mean = Mean(replicationMeans), sum = 0.0;
            foreach (double v in replicationMeans) sum += (v - mean) * (v - mean);
            return Math.Sqrt(sum / (replicationMeans.Length - 1) / replicationMeans.Length);
        }

        /// <summary>Black volatility of an undiscounted call or put price on a forward, by bisection on the normalised Black price (monotone in sigma).</summary>
        private static double ImpliedVolatility(int sign, double forward, double strike, double maturity, double undiscountedPrice)
        {
            double low = 1e-6, high = 5.0;
            for (int iteration = 0; iteration < 200; iteration++)
            {
                double mid = 0.5 * (low + high);
                if (Black76Kernels.NormalisedPrice(sign, forward, strike, mid * Math.Sqrt(maturity)) > undiscountedPrice) high = mid;
                else low = mid;
            }
            return 0.5 * (low + high);
        }
    }
}
