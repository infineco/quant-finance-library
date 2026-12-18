using InFine.QuantFinance.Market;

namespace InFine.QuantFinance.Excel.Core
{
    public sealed partial class QuantFunctions
    {
        /// <summary>
        /// QF.SWAP.CASHFLOWS(discount, start, end, fixedRate, notional, direction, [forecast], [spread]).
        /// Returns a header and one row per signed EUR swap coupon. Dates are Excel serials, rates are decimals.
        /// The forecast handle defaults to the discount handle and the spread to zero.
        /// </summary>
        public object SwapCashFlows(object? discount, object? start, object? end, object? fixedRate, object? notional,
            object? direction, object? forecast = null, object? spread = null) =>
            Run("QF.SWAP.CASHFLOWS", () =>
            {
                var discountCurve = Cache.Get<IYieldCurve>(Arg.Text(discount, "discount"));
                var forecastCurve = Arg.IsMissing(forecast) ? discountCurve : Cache.Get<IYieldCurve>(Arg.Text(forecast, "forecast"));
                var side = Names.Normalize(Arg.Text(direction, "direction")) switch
                {
                    "PAYER" => SwapDirection.Payer,
                    "RECEIVER" => SwapDirection.Receiver,
                    _ => throw new XlException(XlError.Value, "direction: expected PAYER or RECEIVER of the fixed leg"),
                };
                double amount = Arg.Double(notional, "notional");
                if (!double.IsFinite(amount) || amount <= 0.0)
                    throw new XlException(XlError.Num, "notional: expected a positive finite amount");

                var swap = VanillaSwap.FromDates(Arg.Date(start, "start"), Arg.Date(end, "end"), SwapConventions.EurSixMonth,
                    Arg.Double(fixedRate, "fixedRate"), Arg.Double(spread, "spread", 0.0), amount, side);
                return SwapTable(SwapCashFlowReport.Create(swap, discountCurve, forecastCurve));
            });

        private static object[,] SwapTable(SwapCashFlowReport report)
        {
            string[] headers = ["ValuationDate", "Direction", "Leg", "AccrualStart", "AccrualEnd", "YearFraction",
                "PaymentDate", "Rate", "SignedAmount", "DiscountFactor", "PresentValue"];
            var table = new object[report.Rows.Count + 1, headers.Length];
            for (int j = 0; j < headers.Length; j++) table[0, j] = headers[j];
            int i = 1;
            foreach (var row in report.Rows)
            {
                var coupon = row.Coupon;
                table[i, 0] = ExcelDates.ToSerial(report.ValuationDate);
                table[i, 1] = report.Direction.ToString();
                table[i, 2] = row.Leg.ToString();
                table[i, 3] = ExcelDates.ToSerial(coupon.AccrualStart);
                table[i, 4] = ExcelDates.ToSerial(coupon.AccrualEnd);
                table[i, 5] = Finite(coupon.YearFraction);
                table[i, 6] = ExcelDates.ToSerial(coupon.PaymentDate);
                table[i, 7] = Finite(coupon.Rate);
                table[i, 8] = Finite(row.SignedAmount);
                table[i, 9] = Finite(row.DiscountFactor);
                table[i, 10] = Finite(row.PresentValue);
                i++;
            }
            return table;
        }
    }
}
