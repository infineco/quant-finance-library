# QuantLib parity tool

A re-runnable comparison of InFine.QuantFinance against QuantLib 1.44 (Python wheel). The C# harness computes the InFine
values by calling the public API; the Python scripts compute the same quantities with QuantLib, classify every difference
and fail when one is not explained. It is the referee for new numerical features: each one that has a QuantLib
equivalent adds its cases here (see [Adding a case](#adding-a-case)).

It is deliberately outside `QuantFinance.sln` (the main build stays fast) and is not shipped. CI runs it in
[`quantlib-parity.yml`](../../.github/workflows/quantlib-parity.yml) (manual, nightly, and on pull requests that touch the
compared projects); it is not a required check.

## Running it

```sh
python3 -m venv .venv && .venv/bin/pip install -r tools/QuantLibParity/requirements.txt
.venv/bin/python tools/QuantLibParity/run.py                  # every area, output in tools/QuantLibParity/out
.venv/bin/python tools/QuantLibParity/run.py --area market    # one area (repeatable)
```

Needs the .NET SDK pinned by `global.json` and Python 3.9+. Takes about a minute (the `pde` area is 45 s of it: `--area` skips it). Options: `--out DIR`, `--allowlist FILE`,
`--no-build` (reuse the last harness build), `--skip-ls`, `--force-ls` (see below), `--dotnet PATH`.

Outputs in `--out`: `summary.md` (totals per area and status, documented differences, one line per function),
`results.json` (every comparison: `area, item, case, infine, quantlib, abs_diff, rel_diff, raw_status, status, note,
allowlist_id`), and per area `<area>/infine.json` (+ `inputs.json` when the area generates its inputs). Nothing generated
is committed; `out/` is git-ignored.

Exit status: `0` pass; `1` the gate failed (see below); `2` infrastructure error (harness build or run failed).

**Longstaff-Schwartz and arm64.** The LSM module depends on `Hybridizer.Runtime.CUDAImports`, an AMD64-stamped assembly that
does not load in an arm64 process (Apple Silicon). On such a host the 3 Longstaff-Schwartz rows are reported as `skipped`
(they never fail the gate). On `ubuntu-latest` (x64) they run. To run them on an arm64 Mac, pass `--force-ls` together with
a `--dotnet` wrapper that runs the harness DLL in an x64 container (the build still uses the host `dotnet`).

## What it covers

The areas and their row counts are listed below (`run.py` prints the total). The first four areas reproduce the
original one-off study (679 rows; the extra `market` row is the third Act/Act ICMA coupon schedule, which that study
checked by hand but did not record); the others were added with the features they cover.

| Area | Compared with QuantLib | Rows |
|---|---|---:|
| `closedform` | Black-Scholes price and Greeks, Black-76, implied vols, Merton jumps (conditional blackFormula with 40-digit Poisson weights), Reiner-Rubinstein barriers, geometric Asians, lookbacks (incl. r = q), Margrabe, Stulz; normal CDF/PDF/inverse, bivariate normal (with an mpmath 40-digit arbiter) | 199 |
| `models` | Heston COS vs `AnalyticHestonEngine`/`COSHestonEngine`, Heston calibration, Hull-White (ZC options, caps/floors, Jamshidian swaptions, calibration), Monte Carlo payoffs (European, Asians including partially fixed arithmetic calls and puts, barriers, lookbacks, variance swap, baskets, rainbow, Heston Euler), Longstaff-Schwartz put vs finite-difference Bermudan | 200 |
| `market` | TARGET/NYSE/London/WeekendsOnly/US GovernmentBond/US SOFR/joint calendars 1990-2060, adjust/advance/business days between/`Period.AddTo`, IMM dates, 12 day counters (thousands of date pairs), schedules (stubs, EOM, first/next-to-last date, ThirdWednesday), compounding, `FlatForward`, deposit/FRA/swap/bond/zero-coupon/FRN on a flat curve, bootstrap (3 interpolations), interpolators, Act/Act ICMA coupons on irregular schedules | 231 |
| `overnight` | Compounded overnight coupons (`OvernightIndexedCoupon`) vs `ql.OvernightLeg` for `ql.Estr` and `ql.Sofr`: 120 seeded random coupons (lookback, lockout, observation shift, spread, past and forecast fixings, dates on and off the business-day grid), rate, amount and number of fixing days; plus the observation-shift-without-lookback quirk of QuantLib (allowlisted) | 365 |
| `ois` | OIS swaps vs `MakeOIS` / `OISRateHelper` / `OvernightIndexedSwap` (EUR €STR and SOFR): dates of 6636 swaps (tenors 1D-50Y, forward starts, weekend trade dates, end-of-month starts), 6000 random generic schedules (TARGET/SOFR/London, end-of-month rule), par rate, NPV, PV01, par spread and overnight-leg PV on a given curve (spot, forward-starting, seasoned with fixing history, lookback / observation shift), single-curve bootstrap from 23 quotes (overnight deposit, OIS 1W-50Y) in log-linear discount and linear zero, with off-pillar swaps priced on each library's curve | 67 |
| `multicurve` | Multi-curve bootstrap vs `SwapRateHelper(discountingCurve=EStr)` / `FraRateHelper` / `DepositRateHelper` / `IborIborBasisSwapRateHelper`: a 6M Euribor curve (deposit, FRAs 6x12 and 12x18, swaps 2Y-50Y, 19 quotes) and a 3M curve (deposit, 3M/6M basis swaps 1Y-50Y, 14 quotes) on a 23-quote €STR curve, for 3 trade dates (one with spot on the last business day of June, one of February) and 2 interpolations. Per bootstrap: pillar dates, discount factors at and between pillars, zero rates, simple forward Euribor, repricing, and dual-curve par rate / NPV / leg PV / annuity of off-pillar and forward-starting swaps and basis swaps priced with `DiscountingSwapEngine(estr)`, `MakeVanillaSwap` and `ql.IborLeg`. Also the helper pillar date of deposit, FRAs, swaps and basis swaps on every TARGET business day of 2025-2026 (plus forward-starting swaps) | 147 |
| `hwdual` | Hull-White on two curves (short rate on a discount curve, a Euribor-like forecast curve 30-36 bp above it, deterministic ratio of forecast to discount forward factors per period) vs `SwaptionHelper` / `CapHelper` and QuantLib's model engines: market prices of the `IndexSwaption` / `IndexCap` targets for 36 swaptions (expiries 1-10Y, tenors 2-10Y, strikes at the dual-curve forward and +-100 bp) and 6 caps (2-10Y) in three quote types, on the dual-curve setup and on one curve; model prices vs `JamshidianSwaptionEngine` and `AnalyticCapFloorEngine` (QuantLib ignores the basis: the library's single-curve prices reproduce QuantLib, the dual-curve ones are allowlisted conventions, and with the forecast curve equal to the discount curve they agree); the dual-curve prices vs an independent mpmath integration of the swap value / Euribor coupon over the Gaussian state in the risk-neutral measure (swaptions, spot-lag swaptions, caps and floors); calibration of six ATM normal-vol swaptions: QuantLib's objective at QuantLib's parameters, the one-curve optimum vs `LevenbergMarquardt`, and the dual-curve (exact) calibration repriced by the independent integrator | 413 |
| `misc` | Sobol (Joe-Kuo D6), Brownian bridge, Cholesky/eigen/nearest correlation, interpolation, BFGS/LM, raw SVI and calibration, Student-t/chi-squared/ln Gamma, historical and Gaussian VaR/ES, sample covariance | 80 |
| `mesher` | `Fdm1dMesher.Uniform` / `Concentrating` vs `Uniform1dMesher` / `Concentrating1dMesher`, node by node: the unit-test configurations plus 30 seeded random ones (sizes 3-300, concentration point inside or on an end, requirePoint true/false); one row per configuration (worst node) | 39 |
| `localvol` | Dupire local volatility on SSVI: 9 points vs `ql.LocalVolSurface` over a bicubic `ql.BlackVarianceSurface` (QuantLib differentiates its own interpolation, observed 5.1e-6 relative: `close`, not an independent closed form), and 25 points vs an independent mpmath Dupire in call-price form (finite differences of Black prices from the exact SSVI formula, `identical`); then European prices under that local volatility, 12 out-of-the-money options (0.75, 1.5 and 2.5 years, k = -0.3, -0.1, 0.1, 0.3) by `FdBlackScholesVanillaEngine` + `LocalVolatilities.FromSurface` vs `ql.FdBlackScholesVanillaEngine(localVol=True)` over the same bicubic surface on the same 200 x 200 grid, vs the exact price (Black-76 on the SSVI implied vol: what Dupire says a perfect pricer returns), and QuantLib vs that exact price (3 rows per option, 36 rows, documented tolerances: QuantLib's interpolation error is about 5e-3 on a price of 4.7 and does not shrink with the grid, InFine is within 1.4e-3 of exact) | 70 |
| `sabr` | Fixed-beta SABR implied and refitted volatilities, Black and shifted Black against QuantLib and arithmetic beta-zero normal against a 50-digit mpmath integral | 63 |
| `ratesvol` | Bachelier (normal) model vs `bachelierBlackFormula` (120 seeded calls/puts, forwards and strikes of both signs, moneyness -5.5 to +4 standard deviations, with a 60-digit mpmath arbiter: QuantLib loses up to 3e-8 in the far wing, InFine is exact there), delta vs `bachelierBlackFormulaAssetItmProbability`, vega and gamma vs finite differences of QuantLib's price, normal implied volatility vs `bachelierBlackFormulaImpliedVol` and round trips; shifted Black-76 (80 cases, shifts 0-5%, negative forwards) vs `blackFormula(displacement)`, `blackFormulaImpliedStdDev` and finite-difference Greeks; Hull-White target market prices per quote type (normal, shifted lognormal, lognormal) of 14 swaptions and 10 caps on flat curves at +3% and -0.5% vs `SwaptionHelper` / `CapHelper.marketValue`; Hull-White calibration to six normal-vol swaptions vs `JamshidianSwaptionEngine` + `LevenbergMarquardt` | 1200 |
| `pde` | Finite-difference engines vs `FdBlackScholesVanillaEngine` (American at equal grids and as Richardson limits, also vs a 20001-step Leisen-Reimer tree; Bermudan; discrete cash dividends, European and American), `AnalyticBarrierEngine` (eight continuous barrier types incl. rebate) and, for Heston, `AnalyticHestonEngine` and `FdHestonVanillaEngine` (European, American, Richardson limits; 8 parameter sets incl. Feller violated and rho = -0.9). These compare two discretisations, so the rows use a per-family tolerance written in `parity/areas/pde.py` (`TOL_*`, each about 1.5 to 3 times the largest measured difference, stated in every row note) instead of the generic 1e-5; no allowlist entry. About 45 s, dominated by QuantLib's Heston FD runs | 76 |

Out of scope on purpose: GARCH, Portfolio and Backtesting (no QuantLib equivalent in the Python binding), GPU kernels
(their equivalence with the CPU path is tested by the test suite), and anything QuantLib has but InFine has not.
Not carried over from the one-off study: its `verify.py`/`verify/` proof scripts (they reproduced conventions by hand;
the reasons are kept in the allowlist) and `details.json`. The three hard-coded values the study pasted from
`verify.py` are now computed from the harness and QuantLib.

## Statuses and tolerances

Every comparison is one row. Numbers are classified by tolerance (`parity/core.py`):

| Status | Meaning |
|---|---|
| `identical` | relative difference <= 1e-9, or absolute <= 1e-12 (non-numeric values: equal) |
| `close` | relative <= 1e-5 or absolute <= 1e-8: solver/quadrature tolerance, cause identified in the row note |
| `mc-consistent` | Monte Carlo value within 3 standard errors of the reference (the QuantLib standard error is added in quadrature when it is itself Monte Carlo) |
| `convention` | a difference that does not go away and is explained: listed in `allowlist.json` with its justification |
| `gap` | any other difference. **Unexplained: fails the gate.** |
| `skipped` | not run on this host (Longstaff-Schwartz on arm64) |

The area code only ever produces `identical`, `close`, `mc-consistent` or `gap` (the *raw* status); `convention` is
assigned by the allowlist, so a difference can never be waved through in Python code. Aggregate rows ("2 600 of 2 600
OK", pair counts) force `identical` or `gap`.

## The gate and the allowlist

`allowlist.json` has one entry per documented difference:

```json
{
  "id": "period-advance-day-tenors",
  "area": "market",
  "item": "Business days",
  "case": "Period advance day tenors*",
  "rows": 3,
  "why": "Period.AddTo adds CALENDAR days then adjusts; QuantLib Calendar.advance(nD) advances in BUSINESS days."
}
```

An entry covers the rows of `area` whose `item` equals `item` and whose `case` matches the glob `case` (a string or a list
of globs, `*` and `?`; keep `[` and `]` out of case labels). The run **fails** (exit 1) when:

- a row is a `gap` no entry covers (an unexplained difference, or a regression);
- an entry covers a row that is no longer a difference (it went `identical`/`close`/`mc-consistent`): the entry is stale;
- an entry covers a number of rows other than `rows` (rows appeared or disappeared);
- a row matches two entries.

So the allowlist cannot silently rot: fixing a library difference makes its entry fail until the entry is removed, and a
new difference cannot hide behind an old entry because of the exact row count.
`allow_raw` (default `["gap"]`) widens the accepted raw statuses: use `["gap", "close"]` for a documented convention whose
size is below the `close` tolerance on some rows (e.g. a convention that shows up at 1e-6 on prices and 6e-5 on durations).

### Updating the allowlist

1. Run the tool; read the `FAIL` list (it names the row, both values and the relative difference).
2. Decide whether it is a defect or a convention. A defect gets a fix in the library, not an allowlist entry. If the
   difference is a QuantLib behaviour, prove it (reproduce QuantLib's number with the other convention, or with a third
   reference such as mpmath or an exact Monte Carlo) and put the proof in the row `note` and the entry `why`.
3. Add or edit the entry (one line of justification), set `rows` to the number of rows it must cover, rerun until `PASS`.
4. When a library fix removes a difference, delete the entry in the same pull request.

## Adding a case

Two lists of files change together: the C# side computes InFine, the Python side computes QuantLib and compares.

```
tools/QuantLibParity/
  run.py                      entry point
  harness/Program.cs          area dispatch (area name -> Run)
  harness/Areas/<Area>Area.cs InFine values, written as JSON
  parity/areas/<area>.py      QuantLib values + comparison (run(h, rec))
  parity/areas/__init__.py    area registry
  parity/core.py              statuses and tolerances;  parity/gate.py  allowlist;  parity/report.py  summary
  allowlist.json, requirements.txt
```

### A new input to an existing function (the common case)

`closedform` defines its cases in C# and the Python handler is generic per `kind`, so a new Black-Scholes case is one line in
`harness/Areas/ClosedFormArea.cs`:

```csharp
var bs = new (int s, double S, double K, int days, double r, double q, double vol)[] {
  ...,
  (1, 100, 100, 7, 0.02, 0.0, 0.5),   // one-week high-vol ATM call: new
};
```

Run `run.py --area closedform`: the 10 BS rows and the implied-vol row of the new case appear. Add `rows`-sensitive allowlist
entries only if one of them differs for a documented reason.

### A new quantity or a new kind

1. C#: emit it (`Emit("digital", new { ... inputs ... }, new { price })` in `closedform`).
2. Python: add a branch in `parity/areas/closedform.py` that reads the echoed inputs, builds the QuantLib instrument/engine
   with the settings you want (state them in `note`), and calls `rec.add(item, case, infine_value, quantlib_value, note)`.
   `item` groups rows in the summary; `case` identifies the inputs. For a Monte Carlo value pass `mc_stderr=` (and add the
   QuantLib standard error in quadrature when the reference is Monte Carlo).
3. Compute every reference with QuantLib or an independent method (mpmath, numpy); never paste a number you did not
   compute in the script. Use fixed seeds for generated inputs (see `parity/areas/misc.py`: `numpy.random.default_rng(SEED)`).

### A new area (e.g. a feature with many cases)

```python
# parity/areas/ois.py
import QuantLib as ql
NAME = "ois"

def run(h, rec):
    inputs = {"cases": [...]}              # generated here, deterministic
    inf = h.run(NAME, inputs)              # writes out/ois/inputs.json, runs the harness, returns out/ois/infine.json
    for c, v in zip(inputs["cases"], inf["values"]):
        rec.add("OIS swap NPV", f"tenor={c['tenor']}", v, ql_value(c))
```

```csharp
// harness/Areas/OisArea.cs : read args.InputsPath, write JSON to args.OutputPath
internal static class OisArea { public static void Run(AreaArgs args) { ... } }
```

Register it in `harness/Program.cs` (`["ois"] = OisArea.Run`) and in `parity/areas/__init__.py`. Add the project the area
needs to `harness/QuantLibParity.Harness.csproj` as a `ProjectReference` (never a DLL path). The harness builds under the
repository's `Directory.Build.props` (warnings are errors), so keep new C# tidy: explicit `using`s, no implicit usings.

Then run the tool, review each `gap`, and either fix the library or add an allowlist entry with a justification (above).
Mention the new cases in the pull request description.

## Keeping it honest

- QuantLib is pinned (`requirements.txt`). Bump it deliberately and review the diff of `summary.md`.
- Each row note records what was checked (units, conventions, the error of both sides against a third reference).
- The compared values were validated against the one-off study this tool replaces: every InFine and QuantLib value of its
  679 rows is reproduced.
