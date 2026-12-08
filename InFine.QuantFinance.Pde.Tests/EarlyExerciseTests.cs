using System;
using InFine.QuantFinance.ClosedForm;
using Xunit;

namespace InFine.QuantFinance.Pde.Tests
{
    /// <summary>
    /// American and Bermudan options: against QuantLib 1.44 <c>FdBlackScholesVanillaEngine</c>, against an extrapolation of the
    /// engine's own very fine runs, against the European closed form where exercise is never optimal, and structural
    /// inequalities (European &lt;= Bermudan &lt;= American, convergence of Bermudan to American).
    /// </summary>
    public class EarlyExerciseTests
    {
        // All QuantLib values: Python QuantLib 1.44, valuation date 2025-01-02, Actual/365 Fixed, flat curves,
        // BlackScholesMertonProcess with BlackConstantVol, ql.FdBlackScholesVanillaEngine(process, tGrid, xGrid,
        // dampingSteps = 2) (Douglas scheme = Crank-Nicolson, default FdmBlackScholesMesher), ql.AmericanExercise(valuation,
        // expiry) with expiry = valuation + days, so T = days / 365 exactly. S = 100 throughout.

        /// <summary>
        /// American option against QuantLib. The American price converges only as O(dt) (projection after each step) and the
        /// constant differs between implementations, so raw prices at the same grid differ by up to 3e-4 on this set. The
        /// comparison is on the Richardson limit of each: 2 P(3200 steps) - P(1600 steps) on 1600 nodes, which removes the
        /// first-order term; the two limits agree to 3e-5 or better on these cases and the tolerance is 1e-4, which is the
        /// level of the remaining space and second-order time errors of either engine at 1600 nodes (QuantLib's own European
        /// error at the same grid is 2e-5 on the call).
        /// </summary>
        [Theory]
        [InlineData(OptionType.Put, 100.0, 365, 0.05, 0.02, 0.20, 6.66039637, 6.66053961)]
        [InlineData(OptionType.Put, 110.0, 182, 0.08, 0.00, 0.30, 12.74887363, 12.74912471)]
        [InlineData(OptionType.Put, 90.0, 730, 0.03, 0.06, 0.25, 10.30398708, 10.30398913)]
        [InlineData(OptionType.Call, 90.0, 730, 0.03, 0.06, 0.25, 15.71105847, 15.71145154)]
        public void AmericanMatchesQuantLibRichardsonLimit(OptionType type, double strike, int days, double rate, double yield,
            double vol, double quantLib1600, double quantLib3200)
        {
            var maturity = days / 365.0;
            var market = PdeMarket.BlackScholes(100.0, rate, yield, vol);
            double At(int steps) => new FdBlackScholesVanillaEngine(market, new PdeOptions { TimeSteps = steps, SpaceNodes = 1600 })
                .American(type, strike, maturity).Price;
            var ours = 2.0 * At(3200) - At(1600);
            var theirs = 2.0 * quantLib3200 - quantLib1600;
            Approx.Close(theirs, ours, 1e-4, $"American {type} K={strike} T={days}d limit");
        }

        [Fact]
        public void AmericanPutErrorIsFirstOrderInTime()
        {
            // The documented caveat: projection after each step makes the American price converge as O(dt). Halving dt must
            // roughly halve the error against the limit. Measured ratio between consecutive refinements: 1.8 to 2.1.
            var market = PdeMarket.BlackScholes(100.0, 0.05, 0.02, 0.2);
            double At(int steps) => new FdBlackScholesVanillaEngine(market, new PdeOptions { TimeSteps = steps, SpaceNodes = 800 })
                .American(OptionType.Put, 100.0, 1.0).Price;
            var limit = 2.0 * At(6400) - At(3200);
            var e400 = Math.Abs(At(400) - limit);
            var e800 = Math.Abs(At(800) - limit);
            var e1600 = Math.Abs(At(1600) - limit);
            Assert.InRange(e400 / e800, 1.5, 2.6);
            Assert.InRange(e800 / e1600, 1.5, 2.6);
        }

