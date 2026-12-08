using System;
using System.Collections.Generic;
using InFine.QuantFinance.ClosedForm;
using InFine.QuantFinance.Random;
using InFine.QuantFinance.Random.QuasiRandom;
using Xunit;
using Xunit.Abstractions;

namespace InFine.QuantFinance.Volatility.Tests
{
    /// <summary>
    /// The host Monte Carlo of a Dupire local volatility (<see cref="LocalVolatilityMonteCarlo"/>): exactness on a flat surface,
    /// the martingale property, the Brownian-path coarsening, and the repricing of an SSVI surface within a few basis points
    /// of implied volatility, the host twin of the coherence test that runs the same check through the kernel diffusion.
    /// </summary>
    public class LocalVolatilityMonteCarloTests
    {
        const double Spot = 100.0, Rate = 0.03, Dividend = 0.015;

        // Arbitrage-free SSVI (eta (1 + |rho|) = 1.26 <= 2, gamma in (0, 1/2], increasing thetas), monotone cubic theta.
        static readonly SsviParameters Parameters = new SsviParameters(-0.4, 0.9, 0.4);
        static readonly double[] Pillars = { 182.0 / 365, 1.0, 2.0, 3.0 };
        static readonly double[] Thetas = { 0.02, 0.045, 0.10, 0.17 };

        readonly ITestOutputHelper _output;

        public LocalVolatilityMonteCarloTests(ITestOutputHelper output)
        {
            _output = output;
        }

        sealed class CarryForward : IForwardCurve
        {
            public double Forward(double t) => Spot * Math.Exp((Rate - Dividend) * t);
        }

        /// <summary>w(t, k) = sigma^2 t: local volatility sigma everywhere.</summary>
        sealed class FlatSurface : VolatilitySurface
        {
            readonly double _sigma;
            public FlatSurface(double sigma) : base(new CarryForward()) { _sigma = sigma; }
            public override ITotalVarianceSlice Slice(double t) => new FlatSlice(_sigma * _sigma * t);

            readonly struct FlatSlice : ITotalVarianceSlice
            {
                readonly double _w;
                public FlatSlice(double w) { _w = w; }
                public double TotalVariance(double k) => _w;
                public double TotalVarianceDerivative(double k) => 0.0;
                public double TotalVarianceSecondDerivative(double k) => 0.0;
            }
        }

        static SsviVolatilitySurface Ssvi() =>
            new SsviVolatilitySurface(new CarryForward(), Parameters, Pillars, Thetas, SsviThetaInterpolation.MonotoneCubic);

        static double[] Uniform(int steps, double horizon)
        {
            var t = new double[steps + 1];
            for (int i = 0; i <= steps; i++) t[i] = horizon * i / steps;
            return t;
        }

        /// <summary>Pillar times: <c>gaps[g]</c> equal steps on [edges[g], edges[g + 1]].</summary>
        static double[] GradedTimes(double[] edges, int[] gaps)
        {
            var times = new List<double>();
            for (int g = 0; g < gaps.Length; g++)
                for (int j = 0; j < gaps[g]; j++)
                    times.Add(edges[g] + (edges[g + 1] - edges[g]) * j / gaps[g]);
            times.Add(edges[edges.Length - 1]);
            return times.ToArray();
        }

        [Fact]
        public void FlatSurface_GivesTheExactLogNormalPath()
        {
            // A constant table is the constant volatility and the scheme is then exact: ln S_n = ln S_0 + (r - q) T - sigma^2 T / 2 +
            // sigma sum sqrt(dt_i) Z_i. The only difference is the interpolation (1 - w) v + w v, which is v to one rounding per step:
            // 1e-12 on a log-spot of order 5 over 40 steps.
            const double sigma = 0.25;
            double[] times = Uniform(40, 2.0);
            double[] times2 = new double[times.Length];
            for (int i = 0; i < times.Length; i++) times2[i] = 2.0 * Math.Pow(i / 40.0, 1.3); // an uneven, increasing grid
            var simulator = new LocalVolatilityMonteCarlo(new LocalVolatilitySurface(new FlatSurface(sigma)), times2);
            Assert.Equal(0, simulator.Table.FlaggedNodeCount);
            Assert.Equal(Spot, simulator.Start, 12);
            Assert.Equal(40, simulator.Steps);
            var rng = new System.Random(5);
            var z = new double[40];
            var path = new double[41];
            for (int trial = 0; trial < 5; trial++)
            {
                double w = 0.0;
                for (int i = 0; i < 40; i++)
                {
                    z[i] = NormalDraw(rng);
                    w += Math.Sqrt(times2[i + 1] - times2[i]) * z[i];
                }
                simulator.SimulatePath(z, path);
                double maturity = times2[40];
                double expected = Math.Log(Spot) + (Rate - Dividend) * maturity - 0.5 * sigma * sigma * maturity + sigma * w;
                Assert.True(Math.Abs(Math.Log(path[40]) - expected) <= 1e-12, $"trial {trial}: ln S_T {Math.Log(path[40]):R} vs {expected:R}");
            }
        }

