using System;
using InFine.QuantFinance.ClosedForm;
using InFine.QuantFinance.Models.Concepts;
using InFine.QuantFinance.Pde;
using Xunit;
using Xunit.Abstractions;

namespace InFine.QuantFinance.LongstaffSchwartz.Tests
{
    /// <summary>
    /// Host tests of the multi-factor Longstaff-Schwartz (<see cref="MultiFactorLongstaffSchwartz"/>): none of them touches a
    /// Hybridizer type, so they run on any machine. The comparison with the GPU-path quadratic regressor is in
    /// <see cref="Test_MultiFactor_vs_Quadratic"/>.
    /// </summary>
    public class Test_MultiFactorLongstaffSchwartz
    {
        readonly ITestOutputHelper _output;

        public Test_MultiFactorLongstaffSchwartz(ITestOutputHelper output)
        {
            _output = output;
        }

        // --- basis -----------------------------------------------------------------------------------------------

        [Theory]
        [InlineData(1, 2, 3)]
        [InlineData(2, 2, 6)]
        [InlineData(3, 2, 10)]
        [InlineData(2, 3, 10)]
        [InlineData(5, 2, 21)]
        [InlineData(4, 0, 1)]
        public void BasisHasBinomialSize(int d, int p, int expected)
        {
            Assert.Equal(expected, new PolynomialBasis(d, p).Count);
            Assert.Equal(expected + 1, new PolynomialBasis(d, p, true).Count);
        }

        [Fact]
        public void BasisOfTwoVariablesDegreeTwoIsTheUsualOne()
        {
            var basis = new PolynomialBasis(2, 2);
            var phi = new double[6];
            basis.Evaluate(new[] { 3.0, 5.0 }, 0, 0.0, phi);
            // constant, then degree 1 (x1, x2), then degree 2 (x1^2, x1 x2, x2^2): every monomial of degree <= 2 exactly once.
            Assert.Equal(1.0, phi[0]);
            Assert.Equal(new[] { 3.0, 5.0 }, new[] { phi[1], phi[2] });
            var degree2 = new[] { phi[3], phi[4], phi[5] };
            Array.Sort(degree2);
            Assert.Equal(new[] { 9.0, 15.0, 25.0 }, degree2);
        }

        [Fact]
        public void BasisPayoffIsTheLastFunction()
        {
            var basis = new PolynomialBasis(2, 1, true);
            var phi = new double[4];
            basis.Evaluate(new[] { 3.0, 5.0 }, 0, 7.5, phi);
            Assert.Equal(7.5, phi[3]);
        }

        // --- regressor -------------------------------------------------------------------------------------------

        static void Sample(int n, int d, int seed, out double[] states, out double[] payoffs)
        {
            var rng = new System.Random(seed);
            states = new double[n * d];
            payoffs = new double[n];
            for (int s = 0; s < n; ++s)
            {
                double max = 0.0;
                for (int i = 0; i < d; ++i)
                {
                    double x = 80.0 + 40.0 * rng.NextDouble();   // spots between 80 and 120, as in the option tests
                    states[s * d + i] = x;
                    max = Math.Max(max, x);
                }
                payoffs[s] = Math.Max(0.0, max - 100.0);
            }
        }

        [Fact]
        public void RegressorRecoversAnExactPolynomial()
        {
            // y = 3 - 0.5 x1 + 0.02 x2 + 0.01 x1^2 - 0.004 x1 x2 + 0.003 x2^2, noise free: any correct least squares returns it.
            var basis = new PolynomialBasis(2, 2);
            Sample(500, 2, 11, out double[] x, out double[] h);
            var y = new double[500];
            for (int s = 0; s < 500; ++s)
            {
                double a = x[2 * s], b = x[2 * s + 1];
                y[s] = 3.0 - 0.5 * a + 0.02 * b + 0.01 * a * a - 0.004 * a * b + 0.003 * b * b;
            }
            foreach (var scaling in new[] { RegressionScaling.None, RegressionScaling.Standardize })
            {
                var reg = MultiFactorRegressor.Fit(basis, scaling, 500, x, h, y);
                for (int s = 0; s < 500; s += 37)
                    Assert.Equal(y[s], reg.Evaluate(x, 2 * s, h[s]), 6);   // 1e-6 absolute on values of order 10: conditioning of raw degree-2 spots
                var other = new[] { 91.0, 107.0 };
                Assert.Equal(3.0 - 0.5 * 91 + 0.02 * 107 + 0.01 * 91 * 91 - 0.004 * 91 * 107 + 0.003 * 107 * 107, reg.Evaluate(other, 0, 7.0), 5);
            }
        }

