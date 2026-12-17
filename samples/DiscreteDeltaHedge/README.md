# Discrete delta hedging with funding

Run from the repository root with .NET 8.

```sh
dotnet run -c Release --project samples/DiscreteDeltaHedge
dotnet test InFine.QuantFinance.Backtesting.Tests -c Release --filter FullyQualifiedName~DeltaHedge
```

The example writes one European call with spot and strike 100, maturity one year, drift and funding rate
2%, zero dividends and hedge volatility 20%. The Black-Scholes premium is 8.91603728. The same 20,000
Philox paths (seed 38, stream 0, path index starting at zero, Box-Muller pairs) supply all grids and both
fee rates. The second scenario reuses the standard normals with 25% realised volatility.

## Results

Amounts are per option at expiry, except for fees which are summed at transaction dates.
A positive P&L is a gain for the writer. VaR and ES use losses, so larger positive values mean worse outcomes.

| Realised vol | Steps | Fee (bp) | Mean P&L | Std dev | RMSE | VaR 95% | ES 95% | Mean fees |
|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 20% | 12 | 0 | 0.00657 | 1.94059 | 1.94061 | 3.23688 | 4.56279 | 0 |
| 20% | 63 | 0 | -0.00295 | 0.86750 | 0.86750 | 1.43942 | 1.99824 | 0 |
| 20% | 252 | 0 | 0.00320 | 0.43520 | 0.43521 | 0.70386 | 1.00417 | 0 |
| 20% | 12 | 5 | -0.10429 | 1.94656 | 1.94935 | 3.36502 | 4.69686 | 0.10977 |
| 20% | 63 | 5 | -0.18718 | 0.87460 | 0.89441 | 1.65924 | 2.23405 | 0.18240 |
| 20% | 252 | 5 | -0.30762 | 0.45075 | 0.54571 | 1.09325 | 1.42042 | 0.30773 |
| 25% | 252 | 0 | -1.98653 | 0.99732 | 2.22282 | 3.81295 | 4.39412 | 0 |
| 25% | 252 | 5 | -2.32509 | 1.09725 | 2.57099 | 4.30268 | 4.92003 | 0.33510 |

At matched volatilities, daily trading reduces dispersion and tail losses, but raises the mean fee bill.
On the daily grid the mean P&L falls by 0.31082 with 5 bp costs. That exceeds the 0.30773 nominal fees
because earlier payments also incur financing. At 25% realised volatility, daily trading still leaves a
mean loss near 2 before fees. The writer received a premium based on a lower volatility.

## CPU API and conventions

```csharp
using InFine.QuantFinance.Backtesting;
using InFine.QuantFinance.ClosedForm;

var hedge = new DeltaHedge(OptionType.Put, 100, 105, 1, 0.02, 0.01, 0.20, feeRate: 0.0005);
HedgeLedgerEntry[] ledger = hedge.Ledger(new double[] { 105, 95, 98, 91 });
double[] daily = HedgePaths.LogReturns(8195, 252, 1, 0.02, 0.01, 0.25, 38);
double[] spots = HedgePaths.Spots(100, daily, 8195, 63);
HedgeResult result = hedge.Simulate(spots, 8195);
HedgeStatistics statistics = result.Statistics(0.95);
```

- Supply positive ex-dividend spots **after** inception, including maturity. Use a single vector for
  `Ledger` or consecutive time rows of all paths for `Simulate`. Keep spot, maturity and yield consistent
  across the hedge and path generator. One daily log return is
  `(drift - q - realisedVolatility² / 2) dt + realisedVolatility sqrt(dt) Z`.
  `Spots` accumulates path-major daily log returns in chronological order and samples every 21, 4 or 1 days.
  This preserves exact common spots. The example checks every terminal spot against the daily panel.
- The writer receives `Premium` (optional override, otherwise the price at hedge volatility) and buys
  the long option's delta, negative for puts. Each signed trade costs `trade * spot` plus a positive
  fee on absolute notional, including opening and closing trades. There is no separate option fee.
- At each later observation, cash first earns `cash * (exp(r dt) - 1)` and the stock pays
  `previousShares * previousSpot * q * dt`. This left-endpoint approximation pays cash at period end.
  A short pays the dividend. Rates, continuous yield and volatilities are constant. Borrowing and lending
  have the same rate. The example independently compounds the non-interest flows on path zero to expiry
  and checks terminal P&L within 1e-10 to allow floating-point cancellation.
- At expiry the hedge goes to zero and the writer pays intrinsic value. Final cash equals P&L.
  `Pnl` and `Fees` retain path order. `Statistics` reports population standard deviation, RMSE about zero,
  linearly interpolated P&L percentiles (5, 50, 95), and `HistoricalRisk` empirical lower VaR and
  fractional-tail ES on negative P&L. VaR can differ slightly from the negated interpolated percentile.

## Hybridizer batch interface

`DeltaHedgeKernels.EvaluatePath` is the CPU core. The grid-stride entry point processes one path per
iteration. Pass the same time-major FP64 panel to both implementations, with the initial spot separate.
Use distinct FP64 output arrays of length `paths`. The caller validates dimensions and parameters before
launch. Random generation, spot aggregation, ledger allocation and statistics stay outside the kernel.

```csharp
dynamic kernels = runner.Wrap(new DeltaHedgeKernels());
kernels.SimulatePaths(8195, 63, spots, -1, 100.0, 105.0, 1.0, 0.02, 0.01, 0.20, 0.0005,
    hedge.Premium, pnl, fees);
```

The fourth argument is +1 for calls or -1 for puts. See the
[CUDA parity test](../../InFine.QuantFinance.Backtesting.Tests/DeltaHedgeCudaTests.cs) for launch,
synchronisation and per-path error bounds. This example does not measure throughput.
