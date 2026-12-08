using System;
using InFine.QuantFinance.ClosedForm;
using Xunit;

namespace InFine.QuantFinance.Pde.Tests
{
    /// <summary>
    /// Single-barrier options: continuous monitoring against the Reiner-Rubinstein closed forms of
    /// <see cref="BarrierKernels"/> (all eight types, with and without rebate), discrete monitoring against an exact
    /// lognormal-transition reference (<see cref="DiscreteBarrierReference"/>) and the Broadie-Glasserman-Kou shift, and
    /// self-consistency (in + out = vanilla, with dividends and local volatility).
    /// </summary>
    public class BarrierEngineTests
    {
        private const double Spot = 100.0;
        private const double Rate = 0.05;
        private const double Yield = 0.02;
        private const double Vol = 0.25;
        private const double Maturity = 1.0;

        private static bool IsUp(BarrierType type) => type == BarrierType.UpIn || type == BarrierType.UpOut;

        private static bool IsIn(BarrierType type) => type == BarrierType.DownIn || type == BarrierType.UpIn;

        // 200 steps x 400 nodes: measured error on this set at most 3e-4 (defaults: 8e-4).
        private static PdeOptions Standard => new PdeOptions { TimeSteps = 200, SpaceNodes = 400 };

        public static TheoryData<OptionType, BarrierType, double, double, double> ContinuousCases()
        {
            var data = new TheoryData<OptionType, BarrierType, double, double, double>();
            foreach (var type in new[] { OptionType.Call, OptionType.Put })
            {
                foreach (var barrier in new[] { BarrierType.DownIn, BarrierType.DownOut, BarrierType.UpIn, BarrierType.UpOut })
                {
                    var level = IsUp(barrier) ? 115.0 : 90.0;
                    foreach (var strike in new[] { 95.0, 105.0 })
                        foreach (var rebate in new[] { 0.0, 3.0 })
                            data.Add(type, barrier, level, strike, rebate);
                }
            }
            // strike on the knock-out side of the barrier: the barrier then cuts the payoff (a jump at the boundary at maturity)
            data.Add(OptionType.Call, BarrierType.DownOut, 90.0, 85.0, 0.0);
            data.Add(OptionType.Call, BarrierType.DownIn, 90.0, 85.0, 0.0);
            data.Add(OptionType.Put, BarrierType.UpOut, 115.0, 120.0, 0.0);
            data.Add(OptionType.Put, BarrierType.UpIn, 115.0, 120.0, 2.0);
            return data;
        }

        [Theory]
        [MemberData(nameof(ContinuousCases))]
        public void ContinuousBarrierMatchesTheClosedForm(OptionType type, BarrierType barrierType, double barrier, double strike, double rebate)
        {
            var market = PdeMarket.BlackScholes(Spot, Rate, Yield, Vol);
            var result = new FdBlackScholesBarrierEngine(market, Standard).Price(type, strike, barrierType, barrier, rebate, Maturity);
            var expected = BarrierKernels.Price((int)type, IsUp(barrierType), IsIn(barrierType), Spot, strike, barrier, rebate, Maturity, Rate, Yield, Vol);
            // 5e-4 on prices of 0.01 to 15 with a notional of 100: the measured error of the scheme is below 3e-4.
            Approx.Close(expected, result.Price, 5e-4, $"{type} {barrierType} H={barrier} K={strike} rebate={rebate}");
        }