        [Fact]
        public void RegressorMatchesNormalEquationsSolvedIndependently()
        {
            // Noisy data, degree 2 in 2 variables, raw variables of order 1 (so that the normal equations are well conditioned):
            // the QR coefficients must equal those of X^T X c = X^T y solved by Gaussian elimination with partial pivoting.
            int n = 400, d = 2;
            var basis = new PolynomialBasis(d, 2);
            var rng = new System.Random(5);
            var x = new double[n * d];
            var h = new double[n];
            var y = new double[n];
            for (int s = 0; s < n; ++s)
            {
                x[2 * s] = 0.5 + rng.NextDouble();
                x[2 * s + 1] = 0.5 + rng.NextDouble();
                y[s] = Math.Sin(3.0 * x[2 * s]) * x[2 * s + 1] + 0.1 * (rng.NextDouble() - 0.5);
            }
            int m = basis.Count;
            var gram = new double[m, m + 1];
            var phi = new double[m];
            for (int s = 0; s < n; ++s)
            {
                basis.Evaluate(x, 2 * s, 0.0, phi);
                for (int i = 0; i < m; ++i)
                {
                    for (int j = 0; j < m; ++j) gram[i, j] += phi[i] * phi[j];
                    gram[i, m] += phi[i] * y[s];
                }
            }
            double[] expected = GaussianElimination(gram, m);
            var reg = MultiFactorRegressor.Fit(basis, RegressionScaling.None, n, x, h, y);
            double[] c = reg.Coefficients;
            for (int k = 0; k < m; ++k)
                Assert.True(Math.Abs(c[k] - expected[k]) <= 1e-9 * (1.0 + Math.Abs(expected[k])), $"coefficient {k}: {c[k]} vs {expected[k]}");
        }

        static double[] GaussianElimination(double[,] a, int n)
        {
            for (int col = 0; col < n; ++col)
            {
                int pivot = col;
                for (int r = col + 1; r < n; ++r) if (Math.Abs(a[r, col]) > Math.Abs(a[pivot, col])) pivot = r;
                for (int k = 0; k <= n; ++k) { double t = a[col, k]; a[col, k] = a[pivot, k]; a[pivot, k] = t; }
                for (int r = col + 1; r < n; ++r)
                {
                    double f = a[r, col] / a[col, col];
                    for (int k = col; k <= n; ++k) a[r, k] -= f * a[col, k];
                }
            }
            var x = new double[n];
            for (int i = n - 1; i >= 0; --i)
            {
                double s = a[i, n];
                for (int j = i + 1; j < n; ++j) s -= a[i, j] * x[j];
                x[i] = s / a[i, i];
            }
            return x;
        }

        [Fact]
        public void ScalingDoesNotChangeTheFittedFunction()
        {
            // Same polynomial space: raw and standardised fits agree as functions (not as coefficients) up to rounding.
            var basis = new PolynomialBasis(2, 3);
            Sample(2000, 2, 3, out double[] x, out double[] h);
            var y = new double[2000];
            var rng = new System.Random(8);
            for (int s = 0; s < 2000; ++s) y[s] = Math.Max(x[2 * s], x[2 * s + 1]) * 0.1 + rng.NextDouble();
            var raw = MultiFactorRegressor.Fit(basis, RegressionScaling.None, 2000, x, h, y);
            var std = MultiFactorRegressor.Fit(basis, RegressionScaling.Standardize, 2000, x, h, y);
            for (int s = 0; s < 2000; s += 97)
                Assert.Equal(raw.Evaluate(x, 2 * s, 0.0), std.Evaluate(x, 2 * s, 0.0), 6);
        }

        [Fact]
        public void RegressorRefusesTooFewPointsOrRankDeficiency()
        {
            var basis = new PolynomialBasis(1, 2);
            var x = new[] { 1.0, 2.0 };
            Assert.False(MultiFactorRegressor.TryFit(basis, RegressionScaling.None, 2, x, null, new[] { 1.0, 2.0 }, out var r));
            Assert.Null(r);
            // 10 identical points: the columns 1, x, x^2 are proportional.
            var same = new double[10];
            for (int i = 0; i < 10; ++i) same[i] = 1.5;
            Assert.False(MultiFactorRegressor.TryFit(basis, RegressionScaling.None, 10, same, null, same, out r));
            Assert.Throws<InvalidOperationException>(() => MultiFactorRegressor.Fit(basis, RegressionScaling.None, 10, same, null, same));
        }

