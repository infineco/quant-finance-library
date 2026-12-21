# Single-name CDS and survival calibration

Ticket #46 introduces host-side credit objects in `InFine.QuantFinance.Market`.
Spreads, coupons, recovery and upfront fractions use decimal units: 100 bp is
`0.01`. Notional and PVs use the caller's currency. There is no currency conversion.

## API and conventions

- `SurvivalCurve(referenceDate, maturities, hazards)` copies its inputs. Hazards
  are non-negative annual intensities on Actual/365 Fixed time. Survival is
  `exp(-integral(hazard dt))`, starts at one, never increases and stays in [0,1].
  Knots must increase strictly after reference. Each hazard applies through its
  maturity; the last hazard extrapolates indefinitely. Negative times fail.
- `CreditDefaultSwap(stepInDate, settlementDate, maturity, coupon, ...)` creates
  quarterly unadjusted March/June/September/December 20th accrual boundaries,
  starting on the last such date on or before step-in. Maturity must be a quarterly
  20th; it is not silently rounded. Accrual periods are half-open [start,end), with
  no additional terminal day. Protection covers [step-in,maturity). Step-in is
  explicit, normally trade date plus one calendar day; it is never auto-rolled.
- Premium payments roll Following on a weekends-only calendar by default.
  Supply another `IHolidayCalendar` and payment roll if needed. Accrual boundaries
  remain unadjusted, and payments before accrual end are rejected. Survival for a
  scheduled coupon is measured at accrual end, not the rolled payment date.
- Premium day count defaults to Actual/360; Actual/365 Fixed is also supported.
  Other day counts are rejected because accrual within a day must be linear.
  Recovery is deterministic, defaults to 40%, and must be in [0,1). The
  protection payment is `(1-recovery)*notional`, settled immediately on default.
- `Value(survival, discount, upfrontFraction)` uses curves with the same reference
  date on/before step-in. Discounting follows the supplied curve's own day count.
  Between calendar dates, discount factors are interpolated log-linearly. Three-point
  Gaussian quadrature integrates daily default density; date knots in the hazard
  curve are therefore always split exactly. This is exact to numerical precision
  for the moderate flat rates and hazards in the fixtures, not a universal error bound.
- Scheduled premiums and accrued-on-default premiums are paid by the buyer.
  Accrual-on-default defaults to enabled and accrues from the current period start
  to default, including accrual before step-in. `AccrualOnDefault` in the result
  is the signed subset already included in `PremiumLeg`, not an extra NPV component.
- `AccruedPremium` is the signed **rebate PV**: the buyer receives coupon times
  accrual from the previous quarterly date to step-in at cash settlement.
  Settlement is explicit, must be on/after step-in and before maturity, and is
  not auto-rolled (call `calendar.Advance(tradeDate, 3)` for T+3 business days).
  Rebate and upfront are unconditional settlement cash flows. Defaults before
  step-in produce no protection payment; survival probabilities remain measured
  from the reference date, without conditioning on survival to step-in.
- Positive upfront fraction means the buyer pays at settlement. All reported legs
  are reference-date PVs. `DirtyNpv = PremiumLeg + ProtectionLeg + Upfront`;
  `Npv = DirtyNpv + AccruedPremium`. Seller cash flows reverse every sign.
  `RiskyAnnuity` is per unit notional and coupon, net of the accrued rebate.
  `ParSpread = protection / clean risky annuity`, independent of side, notional
  and upfront. A non-positive clean risky annuity fails explicitly. The fair
  upfront fraction is the zero-upfront clean NPV divided by notional and the
  settlement discount factor (for the buyer).

## Bootstrap and quote risk

`CdsQuoteCurve(discount, quotes)` retains each immutable, fully dated contract
and its clean par spread. Quotes must have distinct, increasing maturities.
`Bootstrap()` fits one non-negative hazard per maturity by bisection. The
spread residual tolerance is 1e-12 decimal (1e-8 bp), stricter than the acceptance
criterion of 0.01 bp. The search caps hazards at 100/year. Negative spreads,
invalid maturity ordering and non-finite inputs fail. An infeasible calibration
or non-positive clean annuity names the failing maturity; negative hazard
segments are never silently accepted or clamped.

`QuoteCs01(trade, bucket: null, bump: 0.0001)` rebuilds all hazards with parallel
up/down quote shifts and returns `(PV(up)-PV(down))*1bp/(2*bump)`, in currency
per +1 bp. A zero-based bucket shifts just that quote. Dates, payment schedules,
recovery, day count, accrual-on-default and settlement remain those of the
original calibration instruments in every scenario. Quotes at zero can make a
central negative bump infeasible; the method fails explicitly. There is no
implicit one-sided fallback. Bucket sums need only approximately equal parallel
CS01 at finite bump sizes.

Discount factors are **held fixed** for quote CS01. This is neither a hazard
shift nor interest-rate DV01. To evaluate rate risk, change the discount curve;
state whether survival is frozen or rebuilt to unchanged credit quotes.

## Reproduction and independent checks

```sh
dotnet run --project samples/SingleNameCds -c Release
python3 tools/CdsReference/reference.py
dotnet test InFine.QuantFinance.Market.Tests -c Release
```

The sample and independent Python standard-library script use reference date
2024-02-27, step-in 2024-02-28, settlement 2024-03-04, a 3.5% flat discount
curve, and clean quotes of 100/130/160 bp at 2025-03-20, 2027-06-20 and
2030-12-20. The second quote uses Actual/365 Fixed and the third disables
accrual-on-default, deliberately testing preservation of conventions during risk
rebuilds. The trade has maturity 2029-09-20, coupon 100 bp, notional 1,000,000,
Actual/360 and accrual-on-default enabled.

Expected clean NPV: 25409.777144; parallel quote CS01: 465.196005.
Bucket CS01: -1.102416, 92.076599, 374.221762.
The Python reference uses exact exponential and first-moment integrals split at
coupon dates and hazard knots, plus its own bisection. It does not call the C#
implementation or use daily quadrature. Its printed results are embedded in tests;
this is an independently implemented mathematical reference, not vendor data.

Tests require dated leg PVs within 0.00002 currency, CS01 within 0.00003
currency/bp and analytic constant-hazard legs within 1e-13 per unit notional.
They also cover zero hazard, both protection sides, upfront reconciliation,
leap-day accrual, weekend rolls, survival monotonicity and extrapolation,
infeasible maturities and invalid inputs. Calibration repricing is explicitly
checked within 0.01 bp; independent hazard checks use 5e-11/year. Half-sized
CS01 bumps must agree within 0.002 currency/bp.

## Scope and limitations

This is a deterministic reduced-form single-name model, not an ISDA standard
model implementation or certification. It does not include stochastic recovery,
default settlement lags, counterparty risk, distressed upfront calibration,
full historical CDS convention variants, or the extra maturity-day convention.
The explicit conventions above must match the quotes being calibrated.
FinancePy/QuantLib and live market data are not required or claimed as validation.