        static double NormalDraw(System.Random rng) =>
            NormalDistribution.InverseCdf(Math.Min(Math.Max(rng.NextDouble(), 1e-12), 1.0 - 1e-12));

        [Fact]
        public void SpotOverForward_IsAMartingaleOnTheGrid_ForAnyTable()
        {
            // Given ln S_i a step is exactly log-normal with unit mean growth, so E[S_T] = F(T) for the SSVI table too. Scrambled Sobol
            // (2^14 points, 8 replications), standard error from the spread of the replication means, 7 degrees of freedom: the mean
            // of S_T / F(T) must be within 4 standard errors of 1 (2.4e-3 of the level at most), both at 1 and 3 years.
            double[] times = GradedTimes(new[] { 0.0, 0.5, 1.0, 3.0 }, new[] { 48, 24, 48 });
            var simulator = new LocalVolatilityMonteCarlo(new LocalVolatilitySurface(Ssvi()), times);
            int steps = simulator.Steps, paths = 1 << 14, atOne = 72, replications = 8;
            var meansOne = new double[replications];
            var meansThree = new double[replications];
            var path = new double[steps + 1];
            for (int r = 0; r < replications; r++)
            {
                double[][] normals = SobolNormals(times, paths, (uint)r);
                double sumOne = 0.0, sumThree = 0.0;
                for (int p = 0; p < paths; p++)
                {
                    simulator.SimulatePath(normals[p], path);
                    sumOne += path[atOne];
                    sumThree += path[steps];
                }
                meansOne[r] = sumOne / paths / (Spot * Math.Exp((Rate - Dividend) * times[atOne]));
                meansThree[r] = sumThree / paths / (Spot * Math.Exp((Rate - Dividend) * times[steps]));
            }
            double seOne = StandardError(meansOne), seThree = StandardError(meansThree);
            _output.WriteLine($"E[S_T]/F: T=1 {Mean(meansOne):F5} +/- {seOne:E2}, T=3 {Mean(meansThree):F5} +/- {seThree:E2}");
            Assert.InRange(seOne, 1e-6, 1e-3);
            Assert.True(Math.Abs(Mean(meansOne) - 1.0) <= 4.0 * seOne, $"T = 1: {Mean(meansOne):R} +/- {seOne:E2}");
            Assert.True(Math.Abs(Mean(meansThree) - 1.0) <= 4.0 * seThree, $"T = 3: {Mean(meansThree):R} +/- {seThree:E2}");
        }

        [Fact]
        public void CoarsenNormals_KeepsTheBrownianPathAtTheCoarsePillars_AndValidates()
        {
            double[] fine = { 0.0, 0.1, 0.4, 0.5, 1.2, 2.0, 2.2 };
            var z = new[] { 0.3, -1.1, 0.8, 0.2, -0.5, 1.7 };
            var coarse = new double[3];
            LocalVolatilityMonteCarlo.CoarsenNormals(fine, z, coarse);
            // W at the coarse pillars is the same Brownian path: sum sqrt(dt) Z over the pairs.
            double[] coarseTimes = LocalVolatilityMonteCarlo.CoarsenTimes(fine);
            Assert.Equal(new[] { 0.0, 0.4, 1.2, 2.2 }, coarseTimes);
            double wFine = 0.0, wCoarse = 0.0;
            for (int c = 0; c < 3; c++)
            {
                wFine += Math.Sqrt(fine[2 * c + 1] - fine[2 * c]) * z[2 * c] + Math.Sqrt(fine[2 * c + 2] - fine[2 * c + 1]) * z[2 * c + 1];
                wCoarse += Math.Sqrt(coarseTimes[c + 1] - coarseTimes[c]) * coarse[c];
                Assert.Equal(wFine, wCoarse, 12);
            }
            // Independent unit normals stay unit: the weights are sqrt(dt_a / (dt_a + dt_b)) and sqrt(dt_b / (dt_a + dt_b)).
            Assert.Equal(Math.Sqrt(0.1 / 0.4) * 0.3 + Math.Sqrt(0.3 / 0.4) * -1.1, coarse[0], 12);

            Assert.Throws<ArgumentException>(() => LocalVolatilityMonteCarlo.CoarsenNormals(new[] { 0.0, 1.0, 2.0, 3.0 }, new double[3], new double[1]));
            Assert.Throws<ArgumentException>(() => LocalVolatilityMonteCarlo.CoarsenNormals(fine, new double[5], coarse));
            Assert.Throws<ArgumentException>(() => LocalVolatilityMonteCarlo.CoarsenNormals(fine, z, new double[2]));
            Assert.Throws<ArgumentException>(() => LocalVolatilityMonteCarlo.CoarsenTimes(new[] { 0.0, 1.0, 2.0, 3.0 }));
            Assert.Throws<ArgumentNullException>(() => LocalVolatilityMonteCarlo.CoarsenTimes(null!));
        }

