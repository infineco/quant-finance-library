# European digitals

Run the example with .NET 8 from the repository root. It uses only the CPU.

```sh
dotnet run -c Release --project samples/EuropeanDigitals
```

With spot 100, strike 105, 0.75 years to expiry, a risk-free rate of -1%, a dividend yield
of 2%, volatility of 25% and a cash payout of 10, the expected output is

```text
Call: cash = 3.33354924, asset = 40.63957705, replicated vanilla = 5.63731004
Put: cash = 6.74173272, asset = 57.87161691, replicated vanilla = 12.91657660
```

## API and settlement

In `InFine.QuantFinance.ClosedForm`, use

- `EuropeanDigital.CashOrNothing(type, spot, strike, maturity, rate, dividendYield, volatility, payout)`
  for a fixed cash amount paid at expiry.
- `EuropeanDigital.AssetOrNothing(type, spot, strike, maturity, rate, dividendYield, volatility)`
  for delivery of one unit of the underlying at expiry.

Both return present values. A call pays when the terminal spot exceeds the strike and a put
when it falls below. At expiry compare the spot directly. With zero volatility compare
the forward `F = spot * exp((rate - dividendYield) * maturity)` with the strike.
An exact tie in either case gives each side half the cash or half a unit of the asset.
There is no tolerance band. A zero spot stays zero. At zero strike a positive spot always
qualifies for the call. If both are zero, cash is split and the asset is worthless.

Pass `OptionType.Call` or `OptionType.Put`. Use years for maturity and annual decimal values
for volatility and the two continuously compounded rates. All inputs must be finite.
Spot, strike, maturity, volatility and payout must be non-negative. Invalid inputs raise
`ArgumentOutOfRangeException`. The corresponding `EuropeanDigitalKernels` methods take
an integer sign (+1 for calls, -1 for puts) and assume validated inputs.

## Pricing and verification

For positive spot, strike, maturity and volatility, let `v = volatility * sqrt(maturity)`,
`d1 = log(F / strike) / v + v / 2` and `d2 = d1 - v`. With sign `s` and standard normal CDF
`Phi`, the prices under Black-Scholes-Merton are

- `cash = payout * exp(-rate * maturity) * Phi(s * d2)`
- `asset = spot * exp(-dividendYield * maturity) * Phi(s * d1)`

A vanilla call pays the asset less the strike when exercised. A put pays the reverse.
The example uses `s * (asset - strike * cash / payout)` with a positive payout.
This subtraction can lose precision for deep out-of-the-money options. Direct digital
prices use signed normal tails. As in the vanilla kernels, the forward, discount factors
and total volatility must be representable in double precision.

Run the CPU tests and the independent QuantLib comparison (after installing the
[parity tool requirements](../../tools/QuantLibParity/README.md)) with

```sh
dotnet test InFine.QuantFinance.ClosedForm.Tests -c Release --filter FullyQualifiedName~EuropeanDigitalTests
.venv/bin/python tools/QuantLibParity/run.py --area digitals
```

The QuantLib cases cover positive maturities and volatilities. The CPU tests check the
deterministic settlement convention directly, including the doubles adjacent to a tied forward.
