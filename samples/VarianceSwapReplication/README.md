# Replicating an uncapped variance swap

Run this standalone .NET 8 sample from the repository root.

```sh
dotnet run -c Release --project samples/VarianceSwapReplication
```

The example uses a synthetic index at 100, a flat 4% funding curve and a 1.5% continuous dividend yield.
The curves and surface share an Actual/365 Fixed clock. The flat smile has 20% volatility. The one-year raw
SVI slice has `(a, b, rho, m, sigma) = (0.032, 0.04, -0.45, 0, 0.2)` and the same ATM volatility.

## Reading the strip

`VarianceSwapReplication.Replicate(surface, maturity, discountFactor, strikes)` in
`InFine.QuantFinance.Volatility` estimates the fair **annualised variance** for continuous monitoring
from today to expiry. A 20% volatility corresponds to 0.04 in variance units.

For positive continuous paths with deterministic rates and proportional dividends, the expected
annualised variance is `-2 E[log(S_T / F)] / T`. Expanding the log payoff about the forward removes the
linear term in expectation. Its second derivative gives the static option weights.

- Supply the year fraction `T` on the surface clock and the discount factor `D` to the common payment date
  at expiry. The surface supplies `F = Forwards.Forward(T)`, here `100 exp((0.04 - 0.015) T)`.
- Supply strictly increasing positive finite strikes with at least one strictly below and one strictly
  above F. Invalid or one-sided grids throw an argument exception. The routine inserts F if missing.
  It calls `VolatilitySurface.Price` for puts below F and calls above F. The single call at F covers
  both adjacent half-intervals because the put has the same price there.
- The trapezoid rule operates in strike space even when the nodes are equally spaced in log strike.
  Each option has width `w` equal to half the sum of the neighbouring intervals, counting only the
  available interval at each endpoint. Its quantity is `2 w / (T K²)` per unit of variance notional.
  Its contribution is `Quantity * Price / D`. Summing the contributions gives `FairVariance`.
  The strip PV is therefore `D * FairVariance`. Pathwise hedging also requires dynamic trading.

## Convergence and limits

The sample assumes liquid European prices throughout the modelled grid. It prints the actual cutoffs,
maximum log gap, number of options and variance, followed by the three options closest to the SVI forward.

```text
Smile    T    Lower    Upper    Max gap   Legs     Variance
Flat   0.5    78.86   130.02  0.0019531    257  0.039097464
Flat   0.5    37.25   275.25  0.0156250    129  0.040083011
Flat   0.5    37.25   275.25  0.0019531   1025  0.040001297
SVI    1.0    13.88   757.61  0.0019531   2049  0.043981270
SVI    1.0    13.88   757.61  0.0009766   4097  0.043980772
```

No tails are extrapolated beyond `LowerStrike` and `UpperStrike`. Compare the first and third rows to see
wing truncation at fixed spacing, then the second and third for spacing error at fixed cutoffs.
The final flat error is about 1.3e-6 absolute against a 1e-5 budget. The SVI refinement changes the result
by 5.0e-7. Independent integration of the log payoff against `ArbitrageChecks.RiskNeutralDensity` gives
0.043980611 (3e-7 absolute test budget for the fine strip). `MaxLogGap` alone cannot bound tail loss.
Check both wings and spacing for each surface. The routine assumes an arbitrage-free smile and does
not correct for jumps, transaction costs or illiquid quotes.

## Discrete monitoring and caps

The existing Monte Carlo contract uses `VarianceSwapMath.RealisedVariance` on each path. It multiplies
the sum of squared log returns by `AF / n`, without demeaning. Use `AF = n / T` for equally spaced
observations over T years. A positive cap limits realised variance to `cap² * strike` before subtracting
the strike. The example uses one year and a 0.04 strike.

| Observations | AF | Cap | Realised variance | Undiscounted payoff |
|---|---:|---:|---:|---:|
| 100 → 100 | 1 | off | 0 | -0.04 |
| 100 → 130 → 100 | 2 | off | 0.137670 | 0.097670 |
| 100 → 130 → 100 | 2 | 1.5 | 0.09 | 0.05 |

The [coherence test](../../InFine.QuantFinance.Coherence.Tests/Test_VarianceSwapReplication.cs) also
simulates 16,384 one-year GBM paths with 252 steps, seed 37, 6% funding, 1% yield and 20% volatility.
For log drift `m = r - q - sigma²/2`, discrete monitoring adds `m² / 252` to expected uncapped variance.
The comparison allows that bias (3.57e-6), three analytic standard errors and 3e-7 for strip quadrature.
A cap changes the expectation and needs separate pricing.