        [Fact]
        public void Constructor_AndSimulatePath_ValidateTheirInputs()
        {
            var local = new LocalVolatilitySurface(Ssvi());
            Assert.Throws<ArgumentNullException>(() => new LocalVolatilityMonteCarlo(null!, Uniform(4, 1.0)));
            Assert.Throws<ArgumentException>(() => new LocalVolatilityMonteCarlo(local, new[] { 1.0 })); // one pillar, no step
            Assert.Throws<ArgumentException>(() => new LocalVolatilityMonteCarlo(local, new[] { 0.0, 1.0, 1.0 })); // not increasing
            var simulator = new LocalVolatilityMonteCarlo(local, Uniform(4, 1.0));
            Assert.Throws<ArgumentException>(() => simulator.SimulatePath(new double[3], new double[5]));
            Assert.Throws<ArgumentException>(() => simulator.SimulatePath(new double[4], new double[4]));
            // The times are a copy.
            simulator.Times[1] = 99.0;
            Assert.Equal(0.25, simulator.Times[1]);
            // A start after 0 begins at the forward of that time.
            var late = new LocalVolatilityMonteCarlo(local, new[] { 0.5, 1.0, 1.5 });
            Assert.Equal(Spot * Math.Exp((Rate - Dividend) * 0.5), late.Start, 10);
        }

