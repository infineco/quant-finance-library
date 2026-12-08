using System;
using InFine.QuantFinance.ClosedForm;
using Xunit;

namespace InFine.QuantFinance.Pde.Tests
{
    /// <summary>
    /// Discrete dividends (the QuantLib 1.44 spot model: the quoted stock jumps down on the ex-date): European and American
    /// prices against QuantLib 1.44 <c>FdBlackScholesVanillaEngine</c> with a <c>DividendSchedule</c> of <c>FixedDividend</c>
    /// (its <c>.Spot</c> model), against a quadrature that shares nothing with the PDE, and against closed-form identities.
    /// </summary>
    public class DividendEngineTests
    {
        // QuantLib setup as in EarlyExerciseTests: valuation 2025-01-02, Actual/365 Fixed, flat curves, S = 100, T = 1
        // (365 days), engine FdBlackScholesVanillaEngine(process, dividends, tGrid, xGrid, dampingSteps = 2,
        // scheme = Douglas, localVol = false, illegalLocalVolOverwrite = -1, model = Spot), FixedDividend(amount, valuation + days).

        private static readonly (double Time, double Cash)[] ThreeDividends = { (91 / 365.0, 2.0), (182 / 365.0, 1.5), (273 / 365.0, 1.0) };

        private static PdeMarket Market(double rate, double yield, double vol, (double Time, double Cash)[] dividends)
        {
            var list = new Dividend[dividends.Length];
            for (var i = 0; i < list.Length; i++) list[i] = new Dividend(dividends[i].Time, dividends[i].Cash);
            return PdeMarket.BlackScholes(100.0, rate, yield, vol, list);
        }

        /// <summary>
        /// Quadrature reference for one cash dividend D at time td, European payoff at T: the stock at td is lognormal, the
        /// option is a Black-Scholes price (same rate, yield and volatility) of the ex-dividend stock. A 4001-point
        /// trapezoid rule on the standard normal over [-10, 10] is exact to far below 1e-9 for this smooth integrand.
        /// </summary>
        private static double OneDividendQuadrature(OptionType type, double strike, double maturity, double rate, double yield,
            double vol, double time, double cash)
        {
            var mean = Math.Log(100.0) + (rate - yield - 0.5 * vol * vol) * time;
            var sd = vol * Math.Sqrt(time);
            const int count = 4001;
            const double half = 10.0;
            var step = 2.0 * half / (count - 1);
            var sum = 0.0;
            for (var i = 0; i < count; i++)
            {
                var z = -half + i * step;
                var after = Math.Exp(mean + sd * z) - cash;
                var value = after > 0.0
                    ? BlackScholes.Price(type, after, strike, maturity - time, rate, yield, vol)
                    : (type == OptionType.Call ? 0.0 : strike * Math.Exp(-rate * (maturity - time)));
                var weight = i == 0 || i == count - 1 ? 0.5 : 1.0;
                sum += weight * Math.Exp(-0.5 * z * z) * value;
            }
            return Math.Exp(-rate * time) * sum * step / Math.Sqrt(2.0 * Math.PI);
        }

        [Theory]
        [InlineData(OptionType.Put, 100.0, 0.05, 0.02, 0.20, 8.42377364)]
        [InlineData(OptionType.Call, 90.0, 0.05, 0.02, 0.20, 12.01266469)]
        public void EuropeanWithThreeDividendsMatchesQuantLib(OptionType type, double strike, double rate, double yield, double vol, double quantLib)
        {
            // QuantLib at 3200 time steps x 1600 nodes. The engine on 400 x 800 is off by -1.0e-4 (put) and -1.1e-4 (call), the
            // second-order error of that grid (see the convergence test below), so the tolerance is 3e-4.
            var market = Market(rate, yield, vol, ThreeDividends);
            var result = new FdBlackScholesVanillaEngine(market, new PdeOptions { TimeSteps = 400, SpaceNodes = 800 }).European(type, strike, 1.0);
            Approx.Close(quantLib, result.Price, 3e-4, $"{type} K={strike}");
        }

        [Theory]
        [InlineData(OptionType.Put, 11.15262053)]
        [InlineData(OptionType.Call, 12.12819068)]
        public void EuropeanWithOneBigDividendMatchesQuantLibAndTheQuadrature(OptionType type, double quantLib)
        {
            // S = K = 100, r = 5%, q = 0, sigma = 30%, a dividend of 4 on day 182 (T = 1). Measured: QuantLib (3200 x 1600)
            // is within 2.3e-5 (put) and 4.3e-5 (call) of the quadrature (tolerance 1e-4), the engine on 400 x 800 within
            // 8.2e-5 / 8.0e-5 of it and 1.1e-4 / 1.2e-4 of QuantLib (tolerance 3e-4).
            const double time = 182 / 365.0;
            var market = Market(0.05, 0.0, 0.30, new[] { (time, 4.0) });
            var result = new FdBlackScholesVanillaEngine(market, new PdeOptions { TimeSteps = 400, SpaceNodes = 800 }).European(type, 100.0, 1.0);
            var quadrature = OneDividendQuadrature(type, 100.0, 1.0, 0.05, 0.0, 0.30, time, 4.0);
            Approx.Close(quantLib, quadrature, 1e-4, "QuantLib 1.44 against the quadrature");
            Approx.Close(quadrature, result.Price, 3e-4, "engine against the quadrature");
            Approx.Close(quantLib, result.Price, 3e-4, "engine against QuantLib");
        }