        [Theory]
        [InlineData(OptionType.Call, BarrierType.DownOut, 90.0, 100.0)]
        [InlineData(OptionType.Put, BarrierType.UpOut, 115.0, 100.0)]
        [InlineData(OptionType.Call, BarrierType.UpIn, 115.0, 100.0)]
        [InlineData(OptionType.Put, BarrierType.DownIn, 90.0, 105.0)]
        public void ContinuousBarrierGreeksMatchDifferencesOfTheClosedForm(OptionType type, BarrierType barrierType, double barrier, double strike)
        {
            // Delta and gamma against central differences of the closed-form price in the spot (step 0.05, error O(0.05^2)
            // times the fourth derivative, below 1e-6). Scheme error on delta and gamma measured at 2e-5 and 1e-5; tolerances
            // 2e-4 and 1e-4. Theta against minus the derivative of the closed form in maturity, tolerance 3e-3 (per year).
            var market = PdeMarket.BlackScholes(Spot, Rate, Yield, Vol);
            var result = new FdBlackScholesBarrierEngine(market, Standard).Price(type, strike, barrierType, barrier, 0.0, Maturity);
            double Closed(double s, double t) =>
                BarrierKernels.Price((int)type, IsUp(barrierType), IsIn(barrierType), s, strike, barrier, 0.0, t, Rate, Yield, Vol);
            const double h = 0.05;
            const double dt = 1e-4;
            var delta = (Closed(Spot + h, Maturity) - Closed(Spot - h, Maturity)) / (2.0 * h);
            var gamma = (Closed(Spot + h, Maturity) - 2.0 * Closed(Spot, Maturity) + Closed(Spot - h, Maturity)) / (h * h);
            var theta = (Closed(Spot, Maturity - dt) - Closed(Spot, Maturity + dt)) / (2.0 * dt);
            Approx.Close(delta, result.Delta, 2e-4, "delta");
            Approx.Close(gamma, result.Gamma, 1e-4, "gamma");
            Approx.Close(theta, result.Theta, 3e-3, "theta");
        }

        [Fact]
        public void InPlusOutEqualsTheVanillaWithDividendsAndLocalVolatility()
        {
            // With no rebate, knock-in + knock-out = vanilla in any model. Here a local volatility with a skew and two cash
            // dividends, which can carry the stock through the barrier: the engine's knock-in (a Dirichlet boundary recorded
            // from a vanilla roll on another grid, plus the vanilla value at the stock after a dividend that crosses the
            // barrier) and knock-out (a plain Dirichlet boundary) must add up to its vanilla. The difference is the scheme
            // error and converges at second order: measured 1.07e-4, 2.7e-5 and 6.7e-6 on 300x400, 600x800 and 1200x1600
            // for all three cases below, so 3e-4 on the 300x400 grid used here (before the vanilla-at-crossing rule it
            // stalled at 3.5e-3 whatever the grid).
            LocalVolatility vol = (t, s) => 0.18 + 0.12 / (1.0 + Math.Pow(s / 90.0, 3.0)) * Math.Exp(-0.5 * t);
            var dividends = new[] { new Dividend(0.3, 1.5), new Dividend(0.8, 2.0) };
            var market = new PdeMarket(100.0, vol, new FlatRate(0.03), new FlatRate(0.01), dividends);
            var options = new PdeOptions { TimeSteps = 300, SpaceNodes = 400 };
            var barriers = new FdBlackScholesBarrierEngine(market, options);
            var vanillas = new FdBlackScholesVanillaEngine(market, options);
            foreach (var (type, strike, barrier, up) in new[] { (OptionType.Call, 100.0, 85.0, false), (OptionType.Put, 95.0, 120.0, true), (OptionType.Put, 105.0, 80.0, false) })
            {
                var vanilla = vanillas.European(type, strike, 1.0).Price;
                var knockIn = barriers.Price(type, strike, up ? BarrierType.UpIn : BarrierType.DownIn, barrier, 0.0, 1.0).Price;
                var knockOut = barriers.Price(type, strike, up ? BarrierType.UpOut : BarrierType.DownOut, barrier, 0.0, 1.0).Price;
                Assert.True(knockIn > 0.0 && knockOut > 0.0);
                Approx.Close(vanilla, knockIn + knockOut, 3e-4, $"{type} K={strike} H={barrier}");
            }
        }

