# FinancePy parity

This CPU check runs the eight features from lots 1 and 2 against a fixed
[FinancePy](https://github.com/FinancePy-Org/FinancePy) revision. Python builds
the scenarios and calls FinancePy. A standalone .NET console project calls
the library on the same inputs. Only the inputs cross into C#, including
market quotes for calibration and common paths for simulation. The harness
stays outside the solution and the NuGet packages.

## Run locally

From the repository root with Git, Python 3.12 and the .NET 8 SDK installed,
use an existing clean checkout at the commit in [financepy.rev](financepy.rev)
or fetch it in a temporary directory.

```bash
tool=tools/FinancePyParity
reference=$(mktemp -d)
git init -q "$reference"
git -C "$reference" fetch --depth=1 https://github.com/FinancePy-Org/FinancePy.git "$(cat "$tool/financepy.rev")"
git -C "$reference" checkout --detach FETCH_HEAD

python3.12 -m venv "$tool/.venv"
source "$tool/.venv/bin/activate"
python -m pip install -r "$tool/requirements.txt"
python -m unittest discover -s "$tool" -v
python "$tool/run.py" --financepy "$reference"
```

The first run compiles Numba kernels. The runner checks the Git revision,
the working tree under `financepy/` and the Python import path. Use
`--out DIR` to change the output directory from `tools/FinancePyParity/out`.
Each run replaces `summary.md` and `results.json` there.

## Reading the report

[GitHub Actions](../../.github/workflows/financepy-parity.yml) runs on pull
requests, pushes to `develop` and `main`, and manual dispatches. The job
summary shows the largest error divided by its limit in each area. Download
the **financepy-parity** artifact for both engine values, absolute and
relative errors, limits and verdicts by case. Relative error is null at zero.

A row passes when `abs(qfl - reference) <= atol + rtol * abs(reference)`.
Only swap amounts use a nonzero relative tolerance. Exit code 0 means all
592 rows passed, 1 means a numerical difference exceeded its limit and 2
means an incomplete run. Missing or extra keys, unexpected row counts per
area, non-finite numbers and failed calibrations all fail the job.

| Lot | Feature | Rows | Compared quantities and absolute limits |
|---|---|---:|---|
| 1 | Quote DV01 | 14 | Six quote bumps and one simultaneous bump per trade, 1e-4 EUR/bp |
| 1 | Swap cash flows | 72 | NPV, signed amounts and PVs in EUR, 1e-6 plus 1e-10 relative. Accrual 1e-13, rate 1e-10, discount factor 1e-11 |
| 1 | European digitals | 36 | Cash payout of 10, 8e-7. Asset payout at spot 100, 8e-6 |
| 1 | Seasoned arithmetic Asians | 12 | Discounted price 1e-10 and standard error 1e-11 |
| 1 | Variance replication | 2 | Fair variance in decimal units on flat and skewed smiles, 5e-6 |
| 2 | Discrete delta hedge | 384 | Terminal P&L 1e-4 and fees 3e-6 per path |
| 2 | Merton jump diffusion | 18 | European option prices, 2e-5 |
| 2 | SABR batch | 54 | Direct volatility 1e-11 and refitted volatility 1e-9 |

## Matching conventions and scope

- **Rates.** Two EUR 1m payer swaps (24 and 30 months) start on 15 January
  2024. The fixed leg uses annual 30/360 Bond and the floating leg semiannual
  ACT/360. FinancePy bootstraps a deposit discount curve and a swap projection
  curve. Both curves are rebuilt for each side of a central one basis point
  bump. The cash flow key includes the leg and payment date.
- **Digitals and Merton.** Calls and puts cover three strikes and three
  regimes, including zero jump intensity. The limits allow for normal CDF
  approximation differences scaled by payoff size. Extreme jump intensities
  remain covered by library tests.
- **Asians.** The harness evaluates the library payoff with 0, 6 or 12 past
  fixings and 12 future fixings. It replays FinancePy's seeded draws for 512
  antithetic pairs and computes the population standard error of pair means.
  Common paths permit tight numerical checks without an independent sampling
  allowance.
- **Variance.** Both engines use a one-year forward-centred strip with spacing
  0.20, 480 puts and 1,500 calls. FinancePy uses portfolio weights and the
  library uses trapezoidal integration. The limit allows for discretisation.
- **Hedging.** The library rebalances on the spots recorded by FinancePy's
  single-path kernel. Each of the 12, 63 and 252 step grids has 64 paths.
  Cases include transaction costs and a volatility mismatch. Dividend yield
  is zero because the engines use different discrete dividend conventions.
- **SABR.** Nine strikes per smile cover normal, Black and shifted Black.
  Both fits hold beta fixed. The reference uses FinancePy's normal calibration
  and SciPy least squares on FinancePy Black and shifted Black volatilities.
  The comparison measures fitted quotes, allowing different parameter fits.

This check covers CPU numerical outputs. CUDA execution and Excel integration
have separate tests. When updating FinancePy, review the private hedge kernel,
the Asian draw order and the metric limits before changing the pin.
