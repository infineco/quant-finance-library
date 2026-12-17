using System;

namespace InFine.QuantFinance.Market
{
    /// <summary>FX orientation: units of quote (domestic) currency per unit of base (foreign) currency.</summary>
    public sealed record FxPair
    {
        public string BaseCurrency { get; }
        public string QuoteCurrency { get; }
        public FxPair(string baseCurrency, string quoteCurrency)
        {
            if (string.IsNullOrWhiteSpace(baseCurrency) || string.IsNullOrWhiteSpace(quoteCurrency))
                throw new ArgumentException("Both currency identifiers are required.");
            BaseCurrency = baseCurrency.ToUpperInvariant();
            QuoteCurrency = quoteCurrency.ToUpperInvariant();
            if (BaseCurrency == QuoteCurrency) throw new ArgumentException("Currencies must differ.");
        }
        public FxPair Inverse() => new(QuoteCurrency, BaseCurrency);
        public override string ToString() => $"{BaseCurrency}/{QuoteCurrency}";
    }

    /// <summary>Currency relative to an explicitly oriented FX pair.</summary>
    public enum FxCurrency { Base, Quote }
    /// <summary>Signed call/put delta; spot premium adjustment subtracts domestic PV divided by quoted spot.</summary>
    public enum FxDeltaConvention { Spot, Forward, PremiumAdjustedSpot, PremiumAdjustedForward }
    /// <summary>ATM forward or delta-neutral straddle, using the selected delta convention.</summary>
    public enum FxAtmConvention { Forward, DeltaNeutral }

    /// <summary>Calendar and business-day rules shared by FX products. Supply a joint currency calendar.</summary>
    public sealed record FxDateConventions
    {
        public IHolidayCalendar Calendar { get; }
        public int SpotLag { get; }
        public BusinessDayConvention Roll { get; }
        public FxDateConventions(IHolidayCalendar calendar, int spotLag = 2,
            BusinessDayConvention roll = BusinessDayConvention.ModifiedFollowing)
        {
            ArgumentNullException.ThrowIfNull(calendar);
            if (spotLag < 0) throw new ArgumentOutOfRangeException(nameof(spotLag));
            if (!Enum.IsDefined(roll)) throw new ArgumentOutOfRangeException(nameof(roll));
            Calendar = calendar;
            SpotLag = spotLag;
            Roll = roll;
        }
        public DateOnly SpotDate(DateOnly tradeDate) => Calendar.Advance(tradeDate, SpotLag);
        public DateOnly DeliveryDate(DateOnly unadjustedDate) => Calendar.Adjust(unadjustedDate, Roll);
    }
}
