# Callable and puttable fixed-rate bonds

`InFine.QuantFinance.ClosedForm.CallableFixedRateBond` combines the existing
`Market.FixedRateBond` schedule and conventions with the reusable
`HullWhiteTree` from ticket #44. It does not implement a second rates engine.
The ClosedForm assembly references Market to consume its date-based contracts;
Market remains independent of ClosedForm and Hybridizer.

## API and conventions

Construct a product from a `FixedRateBond` and a strictly increasing sequence
of `BondExercise(Date, Price, Type, PriceType)`. `Type` is issuer `Call` or
investor `Put`; `PriceType` is `Clean` (default) or `Dirty`. Prices, including
exercise prices and redemption, are per 100 face. The schedule is copied.

`Price(curve, meanReversion, volatility, maxTimeStep = 0.05, settlement = null)`
returns `DirtyPrice`, `CleanPrice` and currency `Npv`. Mean reversion and
volatility are finite, non-negative Hull–White parameters; zero is supported.
The time convention is the curve's day counter. `maxTimeStep` is the maximum
interval in those years, not a count of steps. Every remaining payment,
settlement and active exercise date is included exactly in the lattice.
Distinct dates that collapse or reverse under the curve day counter are
rejected, rather than silently moved to another grid point.

Settlement defaults to the bond's calendar and business-day lag from the
curve reference date. It must be on or after both valuation and issue, and
strictly before the final adjusted payment date. Values are computed at the
curve reference date, then divided by `P(settlement)` for settlement quotes.
`Npv = DirtyPrice * P(settlement) * Notional / 100`. This values only the
buyer's entitled flows and rights from settlement onward; it does not model
exercise by a previous owner before settlement. Rights strictly before
settlement are expired and ignored. A right on settlement remains live.

Coupons accrue on the underlying unadjusted dates and pay on its adjusted
payment dates. A coupon on settlement belongs to the seller. On a later date
shared by coupon and exercise, the investor receives that coupon first, then
the issuer/holder exercises against the **ex-coupon continuation value**.
In backward induction this means applying the minimum/maximum before adding
the coupon. A clean strike adds `Bond.AccruedInterest(exerciseDate)`; a dirty
strike is used as supplied. Exercise terminates all subsequent coupons and
replaces redemption with the strike. Without exercise, the bond's contractual
redemption is paid with the final coupon.

Exercise dates are contractual exact dates: they are not automatically rolled.
Dates before issue or on/after final payment are invalid. Unsorted dates,
duplicate dates (including simultaneous call and put rights), undefined enums,
negative or non-finite prices are rejected, even for expired entries. Mixed
call/put schedules on different dates are supported. Notice periods, exercise
payment delays and continuous American exercise are outside this API.
Active exercise on ex-coupon bonds is explicitly unsupported: detached coupon
ownership needs a separate contract. Empty/expired schedules on those bonds
still reproduce the straight bond, including its excluded coupon.

## Reproduction and independent references

From the repository root:

```sh
python3 samples/CallableBond/reference.py
dotnet run --project samples/CallableBond -c Release
dotnet test InFine.QuantFinance.ClosedForm.Tests -c Release --filter FullyQualifiedName~CallableBondTests
```

The Python reference uses only `datetime` and `math`. It evaluates the
continuous-time Gaussian bond-option formula with `erf`; it does not call
library code or reproduce the lattice algorithm. For exercise at t, final
payment T, and asset amount F, the option standard deviation is
`sigma * (1-exp(-a*(T-t)))/a * sqrt((1-exp(-2*a*t))/(2*a))`.
The call is `F P(T) N(d1) - K P(t) N(d2)`; put follows from parity.
Callable = straight minus call; puttable = straight plus put.

Both references use valuation/settlement 2025-01-15, maturity 2030-01-15,
unadjusted annual dates, Actual/365 Fixed curve time, a flat continuous 4%
curve, mean reversion 3%, volatility 1%, face/redemption 100 and no notice lag.
The zero-coupon case exercises on 2027-01-15 at 90. The 5% coupon case exercises
on 2029-01-15 at 100 **after** its coupon; the option's remaining asset is
105 units of the final zero coupon. Earlier coupons remain unconditional.

Independent values per 100:

| Contract | Straight | Callable | Puttable |
|---|---:|---:|---:|
| Zero coupon | 81.864103407604 | 81.085659539099 | 83.858915043302 |
| 5% annual coupon | 104.071691731576 | 102.991410966690 | 104.399704764712 |

Observed Release convergence (same conventions; multi-call adds calls at par
on years 1, 2, 3 and 4 for the 5% bond):

| Max step | Zero callable | Coupon callable | Coupon puttable | Multi-call |
|---:|---:|---:|---:|---:|
| 0.2500 | 81.064928219 | 102.995576630 | 104.395539102 | 100.290761845 |
| 0.1000 | 81.098269848 | 102.988752555 | 104.402363177 | 100.302373458 |
| 0.0500 | 81.080946913 | 102.991669252 | 104.399446479 | 100.310402700 |
| 0.0250 | 81.088272479 | 102.991989973 | 104.399125758 | 100.315419435 |
| 0.0125 | 81.086236123 | 102.991382891 | 104.399732840 | 100.311051132 |

Convergence oscillates with the strike location; monotonic refinement is not
assumed. Automated absolute tolerances are 0.005 per 100 for the zero-coupon
reference at 0.025, and 0.001 for coupon call/put at 0.0125. Deterministic
scalar cash-flow recursion (including mixed rights) uses 1e-8; straight-bond
and clean/dirty identities use 1e-9, with 1e-5 for million-face NPV rounding.
Tests also cover a seasoned bond, expired and settlement-date rights, deep
exercise, non-par redemption, irregular/rolled coupons, zero mean reversion,
near-zero volatility, call/straight/put bounds and invalid inputs.
The multi-call table is a refinement diagnostic, not an independently
certified Bermudan benchmark. No live market-data calibration is implied.
