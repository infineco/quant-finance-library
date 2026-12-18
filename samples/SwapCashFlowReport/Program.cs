using System;
using InFine.QuantFinance.Market;

var today = new DateOnly(2025, 1, 15);
var discount = new FlatForward(today, 0.02, DayCounter.Actual365Fixed);
var forecast = new FlatForward(today, 0.03, DayCounter.Actual365Fixed);
var swap = VanillaSwap.FromDates(today, today.AddYears(1), SwapConventions.EurSixMonth,
    fixedRate: 0.025, floatingSpread: 0.001, notional: 10_000_000, direction: SwapDirection.Payer);

var report = SwapCashFlowReport.Create(swap, discount, forecast);
Console.WriteLine($"{report.Direction} on {report.ValuationDate:yyyy-MM-dd} (EUR)");
Console.WriteLine("Leg       Payment         Rate      Signed amount         DF             PV");
foreach (var row in report.Rows)
{
    var c = row.Coupon;
    Console.WriteLine($"{row.Leg,-9} {c.PaymentDate:yyyy-MM-dd} {c.Rate,10:F8} {row.SignedAmount,16:F2} {row.DiscountFactor,10:F8} {row.PresentValue,14:F2}");
}
Console.WriteLine($"Fixed {report.FixedLegPv:F2}  Floating {report.FloatingLegPv:F2}");
Console.WriteLine($"Report NPV {report.Npv:F2}  Swap NPV {swap.Npv(discount, forecast):F2}");
