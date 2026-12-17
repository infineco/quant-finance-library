using System;
using InFine.QuantFinance.Market;
using InFine.QuantFinance.ClosedForm;

namespace InFine.QuantFinance.Volatility
{
    /// <summary>Host-side Garman–Kohlhagen pricing with separate expiry and delivery dates.</summary>
    public sealed class FxVanilla
    {
        public FxMarket Market { get; }
        public DateOnly Expiry { get; }
        public DateOnly Delivery { get; }
        public double Time { get; }
        public double Forward => Market.Forward(Delivery);
        public double DomesticDiscount => Market.DomesticCurve.DiscountFactor(Delivery);
        public FxVanilla(FxMarket market, DateOnly expiry, DateOnly delivery, IDayCounter? expiryDayCounter = null)
        {
            ArgumentNullException.ThrowIfNull(market);
            if (expiry < market.ValuationDate || delivery < expiry || delivery < market.SpotDate)
                throw new ArgumentException("Require valuation <= expiry <= delivery and spot <= delivery.");
            Market = market; Expiry = expiry; Delivery = delivery;
            Time = (expiryDayCounter ?? DayCounter.Actual365Fixed).YearFraction(market.ValuationDate, expiry);
            if (Time < 0 || !double.IsFinite(Time)) throw new ArgumentException("Invalid expiry year fraction.");
        }
        private static int Sign(OptionType type) => type switch
        {
            OptionType.Call => 1,
            OptionType.Put => -1,
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
        private double Width(double strike, double volatility)
        {
            if (!(strike > 0) || !double.IsFinite(strike)) throw new ArgumentOutOfRangeException(nameof(strike));
            if (volatility < 0 || !double.IsFinite(volatility)) throw new ArgumentOutOfRangeException(nameof(volatility));
            var width = volatility * Math.Sqrt(Time);
            if (!double.IsFinite(width)) throw new ArgumentOutOfRangeException(nameof(volatility));
            return width;
        }
        public double Price(double strike, double volatility, OptionType type, double notional = 1,
            FxCurrency notionalCurrency = FxCurrency.Base, FxCurrency premiumCurrency = FxCurrency.Quote)
        {
            var w = Width(strike, volatility);
            var phi = Sign(type);
            var units = FxMarket.BaseUnits(notional, notionalCurrency, strike);
            double value;
            if (w < 1e-14) value = Math.Max(phi * (Forward - strike), 0);
            else
            {
                var d1 = Math.Log(Forward / strike) / w + w / 2;
                value = phi * (Forward * NormalDistribution.Cdf(phi * d1) - strike * NormalDistribution.Cdf(phi * (d1 - w)));
            }
            return Market.ConvertDomestic(units * DomesticDiscount * value, premiumCurrency);
        }
        /// <summary>Signed delta per base unit, holding volatility and both curves fixed. Spot means quoted spot.</summary>
        public double Delta(double strike, double volatility, OptionType type, FxDeltaConvention convention)
        {
            var w = Width(strike, volatility);
            var phi = Sign(type);
            if (!Enum.IsDefined(convention)) throw new ArgumentOutOfRangeException(nameof(convention));
            var adjusted = IsAdjusted(convention);
            double probability;
            if (w < 1e-14) probability = phi * (Forward - strike) > 0 ? 1 : Forward == strike ? 0.5 : 0;
            else
            {
                var d1 = Math.Log(Forward / strike) / w + w / 2;
                probability = NormalDistribution.Cdf(phi * (adjusted ? d1 - w : d1));
            }
            var delta = phi * probability * (adjusted ? strike / Forward : 1);
            return delta * SpotScale(convention);
        }
        private double SpotScale(FxDeltaConvention convention) =>
            convention is FxDeltaConvention.Spot or FxDeltaConvention.PremiumAdjustedSpot ? DomesticDiscount * Forward / Market.Spot : 1;
        public static bool IsAdjusted(FxDeltaConvention convention) =>
            convention is FxDeltaConvention.PremiumAdjustedSpot or FxDeltaConvention.PremiumAdjustedForward;
        public double AtmStrike(double volatility, FxAtmConvention atm, FxDeltaConvention delta)
        {
            var w = Width(Forward, volatility);
            if (!Enum.IsDefined(delta)) throw new ArgumentOutOfRangeException(nameof(delta));
            return atm switch
            {
                FxAtmConvention.Forward => Forward,
                FxAtmConvention.DeltaNeutral => Forward * Math.Exp((IsAdjusted(delta) ? -1 : 1) * w * w / 2),
                _ => throw new ArgumentOutOfRangeException(nameof(atm))
            };
        }
        /// <summary>Premium-adjusted calls use the larger-strike root (right of maximum delta). Puts have a unique root.</summary>
        public double StrikeFromDelta(double delta, double volatility, OptionType type, FxDeltaConvention convention)
        {
            var w = Width(Forward, volatility);
            var phi = Sign(type);
            if (!Enum.IsDefined(convention)) throw new ArgumentOutOfRangeException(nameof(convention));
            if (!(w > 1e-14) || !double.IsFinite(delta) || phi * delta <= 0)
                throw new ArgumentException("Delta inversion requires positive expiry/volatility and a correctly signed nonzero delta.");
            var target = phi * delta / SpotScale(convention);
            if (!IsAdjusted(convention))
            {
                if (!(target < 1)) throw new ArgumentException("Delta is outside the attainable range.");
                var result = Forward * Math.Exp(w * w / 2 - phi * w * NormalDistribution.InverseCdf(target));
                if (!(result > 0) || !double.IsFinite(result)) throw new ArgumentException("Strike is outside the representable range.");
                return result;
            }
            // Solve in log(K/F). Bound the search to representable, financially meaningful strikes.
            var bound = Math.Min(600, Math.Max(40, 12 * w + w * w));
            double Value(double x) => Math.Exp(x) * NormalDistribution.Cdf(phi * (-x / w - w / 2));
            double lo = -bound, hi = bound;
            if (phi == 1)
            {
                // Unimodal call delta: first locate its maximum, then invert only the descending branch.
                for (var i = 0; i < 180; i++)
                {
                    var a = lo + (hi - lo) / 3; var b = hi - (hi - lo) / 3;
                    if (Value(a) < Value(b)) lo = a; else hi = b;
                }
                lo = (lo + hi) / 2; hi = bound;
                if (target > Value(lo)) throw new ArgumentException("Premium-adjusted call delta exceeds its maximum.");
            }
            if (phi == -1 && (target < Value(lo) || target > Value(hi)))
                throw new ArgumentException("Put delta is outside the numerical strike range.");
            if (phi == 1 && target < Value(hi)) throw new ArgumentException("Call delta is outside the numerical strike range.");
            for (var i = 0; i < 180; i++)
            {
                var mid = (lo + hi) / 2;
                if ((Value(mid) > target) == (phi == 1)) lo = mid; else hi = mid;
            }
            var strike = Forward * Math.Exp((lo + hi) / 2);
            if (!(strike > 0) || !double.IsFinite(strike) || Math.Abs(Delta(strike, volatility, type, convention) - delta) > 1e-10)
                throw new ArgumentException("Delta cannot be resolved within numerical tolerance.");
            return strike;
        }
    }
}
