using System;
using InFine.QuantFinance.ClosedForm;
using InFine.QuantFinance.Market;
using Xunit;

namespace InFine.QuantFinance.Pde.Tests
{
    /// <summary>
    /// European options against the Black-Scholes closed form of InFine.QuantFinance.ClosedForm (an independent
    /// implementation): price and Greeks, convergence orders, time-dependent rates and volatility, local-volatility sanity.
    /// </summary>
    public class EuropeanEngineTests
    {
        private static PdeOptions Fine => new PdeOptions { TimeSteps = 400, SpaceNodes = 400 };

        [Theory]
        [InlineData(100.0, 1.0, 0.20, 0.05, 0.02)]
        [InlineData(80.0, 0.5, 0.30, 0.03, 0.00)]
        [InlineData(120.0, 2.0, 0.15, 0.01, 0.04)]
        [InlineData(100.0, 0.1, 0.25, 0.05, 0.02)]
        [InlineData(95.0, 5.0, 0.35, 0.04, 0.01)]
        [InlineData(110.0, 1.0, 0.60, -0.01, 0.00)]
        public void PriceAndGreeksMatchBlackScholes(double strike, double maturity, double vol, double rate, double yield)
        {
            // 400 x 400 nodes: the measured error of the scheme is second order, about 5e-5 on a price of 10 and 6.5e-4 on a
            // price of 20 with a 60% volatility (the domain is then six standard deviations wide in absolute terms), so the
            // price tolerance is 1e-4 + 5e-5 of the price: a margin of at least 1.7, far below a cent. Delta, gamma and theta
            // come from the same solution; their errors are measured at about 3e-5, 3e-6 and 4e-4 on the default grid and
            // shrink with the grid, and the tolerances below keep a factor of at least 5.
            var market = PdeMarket.BlackScholes(100.0, rate, yield, vol);
            var engine = new FdBlackScholesVanillaEngine(market, Fine);
            foreach (var type in new[] { OptionType.Call, OptionType.Put })
            {
                var expected = BlackScholes.Greeks(type, 100.0, strike, maturity, rate, yield, vol);
                var actual = engine.European(type, strike, maturity);
                var what = $"{type} K={strike} T={maturity} vol={vol}";
                Approx.Close(expected.Price, actual.Price, 1e-4 + 5e-5 * expected.Price, what + " price");
                Approx.Close(expected.Delta, actual.Delta, 2e-4, what + " delta");
                Approx.Close(expected.Gamma, actual.Gamma, 2e-5, what + " gamma");
                Approx.Close(expected.Theta, actual.Theta, 2e-3, what + " theta");
            }
        }

        [Fact]
        public void DefaultOptionsGiveAboutOneBasisPointOfTheStrike()
        {
            // The documented defaults (100 time steps, 200 nodes) have a measured price error below 9e-4 on these cases
            // (a notional of 100); 2e-3 asserts that they stay usable.
            var market = PdeMarket.BlackScholes(100.0, 0.05, 0.02, 0.2);
            var engine = new FdBlackScholesVanillaEngine(market);
            foreach (var strike in new[] { 70.0, 90.0, 100.0, 110.0, 140.0 })
                foreach (var type in new[] { OptionType.Call, OptionType.Put })
                {
                    var expected = BlackScholes.Price(type, 100.0, strike, 1.0, 0.05, 0.02, 0.2);
                    Approx.Close(expected, engine.European(type, strike, 1.0).Price, 2e-3, $"{type} K={strike}");
                }
        }

        [Fact]
        public void SecondOrderInSpace()
        {
            // Time steps fixed very fine so that the space error dominates; halving the spacing (doubling the nodes) must
            // divide the error by 4. Measured ratios: 4.10, 4.05, 4.0. Accepted band [3.5, 4.5] (order 1.8 to 2.17).
            var market = PdeMarket.BlackScholes(100.0, 0.05, 0.02, 0.2);
            var expected = BlackScholes.Price(OptionType.Call, 100.0, 100.0, 1.0, 0.05, 0.02, 0.2);
            var nodes = new[] { 50, 100, 200, 400 };
            var errors = new double[nodes.Length];
            for (var i = 0; i < nodes.Length; i++)
            {
                var options = new PdeOptions { TimeSteps = 4000, SpaceNodes = nodes[i] };
                errors[i] = Math.Abs(new FdBlackScholesVanillaEngine(market, options).European(OptionType.Call, 100.0, 1.0).Price - expected);
            }
            for (var i = 1; i < errors.Length; i++)
            {
                var ratio = errors[i - 1] / errors[i];
                Assert.True(ratio > 3.5 && ratio < 4.5, $"space ratio {nodes[i - 1]}->{nodes[i]} nodes: {ratio:F3} (errors {errors[i - 1]:E3}, {errors[i]:E3})");
            }
        }