        // --- paths ------------------------------------------------------------------------------------------------

        /// <summary>Standard normals from System.Random (seeded: reproducible), polar Box-Muller, antithetic pairs.</summary>
        internal sealed class AntitheticNormals
        {
            readonly System.Random _rng;
            double[] _previous;
            bool _flip;
            double _spare;
            bool _hasSpare;

            public AntitheticNormals(int seed) { _rng = new System.Random(seed); }

            double Next()
            {
                if (_hasSpare) { _hasSpare = false; return _spare; }
                double u, v, q;
                do
                {
                    u = 2.0 * _rng.NextDouble() - 1.0;
                    v = 2.0 * _rng.NextDouble() - 1.0;
                    q = u * u + v * v;
                } while (q >= 1.0 || q == 0.0);
                double f = Math.Sqrt(-2.0 * Math.Log(q) / q);
                _spare = v * f;
                _hasSpare = true;
                return u * f;
            }

            public void Fill(double[] z)
            {
                if (_flip)
                {
                    for (int i = 0; i < z.Length; ++i) z[i] = -_previous[i];
                }
                else
                {
                    for (int i = 0; i < z.Length; ++i) z[i] = Next();
                    _previous = (double[])z.Clone();
                }
                _flip = !_flip;
            }
        }

        internal static double[] UniformTimes(double maturity, int steps)
        {
            var t = new double[steps + 1];
            for (int i = 0; i <= steps; ++i) t[i] = maturity * i / steps;
            return t;
        }

        [Fact]
        public void SimulatedAssetsHaveTheForwardAndTheCorrelation()
        {
            // Two assets, rho = 0.6: E[S_T] = S0 exp((r - q) T) and corr(ln S1, ln S2) = rho (mean error ~ 1e-3 at 100k paths).
            int n = 100000;
            var c = CholeskyCorrelationOf(0.6);
            var normals = new AntitheticNormals(1);
            double[] times = UniformTimes(1.0, 4);
            var paths = MultiAssetPaths.SimulateBlackScholes(new[] { 100.0, 100.0 }, new[] { 0.2, 0.3 }, new[] { 0.03, 0.01 }, 0.05, c, times, n, normals.Fill);
            double m1 = 0, m2 = 0, l1 = 0, l2 = 0, l11 = 0, l22 = 0, l12 = 0;
            for (int s = 0; s < n; ++s)
            {
                double a = paths[s, 4, 0], b = paths[s, 4, 1];
                m1 += a; m2 += b;
                double la = Math.Log(a), lb = Math.Log(b);
                l1 += la; l2 += lb; l11 += la * la; l22 += lb * lb; l12 += la * lb;
            }
            m1 /= n; m2 /= n; l1 /= n; l2 /= n;
            Assert.Equal(100.0 * Math.Exp(0.02), m1, 0, MidpointRounding.AwayFromZero);   // within 0.5 (std error ~ 0.07 at sigma 0.2)
            Assert.True(Math.Abs(m1 - 100.0 * Math.Exp(0.02)) < 0.5);
            Assert.True(Math.Abs(m2 - 100.0 * Math.Exp(0.04)) < 0.6);
            double cov = l12 / n - l1 * l2, v1 = l11 / n - l1 * l1, v2 = l22 / n - l2 * l2;
            Assert.True(Math.Abs(cov / Math.Sqrt(v1 * v2) - 0.6) < 0.01);
            Assert.Equal(0.2 * 0.2, v1, 2);
            Assert.Equal(0.3 * 0.3, v2, 2);
        }

        internal static CholeskyCorrelation CholeskyCorrelationOf(double rho)
        {
            return CholeskyCorrelation.FromCorrelation(new[,] { { 1.0, rho }, { rho, 1.0 } });
        }

        // --- single asset against the finite-difference engine ---------------------------------------------------

        const double Spot = 1.0, Strike = 1.1, Rate = 0.06, Vol = 0.3, Maturity = 1.0;

        double PdeBermudanPut(int dates)
        {
            var exercise = new double[dates];
            for (int i = 0; i < dates; ++i) exercise[i] = Maturity * (i + 1) / dates;
            var market = PdeMarket.BlackScholes(Spot, Rate, 0.0, Vol);
            return new FdBlackScholesVanillaEngine(market, new PdeOptions { TimeSteps = 2000, SpaceNodes = 1000 })
                .Bermudan(OptionType.Put, Strike, Maturity, exercise).Price;
        }

