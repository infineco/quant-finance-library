# Signed swap cash flows

Run from the repository root with the .NET 8 SDK.

```sh
dotnet run -c Release --project samples/SwapCashFlowReport
```

This one-year EUR payer uses synthetic discount and forecast curves. The final lines should read

```text
Fixed -245049.67  Floating 307753.01
Report NPV 62703.35  Swap NPV 62703.35
```

See the [report API and matching Excel formulas](../../docs/swap-cash-flow-report.md) for the individual coupons.