        [Fact]
        public void BreachedBarrierGivesVanillaForKnockInAndRebateForKnockOut()
        {
            var market = PdeMarket.BlackScholes(Spot, Rate, Yield, Vol);
            var engine = new FdBlackScholesBarrierEngine(market, Standard);
            var vanilla = new FdBlackScholesVanillaEngine(market, Standard).European(OptionType.Call, 100.0, 1.0);
            var knockedIn = engine.Price(OptionType.Call, 100.0, BarrierType.DownIn, 100.0, 5.0, 1.0);
            Assert.Equal(vanilla.Price, knockedIn.Price);
            var knockedOut = engine.Price(OptionType.Call, 100.0, BarrierType.UpOut, 99.0, 5.0, 1.0);
            Assert.Equal(5.0, knockedOut.Price);
            Assert.Equal(0.0, knockedOut.Delta);
            Assert.Equal(0.0, knockedOut.Gamma);
            Assert.Equal(0.0, knockedOut.Theta);
            Assert.Equal(5.0, knockedOut.ValueAt(123.0));
        }

        // ---- discrete monitoring ----

        public static TheoryData<int, OptionType, BarrierType, double, double> DiscreteCases()
        {
            var data = new TheoryData<int, OptionType, BarrierType, double, double>();
            foreach (var count in new[] { 4, 12 })
                foreach (var type in new[] { OptionType.Call, OptionType.Put })
                    foreach (var barrier in new[] { BarrierType.DownOut, BarrierType.UpOut, BarrierType.DownIn, BarrierType.UpIn })
                        foreach (var rebate in new[] { 0.0, 2.0 })
                            data.Add(count, type, barrier, IsUp(barrier) ? 112.0 : 92.0, rebate);
            return data;
        }

        [Theory]
        [MemberData(nameof(DiscreteCases))]
        public void DiscreteBarrierMatchesTheExactTransitionReference(int count, OptionType type, BarrierType barrierType, double barrier, double rebate)
        {
            // Reference: backward induction with the exact lognormal density on a grid of step 0.001 (no time error, see
            // DiscreteBarrierReference); knock-in as vanilla (closed form) - knock-out + rebate x survival. The engine runs
            // 400 steps x 600 nodes: the measured error is at most 3.2e-4 (4 dates) and 3.1e-4 (12 dates) on prices
            // between 0.1 and 12; tolerance 6e-4 (a factor of 1.9).
            const double strike = 100.0;
            var times = new double[count];
            for (var i = 0; i < count; i++) times[i] = Maturity * (i + 1) / count;
            var isUp = IsUp(barrierType);
            var sign = (int)type;
            Func<double, double> payoff = s => Math.Max(sign * (s - strike), 0.0);
            double expected;
            if (!IsIn(barrierType))
            {
                expected = DiscreteBarrierReference.KnockOut(payoff, isUp, Spot, barrier, rebate, times, Rate, Yield, Vol);
            }
            else
            {
                var vanilla = BlackScholes.Price(type, Spot, strike, Maturity, Rate, Yield, Vol);
                var knockOut = DiscreteBarrierReference.KnockOut(payoff, isUp, Spot, barrier, 0.0, times, Rate, Yield, Vol);
                var survival = rebate == 0.0 ? 0.0 : DiscreteBarrierReference.KnockOut(s => rebate, isUp, Spot, barrier, 0.0, times, Rate, Yield, Vol);
                expected = vanilla - knockOut + survival;
            }
            var market = PdeMarket.BlackScholes(Spot, Rate, Yield, Vol);
            var options = new PdeOptions { TimeSteps = 400, SpaceNodes = 600 };
            var result = new FdBlackScholesBarrierEngine(market, options).Price(type, strike, barrierType, barrier, rebate, Maturity, times);
            Approx.Close(expected, result.Price, 6e-4, $"{type} {barrierType} H={barrier} rebate={rebate} dates={count}");
        }

