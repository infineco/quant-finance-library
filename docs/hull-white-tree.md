# Hull–White tree and Bermudan swaptions

`InFine.QuantFinance.ClosedForm.HullWhiteTree` is a host-side, reusable
recombining trinomial lattice for `dx = -a x dt + sigma dW`. Its first standalone
implementation is commit `a3ad43f` on the #44 branch; it has no swaption dependency.
All times are year fractions on the input discount curve's clock. Parameters
are constant; `a >= 0` and `sigma >= 0` are supported, including their zero limits.

## API and algorithm

```csharp
var tree = new HullWhiteTree(a, sigma, discountFactor, eventTimes, maxTimeStep);
int level = tree.Level(eventTime);
var earlierValues = tree.Rollback(level, nextLevelValues);
```

The constructor sorts/deduplicates the union of supplied events and time zero.
Each interval is subdivided into equal steps no larger than `maxTimeStep`.
Every supplied event remains exactly on the grid (there is no date snapping).
`Level` rejects times absent from that grid. `StepCount`, `Time`, `NodeCount`,
`State`, `StatePrice`, `StepDiscount` and `Transition` expose read-only lattice
information. `Rollback` allocates a new vector and leaves its input unchanged.
It performs only discounted expectation: callers implement their own coupons,
exercise, redemption or other event logic at each level. This supports reuse
for other interest-rate products without coupling them to the swaption API.

For each step of length dt, the OU conditional mean is `x exp(-a dt)` and
variance is `sigma² (1-exp(-2a dt))/(2a)`, with a stable small-a limit. The next
level has spacing `sqrt(3 variance)`. The middle destination is the nearest
integer to the conditional mean divided by that spacing. If the rounding
residual is e in [-1/2,1/2], probabilities are
`pd=(1/3+e²-e)/2`, `pu=(1/3+e²+e)/2`, `pm=2/3-e²`.
These are nonnegative and reproduce both conditional moments. Sigma zero
uses a single node. A deterministic per-step shift is fitted using Arrow–Debreu
state prices so their sum equals the input `P(0,t)` at every grid level. This
supports non-flat curves and negative rates; discount factors must be finite,
positive, and equal one at time zero within 1e-12.

No node truncation is used. Work and memory grow with total nodes (typically
quadratic in step count). Very uneven adjacent intervals may increase width;
the constructor rejects more than 10,000 steps or a level wider than 100,001
nodes. These are safety bounds, not a practical memory guarantee. Refining a
long horizon can require substantial memory. No GPU or calibration API is added.

## Physical swaption conventions

`HullWhiteTreeSwaption.Price(tree, type, resetTimes, paymentTimes, accruals,
exerciseTimes, fixedRate, notional=1)` returns currency value. `type` is the
existing `SwaptionType.Payer` or `Receiver`. Negative finite fixed rates are
allowed. The option enters the **remaining co-terminal swap** at an exercise
date; it does not restart the original full-tenor swap.

Periods must be positive, strictly contiguous, reset at period start and pay
at period end. Exercise dates must be distinct members of `resetTimes`.
All reset and payment dates must exist on the supplied tree. Accruals are
explicit positive year fractions, independent of the model clock. Exact input
time equality is used for shared events: callers should reuse schedule values.
Incompatible schedules, off-grid dates, duplicate exercises, empty vectors and
non-finite inputs are rejected. There is no exercise notification lag, payment
lag, seasoned floating coupon, cash settlement, multi-curve basis, amortization
or separate fixed/floating schedule in this first API.

At each backward step:

1. Discount the future option and fixed-leg bond (coupons plus terminal par).
2. Compare continuation with exercise using the **ex-coupon** fixed-leg bond.
   The floating leg plus terminal par is one at a reset, so payer intrinsic is
   `1 - bond` and receiver intrinsic is `bond - 1`.
3. Add the coupon paid at this time to the bond for the preceding interval.

Thus exercise is after payment of the previous period and before reset of the
next period; the holder does not collect coupons from before exercise. There
is no exercise at final maturity. On a common lattice, extra admissible dates
cannot lower value. Rebuilding with different events changes discretization,
so strict monotonicity across different grids is not promised.

## Reproduction and numerical tolerances

