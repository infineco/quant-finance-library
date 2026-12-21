# FX forwards, vanilla options and delta-quoted smiles

The shared types in `InFine.QuantFinance.Market/FxConventions.cs` are the dependency
boundary for other FX products (including ticket #43). `FxPair("EUR", "USD")`
means USD per EUR: base is foreign, quote is domestic. The first standalone
commit of #42 introduces these conventions without depending on the option code.

## Market and dates

`FxMarket` accepts a pair, positive spot quote, spot settlement date, domestic
curve and foreign curve. Curves must have the same reference date. With discount
factors D and Q for domestic and foreign, respectively:

```
S_cash = S_spot * D(spotDate) / Q(spotDate)
F(T) = S_cash * Q(T) / D(T)
forward points = F(T) - S_spot
PV_quote = N_base * D(T) * (F(T) - K)
```

Points are absolute quote-currency units; multiply by the pair's pip scale only
at the presentation boundary. `ForwardValue` is long base, short quote; negative
notionals reverse direction. Base notional is the foreign amount. Quote notional
is the fixed strike leg, so `N_base = N_quote / K`, for forwards and options.
`FxCurrency.Base` and `.Quote` always refer to the current pair orientation.

`FxDateConventions` uses a caller-supplied calendar, spot lag (default two business
days) and delivery roll (default Modified Following). Supply a joint calendar
when both currencies must be open. It does not infer a calendar from a currency
code. Zero lag preserves the trade date; positive lag counts business days after
it. `DeliveryDate` rolls an explicit unadjusted date; `SpotDate(expiry)` can be used
when the settlement convention is an expiry-plus-lag rule. Explicit dates passed
to the pricer are not silently rolled.

## Vanilla price and currency conversion

`FxVanilla` in `InFine.QuantFinance.Volatility` composes market objects and the
existing closed-form normal distribution without introducing a Market dependency
on kernel code. It takes expiry and delivery separately. Expiry time is Actual/365
Fixed by default (an explicit `IDayCounter` can override it); discount factors and
forward use delivery. Require valuation <= expiry <= delivery and spot <= delivery.
For w = volatility * sqrt(expiry time), d1 = ln(F/K)/w + w/2 and d2 = d1 - w:

```
PV_quote / N_base = D(delivery) * phi * [F Phi(phi*d1) - K Phi(phi*d2)]
```

Here phi is +1 for calls and -1 for puts. Volatility is a decimal annualized
lognormal standard deviation. At w < 1e-14 the discounted intrinsic limit is used;
at exactly ATM the limiting delta is one half (with the appropriate scale/sign).
Premium values are present values at valuation, not cash amounts at a deferred
premium payment date. Base-currency PV equals quote-currency PV / S_cash, **not**
PV / the future-settling quoted spot. To invert a trade, swap the curves and pair,
invert spot and strike, exchange call/put, and multiply the base notional by K.
The inverted domestic PV then equals the original base-currency PV.

## Delta conventions and strike inversion

All deltas are signed and per base unit, with volatility and curves fixed.
Forward delta is normalized (undiscounted); quoted-spot delta includes
A = D(delivery) * F / S_spot. Premium adjustment accounts for premium funded in
base currency:

| Convention | Delta |
| --- | --- |
| Forward | phi * Phi(phi*d1) |
| Spot | A * phi * Phi(phi*d1) |
| PremiumAdjustedForward | phi * K/F * Phi(phi*d2) |
| PremiumAdjustedSpot | A * phi * K/F * Phi(phi*d2) |

The spot premium adjustment is equivalently unadjusted delta minus PV_quote /
S_spot per base unit. This is a quote sensitivity; PV currency conversion uses
S_cash as described above.

`StrikeFromDelta` uses a normal quantile for unadjusted conventions. Adjusted put
delta is monotone. Adjusted call delta is not: the solver locates its maximum and
selects the **larger-strike root**, on the descending branch. It does not promise
K >= F for every attainable target. Wrong signs, zero time/volatility, targets
above the call maximum, and unrepresentable strikes raise `ArgumentException`
(or its `ArgumentOutOfRangeException` subtype). Adjusted inversion searches
log(K/F) within ±min(600, max(40, 12w+w²)); targets outside that numerical range
are rejected. Round-trip error is checked against 1e-10 absolute delta.
`AtmStrike` supports forward ATM and delta-neutral straddles: F*exp(+w²/2)
without premium adjustment, F*exp(-w²/2) with adjustment.

## Smile calibration

`FxSmile.Calibrate` consumes ATM volatility, a 25-delta `FxWingQuote` and a
10-delta `FxWingQuote`, plus explicit ATM/delta conventions. Risk reversal is
call volatility minus put volatility. Market strangle is a **volatility spread
over ATM**, not the arithmetic butterfly of the smile's wing volatilities.

For each input market-strangle volatility ATM+spread, compute the two market
strikes using that common volatility and the chosen delta convention, then price
both legs at that volatility. These fixed-strike strangle premiums are the two
calibration targets. At each iteration the two unknown wing mean volatilities
produce put/call vols mean ∓ RR/2 and their delta strikes. The resulting five-node
smile interpolates volatility linearly in log strike and extrapolates flat. A
damped two-variable Newton solve matches both fixed-strike market-strangle
premiums. ATM and RR are imposed directly. The calibrated smile strikes must be
distinct, and each put/call wing must bracket ATM.

`Errors` reports each RR residual in volatility units and each strangle residual
in domestic PV per base unit; `Iterations` reports accepted solver steps.
Default strangle tolerance is 1e-10. Nonconvergence throws with both PV residuals;
invalid quote/convention combinations throw rather than returning a partial smile.
This is one-expiry interpolation, not a global surface or an arbitrage-free
parameterization. No cross-expiry interpolation, premium payment lag, currency
basis calibration, or extrapolation arbitrage guarantees are provided. Extreme
floating-point inputs may be outside the numerical strike range.

## Reproduction and validation

From the repository root:

```sh
dotnet run --project samples/FxSmile -c Release
dotnet test InFine.QuantFinance.Volatility.Tests -c Release
dotnet test InFine.QuantFinance.Market.Tests -c Release
```

`FxTests` includes an independent Simpson integral of the lognormal payoff
(20,000 subintervals, split at the payoff kink, normal tails truncated at 12
standard deviations). Prices agree within 1e-10 per base unit. It checks analytic
forward points including spot lag, zero fair-forward PV, parity, strike-leg
notionals, present-value currency conversion and transformed inverse-pair trades.
Delta tests use finite spot bumps (1e-9 tolerance), round-trip all four conventions
for both sides (1e-12), and verify the adjusted-call root branch and infeasible
targets. Calendar tests cross the TARGET Easter closure; expiry and delivery are
distinct, and near-zero volatility is exercised.

Synthetic-smile tests start from five explicit node volatilities, generate the
market-strangle quotes using independent payoff integration, and recover the
nodes within 2e-8 volatility. All four delta conventions are tested. Reported RR
errors must be <=1e-12; strangle PV errors <=1e-10. A deliberately insufficient
iteration budget verifies explicit calibration failure reporting. The example
prints dates, forward, zero forward PV, calibrated nodes, a EUR 1m call premium,
and both calibration residuals. No external market data or FinancePy installation
is required. Numerical comparisons are model validation, not live-market fitting.