        [Theory]
        [InlineData(100.0, 110.0, 182, 0.08, 0.30)]
        [InlineData(100.0, 100.0, 365, 0.05, 0.20)]
        [InlineData(100.0, 80.0, 730, 0.03, 0.40)]
        public void AmericanCallWithoutDividendsEqualsTheEuropeanCall(double spot, double strike, int days, double rate, double vol)
        {
            // Early exercise of a call on a non-dividend stock is never optimal (r >= 0): the continuation value stays above
            // the intrinsic value, the projection never binds and the two prices are identical to rounding.
            var maturity = days / 365.0;
            var engine = new FdBlackScholesVanillaEngine(PdeMarket.BlackScholes(spot, rate, 0.0, vol));
            var american = engine.American(OptionType.Call, strike, maturity);
            var european = engine.European(OptionType.Call, strike, maturity);
            Approx.Close(european.Price, american.Price, 1e-10, "price");
            Approx.Close(european.Delta, american.Delta, 1e-10, "delta");
            Approx.Close(BlackScholes.Price(OptionType.Call, spot, strike, maturity, rate, 0.0, vol), american.Price, 2e-3, "closed form");
        }

        [Fact]
        public void AmericanPutDominatesEuropeanPutAndIntrinsicValue()
        {
            var market = PdeMarket.BlackScholes(100.0, 0.05, 0.0, 0.25);
            var engine = new FdBlackScholesVanillaEngine(market);
            var american = engine.American(OptionType.Put, 105.0, 1.0);
            var european = engine.European(OptionType.Put, 105.0, 1.0);
            Assert.True(american.Price > european.Price + 0.05, $"early exercise premium {american.Price - european.Price}");
            Assert.True(american.Price >= 5.0, "at least the intrinsic value");
            for (var i = 0; i < american.Values.Length; i++)
            {
                Assert.True(american.Values[i] >= Math.Max(105.0 - american.Spots[i], 0.0) - 1e-12, $"node {i} below intrinsic value");
                Assert.True(american.Values[i] >= european.Values[i] - 1e-9, $"node {i} below the European value");
            }
        }

        [Fact]
        public void DeepInTheMoneyAmericanPutIsExercisedAndHasNoThetaOrGamma()
        {
            // Spot 40 for a strike of 100 (r = 5%): optimal to exercise now. Value = K - S, delta = -1, gamma = 0, theta = 0.
            // The nodal values are exactly K - S_i; the cubic through them in ln S reproduces a line in S to O(h^4) (1.7e-9
            // here), and its derivatives to O(h^3) and O(h^2), hence the tolerances.
            var market = PdeMarket.BlackScholes(40.0, 0.05, 0.0, 0.2);
            var result = new FdBlackScholesVanillaEngine(market).American(OptionType.Put, 100.0, 1.0);
            Approx.Close(60.0, result.Price, 1e-7, "price");
            Approx.Close(-1.0, result.Delta, 1e-6, "delta");
            Approx.Close(0.0, result.Gamma, 1e-5, "gamma");
            Assert.Equal(0.0, result.Theta);
        }

        [Fact]
        public void AmericanPutGreeksAreConsistentWithBumpedPrices()
        {
            // Delta and gamma at the spot against central differences of the engine's own prices at neighbouring spots (read
            // from the same solution with ValueAt): the cubic derivative against a 3-point difference of values at +-1% (an
            // independent route to the same function), tolerance 5e-4 on delta and 5e-5 on gamma.
            var market = PdeMarket.BlackScholes(100.0, 0.05, 0.02, 0.2);
            var result = new FdBlackScholesVanillaEngine(market, new PdeOptions { TimeSteps = 400, SpaceNodes = 800 })
                .American(OptionType.Put, 100.0, 1.0);
            const double h = 1.0;
            var up = result.ValueAt(100.0 + h);
            var down = result.ValueAt(100.0 - h);
            Approx.Close((up - down) / (2.0 * h), result.Delta, 5e-4, "delta");
            Approx.Close((up - 2.0 * result.Price + down) / (h * h), result.Gamma, 5e-5, "gamma");
        }