        [Fact]
        public void EuropeanWithOneDividendConvergesToTheQuadratureAtSecondOrder()
        {
            // Errors on (100, 200), (200, 400), (400, 800) steps x nodes: 1.11e-3, 2.76e-4, 6.88e-5, ratios 4.01 and 4.01.
            const double time = 0.4;
            var market = Market(0.03, 0.01, 0.25, new[] { (time, 3.0) });
            var reference = OneDividendQuadrature(OptionType.Put, 105.0, 1.0, 0.03, 0.01, 0.25, time, 3.0);
            double Error(int steps, int nodes) =>
                Math.Abs(new FdBlackScholesVanillaEngine(market, new PdeOptions { TimeSteps = steps, SpaceNodes = nodes })
                    .European(OptionType.Put, 105.0, 1.0).Price - reference);
            var coarse = Error(100, 200);
            var medium = Error(200, 400);
            var fine = Error(400, 800);
            Assert.True(fine < 1.5e-4, $"fine error {fine:E3}");
            Assert.InRange(coarse / medium, 3.5, 4.5);
            Assert.InRange(medium / fine, 3.5, 4.5);
        }

        [Theory]
        [InlineData(OptionType.Put, 100.0, 8.69954262, 8.69964249)]
        [InlineData(OptionType.Call, 90.0, 12.62683836, 12.62683869)]
        public void AmericanWithThreeDividendsMatchesQuantLibRichardsonLimit(OptionType type, double strike, double quantLib1600, double quantLib3200)
        {
            // r = 5%, q = 2%, sigma = 20%, dividends 2.0 / 1.5 / 1.0 on days 91 / 182 / 273. Same protocol as the American
            // comparison without dividends: Richardson limit 2 P(3200) - P(1600) at 1600 nodes for both engines. Measured
            // differences between the two limits: -2.4e-5 (put) and -1.8e-5 (call); the raw put prices at 1600 steps differ by
            // 5.1e-4 because the O(dt) constants of the two projections differ. Tolerance 5e-5.
            var market = Market(0.05, 0.02, 0.20, ThreeDividends);
            double At(int steps) => new FdBlackScholesVanillaEngine(market, new PdeOptions { TimeSteps = steps, SpaceNodes = 1600 })
                .American(type, strike, 1.0).Price;
            var ours = 2.0 * At(3200) - At(1600);
            var theirs = 2.0 * quantLib3200 - quantLib1600;
            Approx.Close(theirs, ours, 5e-5, $"American {type} K={strike} limit");
        }

        [Fact]
        public void AmericanPutWithOneBigDividendMatchesQuantLibRichardsonLimit()
        {
            // S = K = 100, r = 5%, q = 0, sigma = 30%, dividend 4 on day 182. Measured difference of the limits: -1.8e-5.
            var market = Market(0.05, 0.0, 0.30, new[] { (182 / 365.0, 4.0) });
            double At(int steps) => new FdBlackScholesVanillaEngine(market, new PdeOptions { TimeSteps = steps, SpaceNodes = 1600 })
                .American(OptionType.Put, 100.0, 1.0).Price;
            var ours = 2.0 * At(3200) - At(1600);
            var theirs = 2.0 * 11.73662906 - 11.73643324;
            Approx.Close(theirs, ours, 5e-5, "American put limit");
        }

        [Fact]
        public void ProportionalDividendIsASpotScalingOfTheBlackScholesPrice()
        {
            // A proportional dividend y at td multiplies the stock by (1 - y), so a European option on the stock with the
            // dividend is the Black-Scholes option on spot S (1 - y): the identity holds for the price and the delta.
            // Measured differences on 400 x 800: -6.8e-5 (price, tolerance 2e-4) and 2.8e-7 (delta, tolerance 1e-5).
            const double y = 0.04;
            var market = PdeMarket.BlackScholes(100.0, 0.04, 0.01, 0.25, new[] { new Dividend(0.5, 0.0, y) });
            var options = new PdeOptions { TimeSteps = 400, SpaceNodes = 800 };
            var result = new FdBlackScholesVanillaEngine(market, options).European(OptionType.Call, 95.0, 1.0);
            Approx.Close(BlackScholes.Price(OptionType.Call, 100.0 * (1.0 - y), 95.0, 1.0, 0.04, 0.01, 0.25), result.Price, 2e-4, "price");
            Approx.Close((1.0 - y) * BlackScholes.Greeks(OptionType.Call, 100.0 * (1.0 - y), 95.0, 1.0, 0.04, 0.01, 0.25).Delta, result.Delta, 1e-5, "delta");
        }

