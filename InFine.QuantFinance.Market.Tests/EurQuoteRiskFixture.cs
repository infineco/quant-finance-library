using System;
using InFine.QuantFinance.Market;

namespace InFine.QuantFinance.Samples;

// The illustrative market of samples/02-YieldCurve. Also compiled by samples/QuoteDv01.
internal static class EurQuoteRiskFixture
{
    internal static readonly DateOnly Date = new(2026, 3, 16);
    private static readonly OvernightIndex Estr = OvernightIndex.Estr();
    private static readonly IHolidayCalendar Target = TargetCalendar.Instance;

    private static RateQuote Ois(string tenor, double rate) =>
        new("OIS " + tenor, OisSwap.FromTenor(Date, Period.Parse(tenor), Estr, OisConventions.EstrOis), rate);

    private static RateQuote Fra(string start, double rate) =>
        new("FRA " + start, ForwardRateAgreement.FromTenors(Date, Period.Parse(start), Period.Parse("6M"),
            Target, 2, BusinessDayConvention.ModifiedFollowing, DayCounter.Actual360, true), rate);

    private static RateQuote Swap(string tenor, double rate) =>
        new("Swap " + tenor, VanillaSwap.FromTenor(Date, Period.Parse(tenor), SwapConventions.EurSixMonth), rate);

    internal static readonly QuoteCurve Discount = new("€STR", DayCounter.Actual365Fixed, CurveInterpolation.LogLinearDiscount,
    [
        new("Deposit 1D", Deposit.FromTenor(Date, Period.Parse("1D"), Target, 0, BusinessDayConvention.Following), 0.01920),
        Ois("1M", 0.01935), Ois("3M", 0.01950), Ois("6M", 0.01968), Ois("1Y", 0.02005),
        Ois("2Y", 0.02075), Ois("3Y", 0.02150), Ois("5Y", 0.02275), Ois("7Y", 0.02380),
        Ois("10Y", 0.02510), Ois("15Y", 0.02630), Ois("20Y", 0.02655), Ois("30Y", 0.02560),
    ]);

    internal static readonly QuoteCurve Forecast = new("Euribor 6M", DayCounter.Actual365Fixed, CurveInterpolation.LogLinearDiscount,
    [
        new("Deposit 6M", Deposit.FromTenor(Date, Period.Parse("6M"), Target, 2,
            BusinessDayConvention.ModifiedFollowing, DayCounter.Actual360, true), 0.02215),
        Fra("6M", 0.02290), Fra("12M", 0.02390), Swap("2Y", 0.02390), Swap("3Y", 0.02455),
        Swap("5Y", 0.02575), Swap("7Y", 0.02690), Swap("10Y", 0.02830), Swap("15Y", 0.02930),
        Swap("20Y", 0.02945), Swap("30Y", 0.02845),
    ]);

    internal static VanillaSwap Trade(string tenor, SwapDirection direction = SwapDirection.Payer) =>
        VanillaSwap.FromTenor(Date, Period.Parse(tenor), SwapConventions.EurSixMonth,
            fixedRate: 0.025, notional: 10_000_000, direction: direction);
}