        [Fact]
        public void SsviSurface_IsRepricedByMonteCarloUnderItsLocalVolatility()
        {
            // Dupire: the model with sigma_loc(t, S) of an arbitrage-free surface has that surface's European prices. Reprice 20
            // options (4 maturities, 5 strikes K = F exp(k), k in {-0.3, -0.15, 0, 0.15, 0.3}: OTM puts then calls) and compare
            // Black implied volatilities with the SSVI formula. The criteria and their justification are those of the coherence test
            // Test_LocalVolatility.SsviSurface_IsRepricedByMonteCarloUnderItsLocalVolatility, which runs the same check through the
            // kernel diffusion (it needs Hybridizer); this one is the host version, run everywhere:
            //
            // Variance: scrambled Sobol (linear matrix + digital shift) with Brownian bridge, 32 independent replications of 2^14
            // paths; the standard error is the spread of the replication means (31 degrees of freedom).
            // Bias: the frozen-volatility Euler scheme has a first-order weak error (the short-dated deep put is about -19 bp on the
            // coarse grid, -10 bp on the fine one). Each path is simulated on the fine grid and on the grid with every other pillar
            // removed, driven by the same Brownian path (CoarsenNormals), and the Richardson combination 2 P_fine - P_coarse, in
            // which the first-order term cancels, is what is checked:
            //  - every error within 4 standard errors;
            //  - every error within 5 bp wherever the standard error is below 2 bp;
            //  - the mean of the 20 squared normalised errors below 2 (it averages 1 for unbiased errors with correct standard errors);
            //  - the fine grid alone within 12 bp.
            const int log2Paths = 14, replications = 32;
            int[] gaps = { 96, 48, 48, 24 }; // fine steps on [0, .5], [.5, 1], [1, 2], [2, 3]: even, so the maturities are coarse pillars
            double[] edges = { 0.0, 0.5, 1.0, 2.0, 3.0 };
            double[] fine = GradedTimes(edges, gaps);
            int[] maturityIndex = new int[gaps.Length];
            for (int g = 0, running = 0; g < gaps.Length; g++) { running += gaps[g]; maturityIndex[g] = running; }
            double[] moneyness = { -0.3, -0.15, 0.0, 0.15, 0.3 };

            SsviVolatilitySurface surface = Ssvi();
            var local = new LocalVolatilitySurface(surface);
            var fineSimulator = new LocalVolatilityMonteCarlo(local, fine);
            var coarseSimulator = new LocalVolatilityMonteCarlo(local, LocalVolatilityMonteCarlo.CoarsenTimes(fine));
            Assert.Equal(0, fineSimulator.Table.FlaggedNodeCount);
            Assert.Equal(0, coarseSimulator.Table.FlaggedNodeCount);

            int options = maturityIndex.Length * moneyness.Length;
            var fineEstimates = new double[options][];
            var coarseEstimates = new double[options][];
            var richardson = new double[options][];
            for (int o = 0; o < options; o++)
            {
                fineEstimates[o] = new double[replications];
                coarseEstimates[o] = new double[replications];
                richardson[o] = new double[replications];
            }
            int paths = 1 << log2Paths, steps = fine.Length - 1;
            var finePath = new double[steps + 1];
            var coarsePath = new double[steps / 2 + 1];
            var coarseNormals = new double[steps / 2];
            var fineSum = new double[options];
            var coarseSum = new double[options];
            for (int replication = 0; replication < replications; replication++)
            {
                double[][] normals = SobolNormals(fine, paths, (uint)replication);
                Array.Clear(fineSum);
                Array.Clear(coarseSum);
                for (int p = 0; p < paths; p++)
                {
                    fineSimulator.SimulatePath(normals[p], finePath);
                    LocalVolatilityMonteCarlo.CoarsenNormals(fine, normals[p], coarseNormals);
                    coarseSimulator.SimulatePath(coarseNormals, coarsePath);
                    for (int m = 0; m < maturityIndex.Length; m++)
                    {
                        double forward = Spot * Math.Exp((Rate - Dividend) * fine[maturityIndex[m]]);
                        for (int s = 0; s < moneyness.Length; s++)
                        {
                            double strike = forward * Math.Exp(moneyness[s]);
                            int o = m * moneyness.Length + s;
                            double sign = moneyness[s] >= 0.0 ? 1.0 : -1.0;
                            fineSum[o] += Math.Max(sign * (finePath[maturityIndex[m]] - strike), 0.0);
                            coarseSum[o] += Math.Max(sign * (coarsePath[maturityIndex[m] / 2] - strike), 0.0);
                        }
                    }
                }
                for (int o = 0; o < options; o++)
                {
                    double pf = fineSum[o] / paths, pc = coarseSum[o] / paths;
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
                    var type = moneyness[s] >= 0.0 ? OptionType.Call : OptionType.Put;
                    double model = surface.ImpliedVolatility(maturity, strike);
                    double vega = Black76Kernels.NormalisedVega(forward, strike, model * Math.Sqrt(maturity)) * Math.Sqrt(maturity); // dPrice/dsigma
                    double fineError = ImpliedOf(type, forward, strike, maturity, Mean(fineEstimates[o])) - model;
                    double coarseError = ImpliedOf(type, forward, strike, maturity, Mean(coarseEstimates[o])) - model;
                    double error = ImpliedOf(type, forward, strike, maturity, Mean(richardson[o])) - model;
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
            _output.WriteLine($"{replications} x {paths} Sobol paths, {steps} fine / {steps / 2} coarse steps: Richardson worst |error| {worstBp * 1e4:F2} bp, "
                + $"worst {worstRatio:F2} standard errors, mean squared normalised error {meanSquare:F2}; fine grid alone worst {worstFineBp * 1e4:F2} bp");
            if (meanSquare >= 2.0) failures.Add($"mean squared normalised error {meanSquare:F2} (expected about 1)");
            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        }

        /// <summary>
        /// Standard normal draws of one scrambled Sobol replication with Brownian bridge: per path, one draw per step of the
        /// <paramref name="times"/> grid (the standardised increments of the bridge path).
        /// </summary>
        static double[][] SobolNormals(double[] times, int paths, uint replication)
        {
            int steps = times.Length - 1;
            var bridge = new BrownianBridge(new ReadOnlySpan<double>(times, 1, steps));
            var generator = new SobolGenerator(steps, SobolScramblingKind.LinearMatrixAndDigitalShift, 0x51D5EEDUL, replication, skipZeroPoint: false);
            var normals = new double[paths][];
            var z = new double[steps];
            var w = new double[steps]; // W(t_1) .. W(t_steps)
            for (int p = 0; p < paths; p++)
            {
                generator.NextGaussians(z);
                bridge.BuildPath(z, w);
                var row = new double[steps];
                for (int t = 0; t < steps; t++)
                    row[t] = (w[t] - (t == 0 ? 0.0 : w[t - 1])) / Math.Sqrt(times[t + 1] - times[t]);
                normals[p] = row;
            }
            return normals;
        }

        static double Mean(double[] values)
        {
            double sum = 0.0;
            foreach (double v in values) sum += v;
            return sum / values.Length;
        }

        static double StandardError(double[] replicationMeans)
        {
            double mean = Mean(replicationMeans), sum = 0.0;
            foreach (double v in replicationMeans) sum += (v - mean) * (v - mean);
            return Math.Sqrt(sum / (replicationMeans.Length - 1) / replicationMeans.Length);
        }

        /// <summary>Black volatility of an undiscounted option price on a forward (the library's solver, on the discounted price with discount factor 1).</summary>
        static double ImpliedOf(OptionType type, double forward, double strike, double maturity, double undiscountedPrice) =>
            ImpliedVolatility.Black76(forward, strike, maturity, 1.0, undiscountedPrice, type);
    }
}