```sh
dotnet run --project samples/BermudanSwaption -c Release
dotnet test InFine.QuantFinance.ClosedForm.Tests -c Release --filter FullyQualifiedName~HullWhiteTree
```

The sample uses unit notional, flat continuously compounded 3%, a=0.1,
sigma=0.01, annual periods [1,2], [2,3], [3,4], [4,5], fixed rate 3%,
and exercises at 1,2,3,4 (European comparator: exercise only at 1).

| Steps/year | European payer | Jamshidian | Bermudan payer | Bermudan receiver |
|---:|---:|---:|---:|---:|
| 10 | .0124505950 | .0125001016 | .0170307823 | .0154262503 |
| 20 | .0125134140 | .0125001016 | .0171046101 | .0154580810 |
| 40 | .0125277619 | .0125001016 | .0170526239 | .0154311247 |
| 80 | .0125236071 | .0125001016 | .0170545218 | .0154230883 |
| 160 | .0125136834 | .0125001016 | .0170492081 | .0153997132 |
| 320 | .0125032151 | .0125001016 | .0170561670 | .0154051817 |

Convergence is oscillatory at exercise boundaries, not monotonically improving.
Tests compare both directions with existing Jamshidian prices for 1x2, 2x5 and
5x10 swaptions, strikes 2%, 3%, 4%, and 20/80/160 steps per year. Absolute price
tolerances per unit notional are 4e-4 on the coarse grid and 1e-4 on finer grids
(4 and 1 basis points of notional). Curve-fit/zero-bond rollback error is bounded
by 2e-13, transition conditional moment errors by 1e-14, and exercise monotonicity
by 1e-14. Irregular periods, sigma=1e-7, a=1e-10 and deterministic limits are
covered. The deterministic multi-exercise value is independently computed as
the maximum initial discounted swap intrinsic over exercise dates.

## Independent multi-exercise reference

FinancePy 1.1.3, local revision `8afc72a2b527e5380a62bc6a9a8a56f587c63060`,
was read and executed without modification. `HWTree.bermudan_swaption` uses
its own tree implementation. Inputs match the sample above: unit par floating
leg, annual 3% coupons, zero coupon at initial exercise 1, ex-coupon exercise
at 2,3,4, maturity 5, and flat 3% continuously compounded discounting. All event
dates are exact grid points in both implementations. FinancePy uses its own
short-step OU approximation; this tree matches exact OU conditional moments.

| Steps/year | FinancePy payer | FinancePy receiver | Absolute payer difference | Absolute receiver difference |
|---:|---:|---:|---:|---:|
| 10 | .0170971734 | .0154916029 | .0000663911 | .0000653526 |
| 20 | .0171377581 | .0154907668 | .0000331480 | .0000326858 |
| 40 | .0170691097 | .0154473725 | .0000164858 | .0000162478 |
| 80 | .0170627465 | .0154311962 | .0000082247 | .0000081079 |
| 160 | .0170533188 | .0154037633 | .0000041107 | .0000040501 |
| 320 | .0170582221 | .0154072012 | .0000020551 | .0000020195 |

An automated snapshot regression checks both directions at 320 steps/year
against these independently generated values with absolute tolerance 5e-6
(0.05 basis point of notional). This is a discretization tolerance, not a
claim of exact agreement at finite grid size or a universal error bound.

```sh
uv venv --python 3.12 /tmp/qfl44-reference-py312
uv pip install --python /tmp/qfl44-reference-py312/bin/python \
  -r samples/BermudanSwaption/requirements-reference.txt
NUMBA_CACHE_DIR=/tmp/qfl44-numba312 MPLCONFIGDIR=/tmp/qfl44-matplotlib \
PYTHONDONTWRITEBYTECODE=1 PYTHONPATH=/Users/antoine/devel/FinancePy \
  /tmp/qfl44-reference-py312/bin/python samples/BermudanSwaption/financepy_reference.py
```

Adjust `PYTHONPATH` to a separate checkout at the recorded FinancePy revision.
The reference script is optional and is not a CI dependency. The .NET regression
runs without Python. The system Python 3.9 cannot import this FinancePy revision;
use Python 3.12 as shown. Bytecode, Numba and matplotlib caches stay outside the
read-only reference checkout.
