using System;

namespace InFine.QuantFinance.Market
{
    /// <summary>Two curves and a spot quote settling on SpotDate, quoted domestic per foreign.</summary>
    public sealed class FxMarket
    {
        public FxPair Pair { get; }
        public double Spot { get; }
        public DateOnly SpotDate { get; }
        public DateOnly ValuationDate => DomesticCurve.ReferenceDate;
        public IYieldCurve DomesticCurve { get; }
        public IYieldCurve ForeignCurve { get; }
        /// <summary>Immediate-delivery exchange rate used to convert present values.</summary>
        public double CashSpot => Spot * DomesticCurve.DiscountFactor(SpotDate) / ForeignCurve.DiscountFactor(SpotDate);
        public FxMarket(FxPair pair, double spot, DateOnly spotDate, IYieldCurve domesticCurve, IYieldCurve foreignCurve)
        {
            ArgumentNullException.ThrowIfNull(pair);
            ArgumentNullException.ThrowIfNull(domesticCurve);
            ArgumentNullException.ThrowIfNull(foreignCurve);
            if (!(spot > 0) || !double.IsFinite(spot)) throw new ArgumentOutOfRangeException(nameof(spot));
            if (domesticCurve.ReferenceDate != foreignCurve.ReferenceDate || spotDate < domesticCurve.ReferenceDate)
                throw new ArgumentException("Curves must share a valuation date no later than spot date.");
            Pair = pair; Spot = spot; SpotDate = spotDate;
            DomesticCurve = domesticCurve; ForeignCurve = foreignCurve;
        }
        public double Forward(DateOnly deliveryDate)
        {
            if (deliveryDate < SpotDate) throw new ArgumentOutOfRangeException(nameof(deliveryDate));
            return CashSpot * ForeignCurve.DiscountFactor(deliveryDate) / DomesticCurve.DiscountFactor(deliveryDate);
        }
        /// <summary>Outright forward less spot, in quote currency units (not scaled pips).</summary>
        public double ForwardPoints(DateOnly deliveryDate) => Forward(deliveryDate) - Spot;
        /// <summary>PV of receiving base and paying strike times base at delivery; negative notional reverses the trade.</summary>
        public double ForwardValue(DateOnly deliveryDate, double strike, double notional,
            FxCurrency notionalCurrency = FxCurrency.Base, FxCurrency valueCurrency = FxCurrency.Quote)
        {
            var units = BaseUnits(notional, notionalCurrency, strike);
            return ConvertDomestic(units * DomesticCurve.DiscountFactor(deliveryDate) * (Forward(deliveryDate) - strike), valueCurrency);
        }
        /// <summary>Quote notionals represent the fixed strike leg, so base units equal quote notional / strike.</summary>
        public static double BaseUnits(double notional, FxCurrency currency, double strike)
        {
            if (!double.IsFinite(notional)) throw new ArgumentOutOfRangeException(nameof(notional));
            if (!(strike > 0) || !double.IsFinite(strike)) throw new ArgumentOutOfRangeException(nameof(strike));
            return currency switch
            {
                FxCurrency.Base => notional,
                FxCurrency.Quote => notional / strike,
                _ => throw new ArgumentOutOfRangeException(nameof(currency))
            };
        }
        public double ConvertDomestic(double value, FxCurrency currency) => currency switch
        {
            FxCurrency.Quote => value,
            FxCurrency.Base => value / CashSpot,
            _ => throw new ArgumentOutOfRangeException(nameof(currency))
        };
        public FxMarket Inverse() => new(Pair.Inverse(), 1 / Spot, SpotDate, ForeignCurve, DomesticCurve);
    }
}