        [Fact]
        public void WeeklyMonitoringMatchesTheReferenceAndTheBroadieGlassermanKouShiftLoosely()
        {
            // Weekly monitoring (52 dates, 8 time steps per interval) of an up-and-out call: the discrete price lies between
            // the continuous knock-out (below) and the vanilla (above). Against the exact-transition reference the engine
            // is off by 3.9e-4 (tolerance 1e-3). The Broadie-Glasserman-Kou continuity correction (closed form with the
            // barrier moved by exp(0.5826 sigma sqrt(dt))) is only a first-order approximation: it is off by 1.5e-2 on this
            // price of 0.41, so it is checked at 2.5e-2, as a sanity bound and not as a reference.
            const int count = 52;
            const double strike = 100.0;
            const double barrier = 115.0;
            var times = new double[count];
            for (var i = 0; i < count; i++) times[i] = Maturity * (i + 1) / count;
            var market = PdeMarket.BlackScholes(Spot, Rate, Yield, Vol);
            var options = new PdeOptions { TimeSteps = count * 8, SpaceNodes = 800 };
            var discrete = new FdBlackScholesBarrierEngine(market, options)
                .Price(OptionType.Call, strike, BarrierType.UpOut, barrier, 0.0, Maturity, times).Price;
            var exact = DiscreteBarrierReference.KnockOut(s => Math.Max(s - strike, 0.0), true, Spot, barrier, 0.0, times, Rate, Yield, Vol);
            var continuous = BarrierKernels.Price(1, true, false, Spot, strike, barrier, 0.0, Maturity, Rate, Yield, Vol);
            var vanilla = BlackScholes.Price(OptionType.Call, Spot, strike, Maturity, Rate, Yield, Vol);
            Assert.True(continuous < discrete && discrete < vanilla, $"{continuous} < {discrete} < {vanilla}");
            Approx.Close(exact, discrete, 1e-3, "exact reference");
            var shifted = barrier * Math.Exp(0.5826 * Vol * Math.Sqrt(Maturity / count));
            var bgk = BarrierKernels.Price(1, true, false, Spot, strike, shifted, 0.0, Maturity, Rate, Yield, Vol);
            Approx.Close(exact, bgk, 2.5e-2, "BGK against the exact reference");
        }

        [Fact]
        public void DiscreteMonitoringTendsToContinuousWhenTheDatesDensify()
        {
            // Down-and-out put with 16, 64 and 256 monitoring dates (8 steps per interval). Discrete monitoring misses the
            // excursions between dates, so the price is above the continuous closed form and the gap shrinks like sqrt(dt)
            // (BGK): measured gaps 0.138, 0.063, 0.030, ratios 0.46 and 0.47 against the 0.5 of sqrt(dt); the BGK-predicted
            // gaps are 0.171, 0.070, 0.031, so the measured one is 0.8, 0.9 and 0.95 of it. Each price also matches the exact
            // reference: measured errors 4.7e-4, 1.5e-4 and 3e-6 (tolerance 1e-3).
            const double strike = 100.0;
            const double barrier = 90.0;
            var market = PdeMarket.BlackScholes(Spot, Rate, Yield, Vol);
            var continuous = BarrierKernels.Price(-1, false, false, Spot, strike, barrier, 0.0, Maturity, Rate, Yield, Vol);
            var gaps = new double[3];
            var counts = new[] { 16, 64, 256 };
            for (var k = 0; k < counts.Length; k++)
            {
                var times = new double[counts[k]];
                for (var i = 0; i < counts[k]; i++) times[i] = Maturity * (i + 1) / counts[k];
                var options = new PdeOptions { TimeSteps = counts[k] * 8, SpaceNodes = 800 };
                var price = new FdBlackScholesBarrierEngine(market, options)
                    .Price(OptionType.Put, strike, BarrierType.DownOut, barrier, 0.0, Maturity, times).Price;
                gaps[k] = price - continuous;
                var exact = DiscreteBarrierReference.KnockOut(s => Math.Max(strike - s, 0.0), false, Spot, barrier, 0.0, times, Rate, Yield, Vol);
                Approx.Close(exact, price, 1e-3, $"{counts[k]} dates against the exact reference");
                var shifted = barrier * Math.Exp(-0.5826 * Vol * Math.Sqrt(Maturity / counts[k]));
                var bgkGap = BarrierKernels.Price(-1, false, false, Spot, strike, shifted, 0.0, Maturity, Rate, Yield, Vol) - continuous;
                Assert.InRange(gaps[k] / bgkGap, 0.7, 1.05);
            }
            Assert.True(gaps[0] > 0.0 && gaps[1] < 0.55 * gaps[0] && gaps[2] < 0.55 * gaps[1], $"gaps {gaps[0]:E3}, {gaps[1]:E3}, {gaps[2]:E3}");
        }

