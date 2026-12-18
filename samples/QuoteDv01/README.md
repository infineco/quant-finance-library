# Multi-curve DV01 by market quote

Run from the repository root with .NET 8.

```sh
dotnet run --project samples/QuoteDv01 -c Release
```

The [fixture](../../InFine.QuantFinance.Market.Tests/EurQuoteRiskFixture.cs) uses the illustrative
[YieldCurve](../02-YieldCurve) market on 16 March 2026. Both swaps pay 2.50% fixed on EUR 10 million
against six-month Euribor. The 13 €STR and 11 Euribor rates calibrate curves with log-linear discount
factors. The example prints all 24 buckets and the following totals.

| Measure | 4Y | 5Y | Portfolio |
|---|---:|---:|---:|
| Base NPV (EUR) | 11345.9089 | 35116.6583 | 46462.5672 |
| €STR (EUR/bp) | -2.7659 | -10.3279 | -13.0938 |
| Euribor 6M (EUR/bp) | 3790.3812 | 4682.2211 | 8472.6023 |
| Bucket sum (EUR/bp) | 3787.6153 | 4671.8932 | 8459.5085 |
| Simultaneous quote bump (EUR/bp) | 3787.6155 | 4671.8935 | 8459.5090 |

## Using the API

`QuoteCurve` snapshots a sequence of `RateQuote(label, instrument, rate)` entries in report order.
Supply decimal rates, a curve day counter and a `CurveInterpolation`. The curve keeps references
to the instruments and conventions. Keep them stable throughout the calculation. The bootstrap uses
the default solver settings of `PiecewiseYieldCurveBuilder`. See [Program.cs](Program.cs) for a complete call.

```csharp
var report = QuoteRiskReport.Calculate(Date, Discount, [Forecast],
    [new QuoteRiskTrade("4Y", Forecast.Label, four.Npv),
     new QuoteRiskTrade("5Y", Forecast.Label, five.Npv)]);
double npv = report.BaseNpv.ByTrade["4Y"];
double forecastRisk = report.ByCurve[Forecast.Label].Portfolio;
double total = report.Total.Portfolio;
```

- Use unique trade names and unique curve names. Each quote name must be unique within its curve.
  Empty names, surrounding whitespace and duplicates differing only in case are rejected.
  Use exact names for lookups and forecast references. Each bucket is keyed by the pair
  `(Curve, Quote)` and exposes `Dv01.ByTrade` and `Dv01.Portfolio`.
- Supply a deterministic NPV function of the discount and forecast curves, returning the same
  currency for every trade. Use the discount name for both roles in a single-curve trade.
  Each forecast curve depends directly on the common discount curve. Dependencies between
  forecasts, FX conversion and historical fixing management are outside this report.
- Each bucket measures `(NPV(+0.0001) - NPV(-0.0001)) / 2`. A positive value means the trade
  gains when the quote rises. An opposite receiver cancels the payer in every bucket.
  A discount shock rebuilds discounting and all projections with unchanged forecast quotes.
  A forecast shock rebuilds just that projection. Every trade shares the same scenario curves.
- `Calibrations` records the affected input, signed shift in bp, rebuilt curve, pass count and
  maximum absolute rate residual per bootstrap. A null input identifies the base (zero shift)
  or a simultaneous shock (±1 bp). A pricing or calibration failure raises
  `InvalidOperationException` with the scenario, affected trade or curve and inner exception.
  Check finite residuals against the tolerance appropriate for your inputs.

## Interpreting the difference

The 5Y swap sits on a quoted pillar. With discounting fixed, its forecast DV01 is the fixed
annuity times the notional times one basis point, concentrated in the 5Y quote. The 4Y swap
lies between pillars and loads mainly on the 3Y and 5Y swap quotes.

`VanillaSwap.Dv01` shifts continuously compounded zero rates on both built curves. It gives
3876.2972 and 4780.3279 EUR/bp here. A one-basis-point change in a deposit, FRA or par swap
rate implies a different change in those zero rates through accruals, discounting and interpolation.
Zero-rate key bumps likewise act directly on the built curve. Neither operation recalibrates market quotes.

`Simultaneous` moves every input together. It agrees with the bucket sum to first order.
Finite bumps leave small higher-order differences. The [tests](../../InFine.QuantFinance.Market.Tests/QuoteRiskReportTests.cs)
allow EUR 0.01/bp on this fixture and require a maximum absolute rate error of 1e-10 on all 80 bootstraps.
The [QuantLib parity tool](../../tools/QuantLibParity) also checks each bucket against a separate
QuantLib 1.44 recalculation on three dates and two interpolations (`--area multicurve`).