        [Fact]
        public void SecondOrderInTimeWithRannacherStart()
        {
            // Space fixed very fine (2000 nodes, error about 7e-6) so that the time error dominates down to 80 steps; halving
            // the time step must divide the error by 4. Measured ratios: 4.0, 3.96, 3.85.
            var market = PdeMarket.BlackScholes(100.0, 0.05, 0.02, 0.2);
            var expected = BlackScholes.Price(OptionType.Call, 100.0, 100.0, 1.0, 0.05, 0.02, 0.2);
            var steps = new[] { 10, 20, 40, 80 };
            var errors = new double[steps.Length];
            for (var i = 0; i < steps.Length; i++)
            {
                var options = new PdeOptions { TimeSteps = steps[i], SpaceNodes = 2000 };
                errors[i] = Math.Abs(new FdBlackScholesVanillaEngine(market, options).European(OptionType.Call, 100.0, 1.0).Price - expected);
            }
            for (var i = 1; i < errors.Length; i++)
            {
                var ratio = errors[i - 1] / errors[i];
                Assert.True(ratio > 3.5 && ratio < 4.5, $"time ratio {steps[i - 1]}->{steps[i]} steps: {ratio:F3} (errors {errors[i - 1]:E3}, {errors[i]:E3})");
            }
        }

        [Fact]
        public void ImplicitEulerIsFirstOrderInTime()
        {
            var market = PdeMarket.BlackScholes(100.0, 0.05, 0.02, 0.2);
            var expected = BlackScholes.Price(OptionType.Call, 100.0, 100.0, 1.0, 0.05, 0.02, 0.2);
            var steps = new[] { 10, 20, 40, 80 };
            var errors = new double[steps.Length];
            for (var i = 0; i < steps.Length; i++)
            {
                var options = new PdeOptions { TimeSteps = steps[i], SpaceNodes = 2000, Scheme = PdeScheme.ImplicitEuler };
                errors[i] = Math.Abs(new FdBlackScholesVanillaEngine(market, options).European(OptionType.Call, 100.0, 1.0).Price - expected);
            }
            for (var i = 1; i < errors.Length; i++)
            {
                var ratio = errors[i - 1] / errors[i];
                Assert.True(ratio > 1.8 && ratio < 2.3, $"implicit ratio {steps[i - 1]}->{steps[i]} steps: {ratio:F3}");
            }
        }

        [Fact]
        public void RannacherStartRemovesTheGammaNoiseOfPlainCrankNicolson()
        {
            // At-the-money, short maturity and few steps: the payoff kink excites oscillations that Crank-Nicolson does not
            // damp, which show first in gamma. The Rannacher start must cut the gamma error by at least a factor of 3.
            var market = PdeMarket.BlackScholes(100.0, 0.05, 0.0, 0.2);
            var expected = BlackScholes.Greeks(OptionType.Call, 100.0, 100.0, 0.05, 0.05, 0.0, 0.2);
            var plain = new FdBlackScholesVanillaEngine(market, new PdeOptions { TimeSteps = 10, SpaceNodes = 400, DampingSteps = 0 })
                .European(OptionType.Call, 100.0, 0.05);
            var damped = new FdBlackScholesVanillaEngine(market, new PdeOptions { TimeSteps = 10, SpaceNodes = 400, DampingSteps = 2 })
                .European(OptionType.Call, 100.0, 0.05);
            var plainError = Math.Abs(plain.Gamma - expected.Gamma);
            var dampedError = Math.Abs(damped.Gamma - expected.Gamma);
            Assert.True(dampedError * 3.0 < plainError, $"gamma error plain {plainError:E3}, damped {dampedError:E3}");
        }

