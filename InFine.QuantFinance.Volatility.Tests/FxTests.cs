using System;
using System.Linq;
using InFine.QuantFinance.ClosedForm;
using InFine.QuantFinance.Market;
using Xunit;

namespace InFine.QuantFinance.Volatility.Tests
{
    public class FxTests
    {
        private static readonly DateOnly Today = new(2026, 1, 2);
        private static FxMarket Market(double spot = 1.1) => new(new FxPair("EUR", "USD"), spot, Today.AddDays(4),
            new FlatForward(Today, 0.045, DayCounter.Actual365Fixed), new FlatForward(Today, 0.025, DayCounter.Actual365Fixed));
        private static FxVanilla Option(FxMarket? market = null) => new(market ?? Market(), Today.AddDays(365), Today.AddDays(369));
        private static void Close(double expected, double actual, double tolerance = 1e-10) =>
            Assert.True(Math.Abs(expected - actual) <= tolerance, $"expected {expected:G17}, actual {actual:G17}, tolerance {tolerance}");

        // Independent Simpson integration of the lognormal payoff, split at the payoff kink.
        private static double IntegralPrice(double f, double k, double w, double discount, bool call)
        {
            var z = (Math.Log(k / f) + w * w / 2) / w;
            var left = call ? z : -12; var right = call ? 12 : z;
            const int n = 20000;
            var h = (right - left) / n;
            double Integrand(double x) => Math.Max((call ? 1 : -1) * (f * Math.Exp(-w * w / 2 + w * x) - k), 0)
                * Math.Exp(-x * x / 2) / Math.Sqrt(2 * Math.PI);
            var sum = Integrand(left) + Integrand(right);
            for (var i = 1; i < n; i++) sum += (i % 2 == 0 ? 2 : 4) * Integrand(left + i * h);
            return discount * sum * h / 3;
        }
        [Fact]
        public void ForwardReconcilesSpotLagAndZeroPv()
        {
            var m = Market(); var delivery = Today.AddDays(369);
            var f = 1.1 * Math.Exp(0.02 * 365 / 365.0);
            Close(f, m.Forward(delivery)); Close(f - 1.1, m.ForwardPoints(delivery));
            Close(0, m.ForwardValue(delivery, f, 1e6), 1e-9);
            var expected = 1e6 * Math.Exp(-0.045 * 369 / 365.0) * (f - 1.08);
            Close(expected, m.ForwardValue(delivery, 1.08, 1.08e6, FxCurrency.Quote), 1e-9);
        }
        [Theory]
        [InlineData(0.9, 0.08)]
        [InlineData(1.1, 0.2)]
        [InlineData(1.4, 0.4)]
        public void VanillaMatchesIndependentIntegralParityAndCurrencyConversion(double strike, double vol)
        {
            var o = Option();
            var c = o.Price(strike, vol, OptionType.Call); var p = o.Price(strike, vol, OptionType.Put);
            Close(IntegralPrice(o.Forward, strike, vol, o.DomesticDiscount, true), c);
            Close(IntegralPrice(o.Forward, strike, vol, o.DomesticDiscount, false), p);
            Close(o.DomesticDiscount * (o.Forward - strike), c - p);
            Close(c, o.Price(strike, vol, OptionType.Call, strike, FxCurrency.Quote));
            Close(c / o.Market.CashSpot, o.Price(strike, vol, OptionType.Call, 1, FxCurrency.Base, FxCurrency.Base));
            // Invert currencies, strike and option side; inverse base notional is original quote strike leg.
            var inverse = Option(o.Market.Inverse());
            Close(c / o.Market.CashSpot, inverse.Price(1 / strike, vol, OptionType.Put, strike));
        }
        [Theory]
        [InlineData(FxDeltaConvention.Spot)]
        [InlineData(FxDeltaConvention.Forward)]
        [InlineData(FxDeltaConvention.PremiumAdjustedSpot)]
        [InlineData(FxDeltaConvention.PremiumAdjustedForward)]
        public void SignedDeltaRoundTripsAndAtmIsNeutral(FxDeltaConvention convention)
        {
            var o = Option();
            foreach (var type in new[] { OptionType.Call, OptionType.Put })
                foreach (var magnitude in new[] { 0.1, 0.25, 0.4 })
                {
                    var delta = (type == OptionType.Call ? 1 : -1) * magnitude;
                    var k = o.StrikeFromDelta(delta, 0.2, type, convention);
                    Close(delta, o.Delta(k, 0.2, type, convention), 1e-12);
                }
            var atm = o.AtmStrike(0.2, FxAtmConvention.DeltaNeutral, convention);
            Close(0, o.Delta(atm, 0.2, OptionType.Call, convention) + o.Delta(atm, 0.2, OptionType.Put, convention));
        }
        [Fact]
        public void DeltaMatchesBumpedPricesAndPremiumAdjustment()
        {
            var o = Option(); const double h = 1e-5;
            var bump = (Option(Market(1.1 + h)).Price(1.15, 0.2, OptionType.Call)
                - Option(Market(1.1 - h)).Price(1.15, 0.2, OptionType.Call)) / (2 * h);
            Close(bump, o.Delta(1.15, 0.2, OptionType.Call, FxDeltaConvention.Spot), 1e-9);
            Close(bump - o.Price(1.15, 0.2, OptionType.Call) / 1.1,
                o.Delta(1.15, 0.2, OptionType.Call, FxDeltaConvention.PremiumAdjustedSpot), 1e-9);
            var k = o.StrikeFromDelta(0.25, 0.2, OptionType.Call, FxDeltaConvention.PremiumAdjustedForward);
            Assert.True(o.Delta(k * 1.001, 0.2, OptionType.Call, FxDeltaConvention.PremiumAdjustedForward) < 0.25);
        }
        [Fact]
        public void DatesZeroVolatilityAndInvalidInputs()
        {
            var dates = new FxDateConventions(TargetCalendar.Instance);
            Assert.Equal(new DateOnly(2026, 4, 8), dates.SpotDate(new DateOnly(2026, 4, 2)));
            Assert.Equal(new DateOnly(2026, 4, 7), dates.DeliveryDate(new DateOnly(2026, 4, 3)));
            var o = Option();
            Close(o.DomesticDiscount * (o.Forward - 1), o.Price(1, 1e-16, OptionType.Call));
            Close(0, o.Price(1, 0, OptionType.Put));
            Close(0, o.Price(o.Forward, 1e-15, OptionType.Call));
            Assert.Throws<ArgumentException>(() => o.StrikeFromDelta(0.99, 0.2, OptionType.Call, FxDeltaConvention.PremiumAdjustedForward));
            Assert.Throws<ArgumentException>(() => o.StrikeFromDelta(-0.25, 0.2, OptionType.Call, FxDeltaConvention.Spot));
            Assert.Throws<ArgumentException>(() => o.StrikeFromDelta(0.25, 0, OptionType.Call, FxDeltaConvention.Spot));
            Assert.Throws<ArgumentException>(() => o.StrikeFromDelta(1, 0.2, OptionType.Call, FxDeltaConvention.Forward));
            Assert.Throws<ArgumentOutOfRangeException>(() => o.Price(1, double.NaN, OptionType.Call));
            Assert.Throws<ArgumentException>(() => new FxVanilla(o.Market, Today.AddDays(10), Today.AddDays(9)));
            Assert.Throws<ArgumentException>(() => new FxPair("USD", "usd"));
        }
        [Theory]
        [InlineData(FxDeltaConvention.Spot)]
        [InlineData(FxDeltaConvention.Forward)]
        [InlineData(FxDeltaConvention.PremiumAdjustedSpot)]
        [InlineData(FxDeltaConvention.PremiumAdjustedForward)]
        public void ReconstructsSyntheticSmileFromMarketStrangles(FxDeltaConvention delta)
        {
            var o = Option(); const double atm = 0.12;
            // Generate a smile independently of the calibrator from five explicit node volatilities.
            var vols = new[] { 0.15, 0.135, atm, 0.125, 0.14 };
            var strikes = new[] { o.StrikeFromDelta(-0.1, vols[0], OptionType.Put, delta),
                o.StrikeFromDelta(-0.25, vols[1], OptionType.Put, delta), o.AtmStrike(atm, FxAtmConvention.DeltaNeutral, delta),
                o.StrikeFromDelta(0.25, vols[3], OptionType.Call, delta), o.StrikeFromDelta(0.1, vols[4], OptionType.Call, delta) };
            double Synthetic(double k)
            {
                if (k <= strikes[0]) return vols[0];
                for (var i = 1; i < 5; i++) if (k <= strikes[i])
                        return vols[i - 1] + (vols[i] - vols[i - 1]) * (Math.Log(k) - Math.Log(strikes[i - 1])) / (Math.Log(strikes[i]) - Math.Log(strikes[i - 1]));
                return vols[4];
            }
            FxWingQuote Quote(double magnitude, double rr)
            {
                double Error(double v)
                {
                    var p = o.StrikeFromDelta(-magnitude, v, OptionType.Put, delta);
                    var c = o.StrikeFromDelta(magnitude, v, OptionType.Call, delta);
                    return IntegralPrice(o.Forward, p, Synthetic(p), o.DomesticDiscount, false)
                        + IntegralPrice(o.Forward, c, Synthetic(c), o.DomesticDiscount, true)
                        - IntegralPrice(o.Forward, p, v, o.DomesticDiscount, false)
                        - IntegralPrice(o.Forward, c, v, o.DomesticDiscount, true);
                }
                double lo = 0.1, hi = 0.18;
                for (var i = 0; i < 45; i++) { var mid = (lo + hi) / 2; if (Error(mid) > 0) lo = mid; else hi = mid; }
                return new FxWingQuote(magnitude, rr, (lo + hi) / 2 - atm);
            }
            var q25 = Quote(0.25, vols[3] - vols[1]); var q10 = Quote(0.1, vols[4] - vols[0]);
            var smile = FxSmile.Calibrate(o, atm, q25, q10, delta);
            for (var i = 0; i < 5; i++) Close(vols[i], smile.Volatility(strikes[i]), 2e-8);
            foreach (var error in smile.Errors) { Close(0, error.RiskReversalError, 1e-12); Close(0, error.StranglePriceError); }
            Assert.True(smile.Iterations > 0);
            var failure = Assert.Throws<InvalidOperationException>(() => FxSmile.Calibrate(o, atm, q25, q10, delta, maxIterations: 1));
            Assert.Contains("PV error", failure.Message);
        }
    }
}
