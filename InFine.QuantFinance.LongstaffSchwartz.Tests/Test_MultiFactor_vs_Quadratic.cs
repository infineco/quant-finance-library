using System;
using InFine.QuantFinance.ClosedForm;
using InFine.QuantFinance.Models.Concepts;
using InFine.QuantFinance.Pde;
using InFine.QuantFinance.Scheduling;
using InFine.QuantFinance.TestSupport;
using Hybridizer.Runtime.CUDAImports;
using Xunit;
using Xunit.Abstractions;

namespace InFine.QuantFinance.LongstaffSchwartz.Tests
{
    /// <summary>
    /// The one-variable case of <see cref="MultiFactorRegressor"/> against <see cref="QuadraticUnivariateRegressorStruct"/>, the
    /// regressor of the GPU path, and the existing <see cref="LongstaffSchwartz{Spot, Discounting, CashFlowSource, Regressor, ParallelExecutor}"/>
    /// on the same paths. These touch Hybridizer types, so they are skipped where the Hybridizer runtime does not load (arm64).
    /// </summary>
    public class Test_MultiFactor_vs_Quadratic
    {
        readonly ITestOutputHelper _output;

        public Test_MultiFactor_vs_Quadratic(ITestOutputHelper output)
        {
            _output = output;
        }

        [HybridizerFact]
        public void OneVariableRegressorReproducesTheQuadraticRegressorCoefficients()
        {
            // Same data, same least-squares problem: 400 points in [0.5, 1.5] (so that the 3 x 3 normal equations of the quadratic
            // regressor, solved by Cramer's rule, have a condition number around 1e3), y = noisy smooth function.
            // The coefficients must agree to 1e-8 relative: QR and Cramer both reach ~1e-12 at this conditioning, and 1e-8 leaves
            // room for the cancellation in the determinant.
            int n = 400;
            var rng = new System.Random(17);
            var x = new double[n];
            var y = new double[n];
            var quadratic = new QuadraticUnivariateRegressorStruct();
            quadratic.Init(n);
            for (int s = 0; s < n; ++s)
            {
                x[s] = 0.5 + rng.NextDouble();
                y[s] = Math.Exp(-x[s]) + 0.05 * (rng.NextDouble() - 0.5);
                quadratic.Add(s, x[s], y[s], 1.0);
            }
            quadratic.Solve();
            double[] expected = { quadratic.res0, quadratic.res1, quadratic.res2 };

            var basis = new PolynomialBasis(1, 2);
            var reg = MultiFactorRegressor.Fit(basis, RegressionScaling.None, n, x, null, y);
            double[] c = reg.Coefficients;
            for (int k = 0; k < 3; ++k)
                Assert.True(Math.Abs(c[k] - expected[k]) <= 1e-8 * (1.0 + Math.Abs(expected[k])), $"coefficient {k}: {c[k]} vs {expected[k]}");

            // Standardised fit: other coefficients, same function.
            var scaled = MultiFactorRegressor.Fit(basis, RegressionScaling.Standardize, n, x, null, y);
            for (int s = 0; s < n; s += 23)
                Assert.True(Math.Abs(scaled.Evaluate(x, s, 0.0) - quadratic.Evaluate(x[s])) < 1e-9);
        }

        [HybridizerFact]
        public void ExistingQuadraticLongstaffSchwartzAndTheMultiFactorOneAgreeAndMatchThePde()
        {
            // Put S = 1, K = 1.1, r = 6%, sigma = 30%, T = 1, 50 exercise dates, 50k antithetic paths (the Hybridizer-free generator of
            // the multi-factor tests feeds both implementations, on the host C# executor of the existing class).
            // Both estimators are in-sample (fit and price on the same paths). They solve the same least-squares problems, so they
            // differ only through rounding and razor-edge exercise decisions: 5e-5 on a price of 0.15 (a handful of paths out of 50k
            // flipping, each worth about 1e-3 / 50k). Both are compared with the PDE Bermudan at the same dates within 4 standard
            // errors plus 1e-3 of policy bias.
            const int dates = 50, n = 50000;
            const double s0 = 1.0, strike = 1.1, rate = 0.06, vol = 0.3;
            double[] times = Test_MultiFactorLongstaffSchwartz.UniformTimes(1.0, dates);
            var paths = MultiAssetPaths.SimulateBlackScholes(new[] { s0 }, new[] { vol }, new[] { 0.0 }, rate, CholeskyCorrelation.Independent(1), times, n,
                new Test_MultiFactorLongstaffSchwartz.AntitheticNormals(303).Fill);

            var spot = new ArrayDoubleSpot(n, times.Length);
            for (int i = 0; i < n; ++i)
                for (int t = 0; t < times.Length; ++t)
                    spot[i, t] = paths[i, t, 0];

            var product = new AmericanPut { Strike = strike, Spot = spot };
            var ls = new LongstaffSchwartz<ArrayDoubleSpot, ConstantRateDiscounting, AmericanPut, QuadraticUnivariateRegressorStruct, SequentialExecutor>
            {
                _dates = times,
                _exercise = new alignedstorage_int(n),
                _premium = new alignedstorage_double(n),
                _simulationCount = n,
                _datesCount = times.Length,
                discounting = new ConstantRateDiscounting(rate, new PrecalculatedSchedule(times)),
                observable = spot,
                product = product,
                regressor = new QuadraticUnivariateRegressorStruct(),
                executor = new SequentialExecutor(),
            };
            LSEntryPoint.CalculateSequential(ls, ls.GetHelperSerialReduction());
            double existing = ls.res[0] / n;

            var solver = new MultiFactorLongstaffSchwartz(new BasketCashFlow(new[] { 1.0 }, strike, false),
                MultiFactorLongstaffSchwartz.FlatDiscountFactors(rate, times), null, 2, false, RegressionScaling.None);
            LongstaffSchwartzResult multi = solver.Price(paths);

            var exercise = new double[dates];
            for (int i = 0; i < dates; ++i) exercise[i] = (i + 1.0) / dates;
            double reference = new FdBlackScholesVanillaEngine(PdeMarket.BlackScholes(s0, rate, 0.0, vol), new PdeOptions { TimeSteps = 2000, SpaceNodes = 1000 })
                .Bermudan(OptionType.Put, strike, 1.0, exercise).Price;

            _output.WriteLine($"existing quadratic LS {existing:F6}  multi-factor (d=1) {multi.Price:F6} (se {multi.StandardError:E2})  PDE Bermudan {reference:F6}");
            Assert.True(Math.Abs(existing - multi.Price) < 5e-5, $"existing {existing} vs multi-factor {multi.Price}");
            Assert.True(Math.Abs(existing - reference) <= 4.0 * multi.StandardError + 1e-3);
            Assert.True(Math.Abs(multi.Price - reference) <= 4.0 * multi.StandardError + 1e-3);
        }
    }
}