        [Fact]
        public void ValueAtReadsTheSolutionAndRejectsSpotsOutsideTheGrid()
        {
            var market = PdeMarket.BlackScholes(100.0, 0.05, 0.02, 0.2);
            var result = new FdBlackScholesVanillaEngine(market, Fine).European(OptionType.Put, 100.0, 1.0);
            Assert.Equal(400, result.Values.Length);
            Assert.Equal(400, result.Spots.Length);
            // at a node ValueAt is the nodal value (the cubic interpolates its data)
            var node = 123;
            Approx.Close(result.Values[node], result.ValueAt(result.Spots[node]), 1e-12, "nodal value");
            // between nodes it follows the closed form: interpolation error O(h^4), swamped by the scheme error
            foreach (var spot in new[] { 70.0, 85.5, 100.0, 117.3, 140.0 })
            {
                Approx.Close(BlackScholes.Price(OptionType.Put, spot, 100.0, 1.0, 0.05, 0.02, 0.2), result.ValueAt(spot), 4e-4, $"value at {spot}");
            }
            Approx.Close(result.Price, result.ValueAt(100.0), 1e-12, "Price is the value at the spot");
            Assert.Throws<ArgumentOutOfRangeException>(() => result.ValueAt(result.Spots[0] * 0.5));
            Assert.Throws<ArgumentOutOfRangeException>(() => result.ValueAt(result.Spots[399] * 2.0));
            result.Evaluate(100.0, out var value, out var delta, out var gamma);
            Assert.Equal(result.Price, value);
            Assert.Equal(result.Delta, delta);
            Assert.Equal(result.Gamma, gamma);
        }

        [Fact]
        public void FlatCurveEqualsFlatRate()
        {
            var reference = new DateOnly(2025, 1, 2);
            var rates = new FlatForward(reference, 0.05, DayCounter.Actual365Fixed);
            var yields = new FlatForward(reference, 0.02, DayCounter.Actual365Fixed);
            var viaCurves = new FdBlackScholesVanillaEngine(
                new PdeMarket(100.0, LocalVolatilities.Constant(0.2), new CurveRate(rates), new CurveRate(yields)), Fine);
            var viaFlat = new FdBlackScholesVanillaEngine(PdeMarket.BlackScholes(100.0, 0.05, 0.02, 0.2), Fine);
            Approx.Close(viaFlat.European(OptionType.Call, 105.0, 1.5).Price, viaCurves.European(OptionType.Call, 105.0, 1.5).Price, 1e-12, "curve vs flat");
        }

        [Fact]
        public void NonFlatCurvesGiveBlackScholesAtTheEffectiveRates()
        {
            // For deterministic rates the European price is Black-Scholes at r = -ln P(T) / T and q = -ln Q(T) / T (only the
            // integrals matter). Log-linear discount factors: piecewise-constant forwards, so the rate has kinks at the
            // pillars (the step integral is exact, the second-order scheme loses a little at the kinks): tolerance 3e-4.
            var reference = new DateOnly(2025, 1, 2);
            var pillars = new[] { 0.25, 0.5, 1.0, 2.0 };
            var forwardsR = new[] { 0.020, 0.030, 0.045, 0.040 };
            var forwardsQ = new[] { 0.010, 0.015, 0.030, 0.020 };
            var rateCurve = Curve(reference, pillars, forwardsR);
            var yieldCurve = Curve(reference, pillars, forwardsQ);
            var market = new PdeMarket(100.0, LocalVolatilities.Constant(0.25), new CurveRate(rateCurve), new CurveRate(yieldCurve));
            var engine = new FdBlackScholesVanillaEngine(market, Fine);
            foreach (var maturity in new[] { 0.7, 1.5 })
            {
                var r = -Math.Log(rateCurve.DiscountFactor(maturity)) / maturity;
                var q = -Math.Log(yieldCurve.DiscountFactor(maturity)) / maturity;
                foreach (var type in new[] { OptionType.Call, OptionType.Put })
                {
                    var expected = BlackScholes.Price(type, 100.0, 105.0, maturity, r, q, 0.25);
                    Approx.Close(expected, engine.European(type, 105.0, maturity).Price, 3e-4, $"{type} T={maturity}");
                }
            }
        }

        private static InterpolatedDiscountCurve Curve(DateOnly reference, double[] times, double[] forwards)
        {
            var factors = new double[times.Length];
            var logDf = 0.0;
            var previous = 0.0;
            for (var i = 0; i < times.Length; i++)
            {
                logDf -= forwards[i] * (times[i] - previous);
                factors[i] = Math.Exp(logDf);
                previous = times[i];
            }
            return new InterpolatedDiscountCurve(reference, DayCounter.Actual365Fixed, times, factors, CurveInterpolation.LogLinearDiscount);
        }

