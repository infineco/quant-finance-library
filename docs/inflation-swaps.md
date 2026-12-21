# Inflation swaps

`InFine.QuantFinance.Market` provides `InflationIndex`, `IInflationProjection`,
and `InflationSwap` for deterministic zero-coupon and year-on-year valuation.
No external data, calibration service or optional dependency is required.

## Monthly observations and publication

Construct `InflationIndex` with a dictionary keyed by first-of-month `DateOnly`
values and a function mapping each month to its publication date. The dictionary
is copied. Levels must be finite and positive. The publication function must
cover missing months as well as supplied months: this is what distinguishes a
missing published fixing from a legitimately unpublished observation.

`MonthlyIndex(month, valuationDate, projection)` uses history if publication is
on or before valuation. A missing published fixing throws `InvalidOperationException`;
it is never silently forecast. Before publication, even an entry already loaded
in history is ignored and `IInflationProjection.MonthlyIndex` supplies the level.
A projection used for forecasting must have exactly the requested `ValuationDate`.
A fully fixed observation needs no projection. Forecast levels are validated.

`Observe(date, lagMonths, interpolation, valuationDate, projection)` first shifts
the date backward by whole calendar months using `DateOnly.AddMonths` (clipping
invalid month-end days). `Flat` takes the level of that month. `Linear` returns

```
I = I_month + w * (I_nextMonth - I_month)
w = (laggedDay - 1) / daysInLaggedMonth
```

Each endpoint is resolved independently against publication. At zero weight the
next month is not requested. For example, 31 May 2024 with a three-month lag maps
to 29 February: levels 100 and 110 interpolate to `100 + 28/29 * 10`.
This explicitly chosen lag-then-interpolate convention is not universal; callers
must check their contract's conventions.

Publication dates have day resolution: a fixing is available for the entire
publication date. Intraday cutoffs and revision vintages are not modeled. Supply
point-in-time historical values, an immutable publication calendar and a projection
calibrated only to information known at valuation. Date checks cannot detect a
forecast internally fitted with future data or a revised historical series.

## Contracts and cash flows

Construct `InflationSwap(schedule, fixedDayCounter, type, fixedRate, notional,
direction, observationLagMonths, interpolation)`. It reuses `ScheduleBuilder`,
`Schedule`, `IDayCounter`, `SwapDirection` and nominal `IYieldCurve` implementations.
Defaults are payer of fixed, three-month lag and linear interpolation. Notional
must be positive; use direction to reverse exposure.

Observations and fixed accrual fractions use **unadjusted** schedule boundaries;
payment uses each **adjusted** period end. No extra payment lag is applied.
The curve reference date is valuation: payments before it are omitted, while
payments on it are included. Historical observations may predate the curve.

For notional N, fixed rate K, period year fraction tau and resolved indices Is/Ie:

| Type | Fixed amount | Inflation amount |
| --- | --- | --- |
| ZeroCoupon | N ((1 + K)^tau - 1) | N (Ie / Is - 1) |
| YearOnYear | N K tau | N (Ie / Is - 1) |

Zero-coupon requires a single-period schedule (`Frequency.Once`) and K > -1.
Use annual periods for a conventional year-on-year contract. On stubs or other
frequencies the API uses the actual consecutive boundary ratio, without
annualizing it or multiplying that ratio by tau; the fixed amount still uses tau.
There is no principal exchange, spread, floor, seasonality calibration or
stochastic convexity adjustment. Forecast index ratios are deterministic ratios
of projected levels, not expectations of random ratios. In particular a future
random denominator is not convexity-adjusted.

`CashFlows` exposes payment dates, resolved levels, both amounts and nominal
discount factors. All amounts and leg PVs include notional and are unsigned with
respect to direction (deflation can make inflation amounts negative).
`FixedLegPresentValue`, `InflationLegPresentValue` and `Npv` reconcile as inflation
minus fixed for `Payer`, the opposite for `Receiver`. `ParRate` is the annual
compound break-even rate for zero-coupon and inflation PV divided by the remaining
fixed annuity for year-on-year. It throws for an expired contract; expired NPV is zero.

## Reproducible example and independent checks

```
dotnet run --project samples/InflationSwaps -c Release
dotnet test InFine.QuantFinance.Market.Tests -c Release
```

The example values contracts on 1 January 2024, ending 1 January 2026, with a
three-month flat observation lag, N=1,000,000, K=2.5%, 30E/360 accrual and a 4%
continuously compounded Actual/365 Fixed nominal curve. October 2023 is published
at 200; forecasts for October 2024 and 2025 are 206 and 214. Publication is on the
15th of the following month.

An independent calculation uses D1=exp(-0.04*366/365), D2=exp(-0.04*731/365):

- Zero-coupon fixed PV = 1,000,000 * (0.05 + 0.000625) * D2;
  inflation PV = 70,000 * D2.
- Year-on-year fixed PV = 25,000 * (D1 + D2);
  inflation PV = 30,000 * D1 + 1,000,000 * (8/206) * D2.

`InflationSwapTests` implements these oracles without invoking the production
schedule, day counter or pricer for expected values. Absolute tolerances are
1e-8 currency units at one-million notional and 1e-10 for levels/rates. Tests also
cover publication before/on/after, missing history, future-history contamination,
projection-date mismatch, zero-weight interpolation, leap/non-leap month ends,
lag clipping, a partly published interpolated observation, adjusted payments,
seasoned/expired contracts, direction reversal, par rates and constant index,
positive inflation and deflation paths. No external-library parity is claimed.
