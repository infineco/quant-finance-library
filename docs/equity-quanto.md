# Fixed-conversion equity quanto (#43)

`InFine.QuantFinance.Volatility.EquityQuanto` prices a foreign equity forward or
European call/put with a fixed conversion into a domestic settlement currency.
It reuses the #42 `FxPair` / `FxCurrency` conventions and the existing Black-76
engine. This is a host API, not a new simulation or GPU engine.

## Units, quotation and model

An `FxPair(base, quote)` denotes quote currency units per base currency unit.
`settlementCurrency` identifies domestic within that pair; the other currency is
the equity's foreign currency. `domesticCurve` always discounts the settlement
currency and `foreignCurve` always describes the equity currency, even when the
pair is inverted. Both curves must have the same reference date.

Equity spot and strike are foreign currency units per share. `conversionRate` is
strictly positive **domestic units per foreign unit**, irrespective of pair
orientation. It is a contractual fixed rate, not today's FX spot. The forward
pays `conversionRate * (S(T) - K)` domestically; call and put pay the positive
part with the appropriate sign. Prices are per share, at expiry (no delivery
lag). Multiply price and all sensitivities by the position size.

Maturity is a non-negative common model time in years. Supply curve times on the
same annual clock; this API does not convert dates across different day counts.
Dividend yield `q` is continuously compounded, and equity/FX volatilities
`sigmaS`, `sigmaX` are annual decimal values (0.20 means 20%). Correlation `rho`
is the instantaneous correlation of equity log returns with log returns of the
**supplied pair**. Both volatilities must be finite and non-negative; correlation
must be finite in [-1, 1]. Negative dividend yields and rates are allowed.

Let `a = +1` when domestic is Quote and `a = -1` when domestic is Base. With
foreign discount factor `Pf(T)` and domestic discount factor `Pd(T)`:

```
g = exp(-(q + a*rho*sigmaS*sigmaX)*T) / Pf(T)
Fq = S0*g
ForwardPV = conversionRate * Pd(T) * (Fq-K)
OptionPV = conversionRate * Black76(type, Fq, K, Pd(T), T, sigmaS)
```

Under the domestic measure, for `X = domestic/foreign`, the equity drift is
`rf(t)-q-rhoSX*sigmaS*sigmaX`, and FX drift is `rd(t)-rf(t)`. Thus positive
correlation to domestic/foreign FX reduces the quanto forward. Reverse the pair,
swap Base/Quote settlement selection and negate `rho`; keep curves, fixed
conversion and non-negative FX volatility unchanged. Prices remain identical.
FX spot is intentionally absent: settlement does not use stochastic conversion.

## Results and sensitivities

`AdjustedForward(T)` returns `Fq` in foreign equity units. `Forward(K,T)` and
`Option(type,K,T)` return `EquityQuantoResult` with domestic PV and:

- `EquityDelta`: derivative with respect to the foreign equity spot.
- `FxVolatilitySensitivity`: derivative per **1.0** of supplied FX volatility.
- `CorrelationSensitivity`: derivative per **1.0** of supplied correlation.

Hold all other constructor inputs and curves fixed. If `D` is equity delta, the
last two sensitivities are `-a*rho*sigmaS*T*S0*D` and
`-a*sigmaS*sigmaX*T*S0*D`. Multiply by 0.01 for a one percentage point change.
The correlation sensitivity changes sign when quotation is reversed. At expiry
and at zero equity volatility, prices use intrinsic values and the Black-76
half-delta convention at the payoff kink; derivatives there are conventions,
not two-sided mathematical derivatives. Zero spot and zero strike are supported.
Curves must supply positive finite discount factors. Unrepresentable growth and
forward inputs are rejected; extreme parameters are not a calibrated model.

Assumptions: deterministic curves, constant volatilities/correlation/dividend
yield, lognormal equity and FX, European exercise, simultaneous expiry/payment.
No discrete dividends, stochastic rates, FX smile dynamics, early exercise or
separate delivery lag. This API does not calibrate these inputs.

## Reproducible example

```
dotnet run --project samples/EquityQuanto -c Release
```

The example uses USD equity, EUR settlement, USD/EUR FX quotation, `S0=100`,
`K=105`, `T=1.5`, `rd=.04`, `rf=.025`, `q=.01`, `sigmaS=.23`, `sigmaX=.14`,
`rho=.45`, and fixed conversion 1.12 EUR/USD. Expected values:

| Quantity | Value |
| --- | ---: |
| Adjusted forward (USD) | 100.07652926871305 |
| Forward PV (EUR) | -5.1931601308900985 |
| Call PV (EUR) | 9.69208413560435 |
| Put PV (EUR) | 14.885244266494455 |

Generate the independent fixture without calling the library or FinancePy:

```python
import math
s, k, t, rd, rf, q, vs, vx, rho, c = 100, 105, 1.5, .04, .025, .01, .23, .14, .45, 1.12
f = s * math.exp((rf-q-rho*vs*vx)*t)
d1 = (math.log(f/k) + .5*vs*vs*t) / (vs*math.sqrt(t))
d2 = d1 - vs*math.sqrt(t)
n = lambda x: .5*math.erfc(-x/math.sqrt(2))
df = math.exp(-rd*t)
print(f, c*df*(f*n(d1)-k*n(d2)), c*df*(k*n(-d2)-f*n(-d1)), c*df*(f-k))
```

## Automated validation

```
dotnet test InFine.QuantFinance.Volatility.Tests -c Release
dotnet test InFine.QuantFinance.Market.Tests -c Release
dotnet test InFine.QuantFinance.ClosedForm.Tests -c Release
```

`EquityQuantoTests` uses absolute tolerance 2e-11 for the independent erfc fixture,
parity, quotation reversal and deterministic/zero-correlation/zero-FX-volatility
limits. It verifies all three sensitivities on calls, puts and forwards in both
quotation directions by central differences (step 1e-5, absolute tolerance
2e-8), away from kinks and parameter boundaries. Non-flat discount-curve tests
verify that the two curves retain their distinct roles.

The Monte Carlo uses 400,000 exact terminal bivariate GBM draws, Box-Muller
normals and `System.Random(43042)`, under the domestic money-market numeraire.
It checks call, put and forward expectations plus the dividend-adjusted domestic
tradable `X*S`, with tolerance **5 estimated standard errors** for each statistic
(sample variance with N-1 denominator). X starts at 1.09; fixed conversion remains
1.12. This additionally checks the cross-covariance/drift sign. There is no time
discretization error, no fitted tolerance and no use of pricing code to generate
paths. The seeded stream is reproducible on the tested .NET 8 runtime.