        [Fact]
        public void TimeDependentVolatilityGivesBlackScholesWithTheRootMeanSquareVolatility()
        {
            // sigma(t) linear from 0.15 to 0.35 over [0, 2]; European price is Black-Scholes with
            // sigma_eff^2 = (1/T) integral of sigma^2 dt, here with T = 1.5. The integrand is smooth, so the second-order
            // scheme keeps its accuracy: tolerance 3e-4.
            var vol = LocalVolatilities.TimeDependent(new[] { 0.0, 2.0 }, new[] { 0.15, 0.35 });
            var market = new PdeMarket(100.0, vol, new FlatRate(0.04), new FlatRate(0.01));
            var engine = new FdBlackScholesVanillaEngine(market, Fine);
            const double maturity = 1.5;
            const double slope = 0.10; // (0.35 - 0.15) / 2
            // integral of (0.15 + slope t)^2 dt from 0 to T = (0.15 + slope T)^3 / (3 slope) - 0.15^3 / (3 slope)
            var integral = (Math.Pow(0.15 + slope * maturity, 3) - Math.Pow(0.15, 3)) / (3.0 * slope);
            var effective = Math.Sqrt(integral / maturity);
            foreach (var type in new[] { OptionType.Call, OptionType.Put })
            {
                var expected = BlackScholes.Price(type, 100.0, 95.0, maturity, 0.04, 0.01, effective);
                Approx.Close(expected, engine.European(type, 95.0, maturity).Price, 3e-4, $"{type}");
            }
        }

        [Fact]
        public void LocalVolatilityShapedSmokeTest()
        {
            // sigma(t, S) with a skew and a time decay, no closed form: the solution must be finite and monotone in the spot
            // and obey put-call parity, C - P = S exp(-qT) - K exp(-rT), which is model-free (the discretisation preserves it
            // to the scheme error; measured about 1e-4, tolerance 1e-3).
            LocalVolatility skew = (t, s) => 0.15 + 0.10 * Math.Exp(-t) / (1.0 + Math.Pow(s / 100.0, 2.0));
            var market = new PdeMarket(100.0, skew, new FlatRate(0.03), new FlatRate(0.01));
            var engine = new FdBlackScholesVanillaEngine(market, Fine);
            const double strike = 105.0;
            const double maturity = 1.25;
            var call = engine.European(OptionType.Call, strike, maturity);
            var put = engine.European(OptionType.Put, strike, maturity);
            Assert.True(double.IsFinite(call.Price) && double.IsFinite(put.Price));
            Assert.True(call.Price > 0.0 && put.Price > 0.0);
            Approx.Close(100.0 * Math.Exp(-0.01 * maturity) - strike * Math.Exp(-0.03 * maturity), call.Price - put.Price, 1e-3, "put-call parity");
            for (var i = 1; i < call.Values.Length; i++)
            {
                Assert.True(double.IsFinite(call.Values[i]));
                Assert.True(call.Values[i] >= call.Values[i - 1] - 1e-9, $"call value not increasing at node {i}");
                Assert.True(put.Values[i] <= put.Values[i - 1] + 1e-9, $"put value not decreasing at node {i}");
            }
            Assert.InRange(call.Delta, 0.0, 1.0);
            Assert.InRange(put.Delta, -1.0, 0.0);
            Assert.True(call.Gamma > 0.0 && put.Gamma > 0.0);
        }

        [Fact]
        public void LocalVolatilityThatIsConstantGivesBlackScholes()
        {
            // The delegate is called at every node and level; a lambda returning a constant must agree with the factory.
            LocalVolatility constant = (t, s) => 0.3;
            var a = new FdBlackScholesVanillaEngine(new PdeMarket(100.0, constant, new FlatRate(0.05), new FlatRate(0.0)), Fine);
            var b = new FdBlackScholesVanillaEngine(PdeMarket.BlackScholes(100.0, 0.05, 0.0, 0.3), Fine);
            Assert.Equal(b.European(OptionType.Call, 100.0, 1.0).Price, a.European(OptionType.Call, 100.0, 1.0).Price);
        }