        // QuantLib: ql.BermudanExercise([valuation + d for d in dates]), same engine as above at (3200, 1600). A Bermudan
        // has kinks at the exercise dates, which the time grid hits and the Rannacher start smooths, so unlike the
        // American it converges at second order and raw prices at the same grid compare: they differ by 1.2e-5 at most on
        // these cases; tolerance 1e-4.
        [Theory]
        [InlineData(OptionType.Put, 100.0, 0.05, 0.02, 0.20, new[] { 91, 182, 273, 365 }, 6.56712249)]
        [InlineData(OptionType.Put, 100.0, 0.05, 0.02, 0.20, new[] { 30, 60, 90, 120, 150, 180, 210, 240, 270, 300, 330, 360, 365 }, 6.62983892)]
        [InlineData(OptionType.Put, 110.0, 0.08, 0.00, 0.30, new[] { 91, 182, 273, 365 }, 14.15650238)]
        [InlineData(OptionType.Call, 90.0, 0.03, 0.06, 0.25, new[] { 182, 365, 547, 730 }, 15.41749426)]
        public void BermudanMatchesQuantLib(OptionType type, double strike, double rate, double yield, double vol, int[] days, double quantLib)
        {
            var times = Array.ConvertAll(days, d => d / 365.0);
            var market = PdeMarket.BlackScholes(100.0, rate, yield, vol);
            var engine = new FdBlackScholesVanillaEngine(market, new PdeOptions { TimeSteps = 3200, SpaceNodes = 1600 });
            Approx.Close(quantLib, engine.Bermudan(type, strike, times[times.Length - 1], times).Price, 1e-4, $"Bermudan {type} K={strike}");
        }

        [Fact]
        public void BermudanLiesBetweenEuropeanAndAmericanAndGrowsWithTheDates()
        {
            var market = PdeMarket.BlackScholes(100.0, 0.05, 0.02, 0.2);
            var options = new PdeOptions { TimeSteps = 1024, SpaceNodes = 800 };
            var engine = new FdBlackScholesVanillaEngine(market, options);
            var european = engine.European(OptionType.Put, 100.0, 1.0).Price;
            var american = engine.American(OptionType.Put, 100.0, 1.0).Price;
            var previous = european;
            var previousGap = double.PositiveInfinity;
            foreach (var count in new[] { 1, 2, 4, 8, 16, 32, 64 })
            {
                var dates = new double[count];
                for (var i = 0; i < count; i++) dates[i] = (i + 1.0) / count;
                var price = engine.Bermudan(OptionType.Put, 100.0, 1.0, dates).Price;
                // The dates of one set are a subset of those of the next (they are nested), so the price cannot decrease.
                Assert.True(price >= previous - 1e-9, $"{count} dates: {price} below {previous}");
                Assert.True(price <= american + 1e-9, $"{count} dates: {price} above the American {american}");
                var gap = american - price;
                Assert.True(gap < previousGap + 1e-9, $"{count} dates: gap to the American {gap} did not shrink from {previousGap}");
                previous = price;
                previousGap = gap;
            }
            // 64 exercise dates for a one-year put: the early-exercise premium is recovered to within about 2% of itself
            // (measured 1.3%; the discrete exercise misses a premium proportional to the interval, 1/64 of a year)
            Assert.True(american - european > 0.1);
            Assert.True(previousGap < 0.02 * (american - european), $"gap {previousGap} against premium {american - european}");
        }

        [Fact]
        public void BermudanWithADateNowIsAtLeastIntrinsic()
        {
            var market = PdeMarket.BlackScholes(60.0, 0.05, 0.0, 0.2);
            var result = new FdBlackScholesVanillaEngine(market).Bermudan(OptionType.Put, 100.0, 1.0, new[] { 0.0, 0.5, 1.0 });
            Approx.Close(40.0, result.Price, 1e-7, "exercise now (cubic interpolation of the intrinsic value)");
            Assert.Equal(0.0, result.Theta);
        }

        [Fact]
        public void BermudanArgumentsAreValidated()
        {
            var engine = new FdBlackScholesVanillaEngine(PdeMarket.BlackScholes(100.0, 0.05, 0.0, 0.2));
            Assert.Throws<ArgumentOutOfRangeException>(() => engine.Bermudan(OptionType.Put, 100.0, 1.0, new[] { -0.1 }));
            Assert.Throws<ArgumentOutOfRangeException>(() => engine.Bermudan(OptionType.Put, 100.0, 1.0, new[] { 1.5 }));
            Assert.Throws<ArgumentNullException>(() => engine.Bermudan(OptionType.Put, 100.0, 1.0, null!));
        }
    }
}