        static LongstaffSchwartzResult[] SingleAssetPut(int dates, int paths, int degree, bool includePayoff)
        {
            var times = UniformTimes(Maturity, dates);
            var product = new BasketCashFlow(new[] { 1.0 }, Strike, false);
            var solver = new MultiFactorLongstaffSchwartz(product, MultiFactorLongstaffSchwartz.FlatDiscountFactors(Rate, times), null, degree, includePayoff, RegressionScaling.Standardize);
            var one = CholeskyCorrelation.Independent(1);
            var train = MultiAssetPaths.SimulateBlackScholes(new[] { Spot }, new[] { Vol }, new[] { 0.0 }, Rate, one, times, paths, new AntitheticNormals(101).Fill);
            var fresh = MultiAssetPaths.SimulateBlackScholes(new[] { Spot }, new[] { Vol }, new[] { 0.0 }, Rate, one, times, paths, new AntitheticNormals(202).Fill);
            return new[] { solver.Value(solver.Train(train), fresh), solver.Price(train) };
        }

        [Fact]
        public void BermudanPutOneFactorMatchesThePdeAtTheSameDates()
        {
            // S = 1, K = 1.1, r = 6%, sigma = 30%, T = 1, 50 exercise dates: PDE Bermudan on 2000 steps x 1000 nodes at the same dates
            // (the exercise dates are on the PDE time grid, so there is no time-discretisation gap: its error is ~1e-5).
            // LS with the quadratic basis, 100k antithetic paths, fitted on seed 101 and priced on independent paths (seed 202).
            // The value of a fitted policy cannot exceed the true value, so the out-of-sample price is at most reference + 4 standard
            // errors (+1e-4 for the PDE error); it is below it by the policy's low bias, which a quadratic basis keeps under 1e-3
            // (0.1 on a notional of 100) plus sampling noise.
            double reference = PdeBermudanPut(50);
            var r = SingleAssetPut(50, 100000, 2, false);
            _output.WriteLine($"PDE Bermudan {reference:F6}  LS out-of-sample {r[0].Price:F6} (se {r[0].StandardError:E2})  in-sample {r[1].Price:F6} (se {r[1].StandardError:E2})");
            Assert.True(r[0].Price <= reference + 4.0 * r[0].StandardError + 1e-4, "out-of-sample LS above the true value");
            Assert.True(r[0].Price >= reference - 4.0 * r[0].StandardError - 1e-3, "out-of-sample LS too far below the true value");
            Assert.True(Math.Abs(r[1].Price - reference) <= 4.0 * r[1].StandardError + 1e-3, "in-sample LS too far from the true value");
        }

        [Fact]
        public void DailyBermudanPutOneFactorMatchesTheAmericanPdeRichardsonLimit()
        {
            // 250 exercise dates are daily exercise for a one-year option. The American PDE price is first order in time (projection),
            // so the reference is 2 P(2N) - P(N), N = 2000 steps, 1000 nodes. Daily exercise is worth slightly less than continuous
            // exercise, so the LS price is compared with the PDE Bermudan at the same dates (tolerance of the test above), and the
            // American limit is required to bound it from above.
            double american = 2.0 * AmericanPut(4000) - AmericanPut(2000);
            double daily = PdeBermudanPut(250);
            var r = SingleAssetPut(250, 100000, 2, false);
            _output.WriteLine($"PDE American (Richardson) {american:F6}  PDE Bermudan daily {daily:F6}  LS out-of-sample {r[0].Price:F6} (se {r[0].StandardError:E2})");
            Assert.True(daily <= american + 1e-5, "Bermudan above American");
            Assert.True(american - daily < 2e-3, "daily exercise too far from continuous exercise");
            Assert.True(r[0].Price <= american + 4.0 * r[0].StandardError + 1e-4, "LS above the American value");
            Assert.True(r[0].Price >= daily - 4.0 * r[0].StandardError - 1e-3, "LS too far below the daily Bermudan");
        }

        static double AmericanPut(int steps)
        {
            var market = PdeMarket.BlackScholes(Spot, Rate, 0.0, Vol);
            return new FdBlackScholesVanillaEngine(market, new PdeOptions { TimeSteps = steps, SpaceNodes = 1000 }).American(OptionType.Put, Strike, Maturity).Price;
        }