        [Fact]
        public void ShortMaturityAndExtremeStrikesStayFinite()
        {
            var market = PdeMarket.BlackScholes(100.0, 0.05, 0.02, 0.2);
            var engine = new FdBlackScholesVanillaEngine(market);
            // one day
            var oneDay = engine.European(OptionType.Call, 100.0, 1.0 / 365.0);
            Approx.Close(BlackScholes.Price(OptionType.Call, 100.0, 100.0, 1.0 / 365.0, 0.05, 0.02, 0.2), oneDay.Price, 1e-3, "one day");
            // deep in and out of the money, beyond the default domain on one side
            foreach (var strike in new[] { 20.0, 400.0 })
                foreach (var type in new[] { OptionType.Call, OptionType.Put })
                {
                    var result = engine.European(type, strike, 1.0);
                    Assert.True(double.IsFinite(result.Price) && double.IsFinite(result.Delta) && double.IsFinite(result.Gamma) && double.IsFinite(result.Theta));
                    Approx.Close(BlackScholes.Price(type, 100.0, strike, 1.0, 0.05, 0.02, 0.2), result.Price, 2e-3, $"{type} K={strike}");
                }
        }

        [Fact]
        public void ArgumentsAreValidated()
        {
            var market = PdeMarket.BlackScholes(100.0, 0.05, 0.02, 0.2);
            var engine = new FdBlackScholesVanillaEngine(market);
            Assert.Throws<ArgumentOutOfRangeException>(() => engine.European(OptionType.Call, 0.0, 1.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => engine.European(OptionType.Call, -1.0, 1.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => engine.European(OptionType.Call, 100.0, 0.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => engine.European(OptionType.Call, 100.0, double.NaN));
            Assert.Throws<ArgumentOutOfRangeException>(() => engine.European((OptionType)7, 100.0, 1.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => PdeMarket.BlackScholes(0.0, 0.05, 0.0, 0.2));
            Assert.Throws<ArgumentOutOfRangeException>(() => LocalVolatilities.Constant(-0.1));
            Assert.Throws<ArgumentOutOfRangeException>(() => new FlatRate(double.NaN));
            Assert.Throws<ArgumentNullException>(() => new FdBlackScholesVanillaEngine(null!));
            Assert.Throws<ArgumentOutOfRangeException>(() => new FdBlackScholesVanillaEngine(market, new PdeOptions { TimeSteps = 0 }));
            Assert.Throws<ArgumentOutOfRangeException>(() => new FdBlackScholesVanillaEngine(market, new PdeOptions { SpaceNodes = 4 }));
            Assert.Throws<ArgumentOutOfRangeException>(() => new FdBlackScholesVanillaEngine(market, new PdeOptions { DampingSteps = -1 }));
            Assert.Throws<ArgumentOutOfRangeException>(() => new FdBlackScholesVanillaEngine(market, new PdeOptions { Density = 0.0 }));
            // a user domain that excludes the spot
            var narrow = new FdBlackScholesVanillaEngine(market, new PdeOptions { MinSpot = 120.0, MaxSpot = 200.0 });
            Assert.Throws<ArgumentException>(() => narrow.European(OptionType.Call, 150.0, 1.0));
            // a volatility function that returns NaN is reported, not silently priced
            var broken = new FdBlackScholesVanillaEngine(new PdeMarket(100.0, (t, s) => double.NaN, new FlatRate(0.0), new FlatRate(0.0)));
            Assert.Throws<InvalidOperationException>(() => broken.European(OptionType.Call, 100.0, 1.0));
        }

        [Fact]
        public void UserDomainBoundsAreHonoured()
        {
            var market = PdeMarket.BlackScholes(100.0, 0.05, 0.02, 0.2);
            var options = new PdeOptions { MinSpot = 40.0, MaxSpot = 250.0, TimeSteps = 200, SpaceNodes = 400 };
            var result = new FdBlackScholesVanillaEngine(market, options).European(OptionType.Call, 100.0, 1.0);
            Approx.Close(40.0, result.Spots[0], 1e-9, "lower bound");
            Approx.Close(250.0, result.Spots[result.Spots.Length - 1], 1e-9, "upper bound");
            Approx.Close(BlackScholes.Price(OptionType.Call, 100.0, 100.0, 1.0, 0.05, 0.02, 0.2), result.Price, 5e-4, "price on a wide user domain");
        }
    }
}
