# Explain a vanilla swap NPV

A payer pays fixed and receives floating. For a EUR 10 million payer at 2.5% fixed, discounted at 2% with a
3% forecast curve and a 10 bp floating spread, the one-year example below gives a fixed PV of EUR -245,049.67
and a floating PV of EUR 307,753.01. The NPV is EUR 62,703.35. Totals use full precision before rounding.

## C# API

Run `dotnet run -c Release --project samples/SwapCashFlowReport` from the repository root.
In `InFine.QuantFinance.Market`, pass an existing swap and curves to the host-side report.

```csharp
var report = SwapCashFlowReport.Create(swap, discount, forecast);
foreach (var row in report.Rows)
    Console.WriteLine($"{row.Leg} {row.Coupon.PaymentDate:yyyy-MM-dd} {row.SignedAmount:F2} {row.PresentValue:F2}");
```

Use `SwapCashFlowReport.Create(swap, curve)` for single-curve pricing. The snapshot records the discount curve's
reference date as `ValuationDate` and the swap's `Direction`. Each `SwapCashFlowRow` keeps the original
`LegCashFlow` from `FixedLegCashFlows()` or `FloatingLegCashFlows(forecast)` in `Coupon`.
The report applies the leg sign to the coupon amount, preserving negative rates. Positive cash is received.
For a receiver both signs reverse. Each `PresentValue` is the signed amount times the payment-date
`DiscountFactor`. The two sums, `FixedLegPv` and `FloatingLegPv`, add up to `Npv`.
Calling `VanillaSwap.Npv` alone does not generate a report.

### Fixings and dates

Use curves as of the same valuation date and swaps starting on or after that date. Like the pricer, the report
projects every floating coupon, including one starting on the valuation date. The rate is the simple forward
over the adjusted accrual period plus the spread. There is no fixing history, fixing lag, payment lag or
principal exchange. A curve cannot be queried before its reference date.

## Excel workbook

`QF.SWAP.CASHFLOWS(discount, start, end, fixedRate, notional, direction, [forecast], [spread])`
takes curve handles from `QF.CURVE.FLAT` or `QF.CURVE.BOOTSTRAP`. Omit the forecast handle to reuse the
discount curve. The spread defaults to zero. Rates and spreads are decimals. Use a positive EUR notional and
`PAYER` or `RECEIVER` for the fixed leg.

The worksheet uses `VanillaSwap.FromDates` with `SwapConventions.EurSixMonth`. Supply unadjusted start and end
dates directly. There is no spot offset. Both schedules roll Modified Following on TARGET and are built
backwards, allowing a short first period. Fixed coupons are annual 30/360 Bond Basis and floating coupons
are semiannual Actual/360.

Enter these formulas in a blank sheet with dynamic arrays and the 1900 date system.

| Cell | Formula |
| --- | --- |
| B1 | `=QF.CURVE.FLAT("ReportDiscount",DATE(2025,1,15),0.02,"ACT/365F")` |
| B2 | `=QF.CURVE.FLAT("ReportForecast",DATE(2025,1,15),0.03,"ACT/365F")` |
| A4 | `=QF.SWAP.CASHFLOWS(B1,DATE(2025,1,15),DATE(2026,1,15),0.025,10000000,"PAYER",B2,0.001)` |
| K9 | `=SUM(K5:K7)` |

The result fills A4:K7 with one header row and three coupons. Format A, D, E and G in the output as dates.
Fixed rows come first, then floating rows in schedule order. The table shows rounded values for readability.

| ValuationDate | Direction | Leg | AccrualStart | AccrualEnd | YearFraction | PaymentDate | Rate | SignedAmount | DiscountFactor | PresentValue |
| --- | --- | --- | --- | --- | ---: | --- | ---: | ---: | ---: | ---: |
| 2025-01-15 | Payer | Fixed | 2025-01-15 | 2026-01-15 | 1 | 2026-01-15 | 0.02500000 | -250000.00 | 0.98019867 | -245049.67 |
| 2025-01-15 | Payer | Floating | 2025-01-15 | 2025-07-15 | 0.50277778 | 2025-07-15 | 0.03081023 | 154906.99 | 0.99013121 | 153378.25 |
| 2025-01-15 | Payer | Floating | 2025-07-15 | 2026-01-15 | 0.51111111 | 2026-01-15 | 0.03081392 | 157493.34 | 0.98019867 | 154374.77 |

K9 should display **62703.35** to two decimal places. Changing the direction to `RECEIVER` should give
**-62703.35**. Invalid direction or malformed handles return `#VALUE!`, stale handles return `#REF!`,
and invalid schedules or non-positive notionals return `#NUM!`. Use `=QF.LASTERROR()` for details.

## Verification

Run `dotnet test QuantFinance.sln -c Release`. The report tests compare each leg and the total with the
existing pricer to an absolute EUR 0.01 per EUR 10 million, including near-zero par values. They also check
the zero-spread single-curve floating PV against the difference of endpoint discount factors times notional.
Excel.Core checks the sheet against flat-curve formulas without loading Excel. To smoke-test the add-in,
[load the XLL in Windows Excel](excel.md) and check the spill and both signs above.
