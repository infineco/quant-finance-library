# Pricing an arithmetic Asian after fixing has started

Run this standalone .NET 8 example from the repository root.

```sh
dotnet run -c Release --project samples/SeasonedAsian
```

The previous fixing was 90 and today's published fixing is 110. Both are known on every path.
Two equally likely scenarios supply the remaining observations at pillars 1 and 3. Pillar 2 is
a simulation date only. The averages are (200 + 100 + 110) / 4 = 102.5 and
(200 + 95 + 85) / 4 = 95. At a fixed strike of 100 the mean payoffs are 1.25 for the call
and 2.50 for the put. Discounting six months at 4% gives

```text
Call 1.225248, put 2.450497
```

## API and fixing convention

Use `InFine.QuantFinance.Payoffs.Equity.SeasonedAsianMath.PathPayoff(path, futureFixings,
historicalSum, historicalCount, strike, sign)` for the undiscounted payoff on one path.
Use +1 for a call and -1 for a put.

- Pass the sum of observed spots and their count, including today's fixing once if already
  published. The initial spot at index zero is never sampled. If today's fixing is pending,
  model it at a later positive pillar or wait for publication. There is no intraday fixing model.
- List only remaining fixings as strictly increasing positive indices into the simulated path.
  Spots and the historical sum must be finite and non-negative. With no history pass zero for
  both fields. The combined count must be between 1 and `int.MaxValue`.
- For a fully fixed contract pass empty arrays for the path and future fixings. The payoff is
  known, even when payment is still in the future.

For a historical sum H over h observations and m future fixings the average is
`(H + sum of future fixing spots) / (h + m)`. The payoff is `max(sign * (average - strike), 0)`.
Direct averaging also works when the equivalent future strike `((h + m) * strike - H) / m`
is zero or negative, and avoids division by m when all fixings are known.

## Monte Carlo pricing

Use `SeasonedAsianOption<Discounting, Spot, Premium>(underlying, discounting, schedule,
premium, futureFixings, historicalSum, historicalCount, maturity, strike, sign)`.
Simulate only the remaining spot path. The constructor snapshots the fixing indices and
checks them against the payment pillar `maturity` on the schedule. Supply valid spot values
at those indices. The kernel trusts the simulation inputs and reads no spot for a fully
fixed contract. `Simulate(simFrom, simTo)` writes each payoff multiplied by its payment
discount factor into `premium` over the half-open path range. Average those premiums to price.

These APIs support plain fixed-strike arithmetic pricing only. The arithmetic sum cannot
recover the historical product needed for a matching geometric control. The existing
geometric control recipe, dual paths and adjoint Greeks have no history input. Passing
only the remaining fixings to them would price a different contract. Use the original
`AsianOption` and `AsianMath` for unseasoned geometric or average-strike options.

Run the dedicated tests with `dotnet test InFine.QuantFinance.Payoffs.Tests -c Release --filter FullyQualifiedName~SeasonedAsian`.
The kernel checks require the x64 Hybridizer runtime. They compare 256 seeded paths against
the host calculation with a 1e-12 absolute tolerance for spot storage in log space.