        [Fact]
        public void DividendsAtOrBeforeTodayAndAtOrAfterMaturityAreIgnored()
        {
            var options = new PdeOptions { TimeSteps = 200, SpaceNodes = 400 };
            var plain = new FdBlackScholesVanillaEngine(PdeMarket.BlackScholes(100.0, 0.04, 0.01, 0.25), options).European(OptionType.Put, 100.0, 1.0).Price;
            var ignored = new FdBlackScholesVanillaEngine(
                PdeMarket.BlackScholes(100.0, 0.04, 0.01, 0.25, new[] { new Dividend(0.0, 3.0), new Dividend(-1.0, 3.0), new Dividend(1.0, 3.0), new Dividend(2.0, 3.0) }),
                options).European(OptionType.Put, 100.0, 1.0).Price;
            Assert.Equal(plain, ignored);
        }

        [Fact]
        public void DividendOrderDoesNotMatter()
        {
            var options = new PdeOptions { TimeSteps = 200, SpaceNodes = 400 };
            var sorted = Market(0.05, 0.02, 0.2, ThreeDividends);
            var shuffled = Market(0.05, 0.02, 0.2, new[] { ThreeDividends[2], ThreeDividends[0], ThreeDividends[1] });
            var a = new FdBlackScholesVanillaEngine(sorted, options).American(OptionType.Put, 100.0, 1.0).Price;
            var b = new FdBlackScholesVanillaEngine(shuffled, options).American(OptionType.Put, 100.0, 1.0).Price;
            Assert.Equal(a, b);
        }

        [Fact]
        public void DividendsRaisePutsAndLowerCallsAndEarlyExerciseOfCallsBecomesValuable()
        {
            var options = new PdeOptions { TimeSteps = 400, SpaceNodes = 800 };
            var plain = PdeMarket.BlackScholes(100.0, 0.05, 0.0, 0.25);
            var withDividend = Market(0.05, 0.0, 0.25, new[] { (0.5, 6.0) });
            var europeanPut = new FdBlackScholesVanillaEngine(plain, options).European(OptionType.Put, 100.0, 1.0).Price;
            var europeanPutDividend = new FdBlackScholesVanillaEngine(withDividend, options).European(OptionType.Put, 100.0, 1.0).Price;
            var europeanCall = new FdBlackScholesVanillaEngine(plain, options).European(OptionType.Call, 100.0, 1.0).Price;
            var engine = new FdBlackScholesVanillaEngine(withDividend, options);
            var europeanCallDividend = engine.European(OptionType.Call, 100.0, 1.0).Price;
            Assert.True(europeanPutDividend > europeanPut);
            Assert.True(europeanCallDividend < europeanCall);
            // a big dividend makes it worth exercising the call just before the ex-date: the American call is strictly above
            // the European one (no dividend: equal, see EarlyExerciseTests)
            Assert.True(engine.American(OptionType.Call, 100.0, 1.0).Price > europeanCallDividend + 0.05);
        }

        [Fact]
        public void GreeksWithADividendAreConsistentWithBumpedPrices()
        {
            // Delta and gamma at t = 0 come from the interpolated solution; bumping the spot of the same engine must agree to
            // the interpolation error. Measured differences: delta 1.0e-5 (tolerance 5e-5), gamma 7e-8 (tolerance 1e-6).
            const double h = 0.5;
            var options = new PdeOptions { TimeSteps = 400, SpaceNodes = 800 };
            double Price(double spot) => new FdBlackScholesVanillaEngine(
                PdeMarket.BlackScholes(spot, 0.04, 0.01, 0.25, new[] { new Dividend(0.5, 3.0) }), options).European(OptionType.Put, 100.0, 1.0).Price;
            var result = new FdBlackScholesVanillaEngine(
                PdeMarket.BlackScholes(100.0, 0.04, 0.01, 0.25, new[] { new Dividend(0.5, 3.0) }), options).European(OptionType.Put, 100.0, 1.0);
            Approx.Close((Price(100.0 + h) - Price(100.0 - h)) / (2.0 * h), result.Delta, 5e-5, "delta");
            Approx.Close((Price(100.0 + h) - 2.0 * Price(100.0) + Price(100.0 - h)) / (h * h), result.Gamma, 1e-6, "gamma");
        }

        [Fact]
        public void ADividendOfSixtyPercentOfTheSpotStillPricesCorrectly()
        {
            // The stock after a 60 dividend on a spot of 100 is mostly in the lower tail of the grid, and for S below 60 the
            // ex-dividend stock is not positive: the value there is that of a worthless stock (the put pays the strike).
            // Against the quadrature (which treats that case the same way): measured difference 9e-5 on 200 x 400 (tolerance 5e-4).
            var market = Market(0.03, 0.0, 0.4, new[] { (0.25, 60.0) });
            var put = new FdBlackScholesVanillaEngine(market, new PdeOptions { TimeSteps = 200, SpaceNodes = 400 }).European(OptionType.Put, 100.0, 1.0);
            Approx.Close(OneDividendQuadrature(OptionType.Put, 100.0, 1.0, 0.03, 0.0, 0.4, 0.25, 60.0), put.Price, 5e-4, "put");
        }
    }
}