        [Fact]
        public void MaturityMayBeAMonitoringDateAndDatesAreValidated()
        {
            var market = PdeMarket.BlackScholes(Spot, Rate, Yield, Vol);
            var engine = new FdBlackScholesBarrierEngine(market, Standard);
            // a single monitoring date at maturity: knock-out iff S_T beyond the barrier; between the vanilla and zero
            var onlyAtMaturity = engine.Price(OptionType.Call, 100.0, BarrierType.UpOut, 115.0, 0.0, 1.0, new[] { 1.0 }).Price;
            var vanilla = BlackScholes.Price(OptionType.Call, Spot, 100.0, 1.0, Rate, Yield, Vol);
            Assert.True(onlyAtMaturity > 0.0 && onlyAtMaturity < vanilla);
            Assert.Throws<ArgumentOutOfRangeException>(() => engine.Price(OptionType.Call, 100.0, BarrierType.UpOut, 115.0, 0.0, 1.0, new[] { 0.0 }));
            Assert.Throws<ArgumentOutOfRangeException>(() => engine.Price(OptionType.Call, 100.0, BarrierType.UpOut, 115.0, 0.0, 1.0, new[] { 1.5 }));
        }

        [Fact]
        public void DiscreteMonitoringWithDividendsBetweenDatesMatchesTheReference()
        {
            // Three cash dividends strictly between the quarterly monitoring dates, a rebate of 1, against the exact-transition
            // reference extended with dividends (DiscreteBarrierReference). The reference is converged in its own step to 1e-5
            // here; the engine's errors on 400x600 are expected below 2e-4, so the tolerance is 5e-4.
            var dividends = new[] { new Dividend(0.4, 1.0), new Dividend(0.6, 2.0), new Dividend(0.9, 2.0) };
            var cash = new[] { (0.4, 1.0), (0.6, 2.0), (0.9, 2.0) };
            var market = new PdeMarket(100.0, LocalVolatilities.Constant(0.25), new FlatRate(0.04), new FlatRate(0.01), dividends);
            var times = new[] { 0.25, 0.5, 0.75, 1.0 };
            var engine = new FdBlackScholesBarrierEngine(market, new PdeOptions { TimeSteps = 400, SpaceNodes = 600 });
            foreach (var (type, strike, barrier, up) in new[] { (OptionType.Put, 100.0, 85.0, false), (OptionType.Call, 95.0, 118.0, true), (OptionType.Call, 100.0, 90.0, false) })
            {
                var sign = (int)type;
                var expected = DiscreteBarrierReference.KnockOut(s => Math.Max(sign * (s - strike), 0.0), up, 100.0, barrier, 1.0, times, 0.04, 0.01, 0.25, cash);
                var actual = engine.Price(type, strike, up ? BarrierType.UpOut : BarrierType.DownOut, barrier, 1.0, 1.0, times).Price;
                Approx.Close(expected, actual, 5e-4, $"{type} K={strike} H={barrier}");
            }
        }

