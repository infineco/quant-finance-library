using ExcelDna.Integration;
using InFine.QuantFinance.Excel.Core;

namespace InFine.QuantFinance.Excel
{
    /// <summary>Worksheet export of signed vanilla swap coupons.</summary>
    public static class SwapCashFlowFunctions
    {
        [ExcelFunction(Name = "QF.SWAP.CASHFLOWS", Category = "InFine QuantFinance", IsThreadSafe = true,
            Description = "Signed EUR swap coupons and present values with headers. Annual fixed vs projected 6M floating, no historical fixings.")]
        public static object SwapCashFlows(
            [ExcelArgument(Name = "discount", Description = "Discount curve handle. Its reference date is the valuation date.")] object discount,
            [ExcelArgument(Name = "start", Description = "Unadjusted swap start date.")] object start,
            [ExcelArgument(Name = "end", Description = "Unadjusted swap maturity date.")] object end,
            [ExcelArgument(Name = "fixedRate", Description = "Decimal fixed rate, e.g. 0.025 for 2.5%.")] object fixedRate,
            [ExcelArgument(Name = "notional", Description = "Positive notional in EUR.")] object notional,
            [ExcelArgument(Name = "direction", Description = "PAYER or RECEIVER of the fixed leg.")] object direction,
            [ExcelArgument(Name = "forecast", Description = "Forecast curve handle (defaults to discount).")] object forecast = null,
            [ExcelArgument(Name = "spread", Description = "Decimal spread added to each forward (default zero).")] object spread = null) =>
            Xl.Out(QuantFunctions.Default.SwapCashFlows(Xl.In(discount), Xl.In(start), Xl.In(end), Xl.In(fixedRate),
                Xl.In(notional), Xl.In(direction), Xl.In(forecast), Xl.In(spread)));
    }
}