        [Fact]
        public void PricingOnTheTrainingPathsEqualsValuingTheTrainedPolicyOnThem()
        {
            // Backward induction and the forward application of the same rules are the same exercise decisions path by path.
            const int dates = 20;
            var times = UniformTimes(Maturity, dates);
            var solver = new MultiFactorLongstaffSchwartz(new BasketCashFlow(new[] { 1.0 }, Strike, false), MultiFactorLongstaffSchwartz.FlatDiscountFactors(Rate, times));
            var paths = MultiAssetPaths.SimulateBlackScholes(new[] { Spot }, new[] { Vol }, new[] { 0.0 }, Rate, CholeskyCorrelation.Independent(1), times, 5000, new AntitheticNormals(7).Fill);
            LongstaffSchwartzResult a = solver.Price(paths);
            LongstaffSchwartzResult b = solver.Value(solver.Train(paths), paths);
            Assert.Equal(a.Price, b.Price, 12);
            Assert.Equal(a.StandardError, b.StandardError, 12);
            Assert.Equal(a.ExercisedPathCount, b.ExercisedPathCount);
            Assert.True(a.ExercisedPathCount > 0);
        }

        // --- Bermudan max call on two assets ---------------------------------------------------------------------

        /// <summary>
        /// Two-asset Bermudan max call, S0 = 90 / 100 / 110 on both assets, K = 100, r = 5%, dividend yield 10%, sigma = 20%,
        /// rho = 0, T = 3 years, 9 equally spaced exercise dates (the last is maturity). Reference prices 8.08, 13.90 and 21.34:
        /// Glasserman, Monte Carlo Methods in Financial Engineering (2004), section 8.7, from Broadie and Glasserman (2004) and
        /// Andersen and Broadie, "Primal-dual simulation algorithm for pricing multidimensional American options", Management
        /// Science 50(9) (2004), 1222-1234 (their Table 2 uses S0 = 90 and the same market). Values quoted to two decimals as
        /// reproduced in arXiv:2201.02587 (call on the maximum of two assets); the stated precision is therefore 0.005.
        /// </summary>
        [Theory]
        [InlineData(90.0, 8.08)]
        [InlineData(100.0, 13.90)]
        [InlineData(110.0, 21.34)]
        public void BermudanMaxCallOnTwoAssetsMatchesTheLiterature(double s0, double reference)
        {
            var times = UniformTimes(3.0, 9);
            var corr = CholeskyCorrelation.Independent(2);
            double[] spots = { s0, s0 }, vols = { 0.2, 0.2 }, yields = { 0.1, 0.1 };
            var solver = new MultiFactorLongstaffSchwartz(new MaxCallCashFlow(100.0, 2), MultiFactorLongstaffSchwartz.FlatDiscountFactors(0.05, times), null, 3, true);
            var train = MultiAssetPaths.SimulateBlackScholes(spots, vols, yields, 0.05, corr, times, 500000, new AntitheticNormals(31).Fill);
            var fresh = MultiAssetPaths.SimulateBlackScholes(spots, vols, yields, 0.05, corr, times, 500000, new AntitheticNormals(32).Fill);
            LongstaffSchwartzResult r = solver.Value(solver.Train(train), fresh);
            _output.WriteLine($"S0 {s0}: reference {reference}  LS {r.Price:F4} (se {r.StandardError:F4})  bias {r.Price - reference:F4}");
            // 500k antithetic paths for the fit and 500k independent ones for the price, degree 3 plus the payoff as basis function,
            // QR with standardised variables; seeds 31 / 32.
            // Upper side: the value of a fitted policy cannot exceed the true value (reference rounded to 0.005), so at most
            // reference + 0.005 + 4 standard errors.
            // Lower side: the policy is suboptimal; published LS lower bounds on this problem sit 0.01-0.05 below the true value
            // (Broadie-Glasserman and Andersen-Broadie report lower biases of that size for 2 assets), hence a 0.05 allowance
            // on top of reference - 0.005 - 4 standard errors. The measured bias is 0.02-0.05, one to two standard errors.
            Assert.True(r.Price <= reference + 0.005 + 4.0 * r.StandardError, $"LS {r.Price} above the true value {reference}");
            Assert.True(r.Price >= reference - 0.005 - 0.05 - 4.0 * r.StandardError, $"LS {r.Price} too far below {reference}");
            Assert.True(r.StandardError < 0.03, "standard error unexpectedly large");
        }

        // --- two correlated assets against a one-dimensional PDE (geometric basket) -------------------------------