        [Fact]
        public void DividendOnAMonitoringDateObservesTheExDividendStockAndIsContinuousInTheDividendDate()
        {
            // A dividend on a monitoring date is paid first and the barrier is checked on the ex-dividend stock. The reference
            // is only first-order accurate there (the jump of the knocked value, shifted by the dividend, falls inside a cell:
            // its price moves by 1.9e-3 when its step goes from 1e-3 to 2.5e-4), so the engine is checked against it loosely
            // (2.5e-3), and tightly against its own price with the dividend 0.002 earlier, where the reference is clean and
            // agrees with the engine to 5e-6: measured difference 1e-4 between the two dividend dates.
            const double date = 0.75;
            var times = new[] { date, 1.0 };
            var options = new PdeOptions { TimeSteps = 800, SpaceNodes = 1200 };
            double Price(double dividendTime) => new FdBlackScholesBarrierEngine(
                new PdeMarket(100.0, LocalVolatilities.Constant(0.25), new FlatRate(0.04), new FlatRate(0.01), new[] { new Dividend(dividendTime, 2.0) }), options)
                .Price(OptionType.Call, 95.0, BarrierType.UpOut, 118.0, 0.0, 1.0, times).Price;
            var onDate = Price(date);
            Approx.Close(Price(date - 0.002), onDate, 3e-4, "dividend 0.002 earlier");
            var expected = DiscreteBarrierReference.KnockOut(s => Math.Max(s - 95.0, 0.0), true, 100.0, 118.0, 0.0, times, 0.04, 0.01, 0.25,
                new[] { (date, 2.0) });
            Approx.Close(expected, onDate, 2.5e-3, "reference");
        }

        [Fact]
        public void DiscreteMonitoringWithDividendsKeepsInPlusOutEqualToTheVanilla()
        {
            // Discrete knock-in is built as vanilla - knock-out, so in + out is the engine's own vanilla roll on the
            // barrier grid (which has an extra node at the barrier): it differs from the vanilla engine's price only by the
            // grid, measured 1.4e-5 here (tolerance 1e-4).
            var market = new PdeMarket(100.0, LocalVolatilities.Constant(0.25), new FlatRate(0.04), new FlatRate(0.0),
                new[] { new Dividend(0.25, 2.0), new Dividend(0.5, 2.0), new Dividend(0.75, 2.0) });
            var options = new PdeOptions { TimeSteps = 200, SpaceNodes = 300 };
            var barriers = new FdBlackScholesBarrierEngine(market, options);
            var times = new[] { 0.25, 0.5, 0.75, 1.0 };
            var knockIn = barriers.Price(OptionType.Put, 100.0, BarrierType.DownIn, 85.0, 0.0, 1.0, times).Price;
            var knockOut = barriers.Price(OptionType.Put, 100.0, BarrierType.DownOut, 85.0, 0.0, 1.0, times).Price;
            var vanilla = new FdBlackScholesVanillaEngine(market, options).European(OptionType.Put, 100.0, 1.0).Price;
            Approx.Close(vanilla, knockIn + knockOut, 1e-4, "in + out");
        }

        [Fact]
        public void ArgumentsAreValidated()
        {
            var engine = new FdBlackScholesBarrierEngine(PdeMarket.BlackScholes(Spot, Rate, Yield, Vol));
            Assert.Throws<ArgumentOutOfRangeException>(() => engine.Price(OptionType.Call, 100.0, BarrierType.UpOut, 0.0, 0.0, 1.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => engine.Price(OptionType.Call, 100.0, BarrierType.UpOut, 115.0, -1.0, 1.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => engine.Price(OptionType.Call, 100.0, (BarrierType)9, 115.0, 0.0, 1.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => engine.Price(OptionType.Call, 0.0, BarrierType.UpOut, 115.0, 0.0, 1.0));
            Assert.Throws<ArgumentOutOfRangeException>(() => engine.Price(OptionType.Call, 100.0, BarrierType.UpOut, 115.0, 0.0, 0.0));
        }
    }
}