        /// <summary>
        /// Put on the geometric mean of two assets, <c>max(0, K - sqrt(S1 S2))</c>. For two correlated geometric Brownian motions
        /// the geometric mean is itself a geometric Brownian motion, so the two-asset option has an exact one-dimensional
        /// reference (see <see cref="GeometricBasketMatchesTheOneDimensionalPde"/>).
        /// </summary>
        sealed class GeometricMeanPut : IMultiAssetCashFlowSource
        {
            readonly double _strike;
            public GeometricMeanPut(double strike) { _strike = strike; }
            public int AssetCount { get { return 2; } }
            public double FlowIfExercise(double[] spots) { return Math.Max(0.0, _strike - Math.Sqrt(spots[0] * spots[1])); }
        }

        [Fact]
        public void GeometricBasketMatchesTheOneDimensionalPde()
        {
            // G = sqrt(S1 S2) is lognormal with sigma_G^2 = (s1^2 + s2^2 + 2 rho s1 s2) / 4 and, with q the mean dividend yield, the
            // drift of a lognormal asset of yield q_G = q + (s1^2 + s2^2 - 2 rho s1 s2) / 8 (derived from
            // ln G = (ln S1 + ln S2) / 2). So the two-asset Bermudan put on G equals the one-dimensional Bermudan put on a Black-Scholes
            // asset (G0, sigma_G, q_G): PDE reference at 2000 steps x 1000 nodes on the same 50 dates. LS regresses on the two spots
            // (degree 2, with the payoff as an extra function), which cannot represent sqrt(S1 S2) exactly: a genuine policy bias.
            double s1 = 0.30, s2 = 0.20, rho = 0.5, q1 = 0.02, q2 = 0.04, rate = 0.06, strike = 1.1;
            double sigmaG = Math.Sqrt((s1 * s1 + s2 * s2 + 2.0 * rho * s1 * s2) / 4.0);
            double qG = 0.5 * (q1 + q2) + (s1 * s1 + s2 * s2 - 2.0 * rho * s1 * s2) / 8.0;
            const int dates = 50;
            var exercise = new double[dates];
            for (int i = 0; i < dates; ++i) exercise[i] = (i + 1.0) / dates;
            var pde = new FdBlackScholesVanillaEngine(PdeMarket.BlackScholes(1.0, rate, qG, sigmaG), new PdeOptions { TimeSteps = 2000, SpaceNodes = 1000 });
            double bermudan = pde.Bermudan(OptionType.Put, strike, 1.0, exercise).Price;
            double european = pde.European(OptionType.Put, strike, 1.0).Price;

            var times = UniformTimes(1.0, dates);
            var corr = CholeskyCorrelation.FromCorrelation(new[,] { { 1.0, rho }, { rho, 1.0 } });
            double[] spots = { 1.0, 1.0 }, vols = { s1, s2 }, yields = { q1, q2 };
            double[] df = MultiFactorLongstaffSchwartz.FlatDiscountFactors(rate, times);
            var train = MultiAssetPaths.SimulateBlackScholes(spots, vols, yields, rate, corr, times, 200000, new AntitheticNormals(41).Fill);
            var fresh = MultiAssetPaths.SimulateBlackScholes(spots, vols, yields, rate, corr, times, 200000, new AntitheticNormals(42).Fill);

            var solver = new MultiFactorLongstaffSchwartz(new GeometricMeanPut(strike), df, null, 2, true);
            LongstaffSchwartzResult ls = solver.Value(solver.Train(train), fresh);
            _output.WriteLine($"PDE Bermudan {bermudan:F6}  LS (2 assets) {ls.Price:F6} (se {ls.StandardError:E2})  bias {ls.Price - bermudan:E2}");
            Assert.True(ls.Price <= bermudan + 4.0 * ls.StandardError + 1e-4, "LS above the true value");
            Assert.True(ls.Price >= bermudan - 4.0 * ls.StandardError - 2e-3, "LS too far below the true value");

            // Exercise at maturity only: no regression at all, plain discounted mean, unbiased: within 4 standard errors of the PDE European.
            var maturityOnly = new MultiFactorLongstaffSchwartz(new GeometricMeanPut(strike), df, new[] { dates });
            LongstaffSchwartzResult eu = maturityOnly.Price(fresh);
            _output.WriteLine($"PDE European {european:F6}  MC {eu.Price:F6} (se {eu.StandardError:E2})");
            Assert.True(Math.Abs(eu.Price - european) <= 4.0 * eu.StandardError, "European Monte Carlo price off the PDE");
            Assert.True(eu.Price < ls.Price, "early exercise has value here");
        }
    }
}
