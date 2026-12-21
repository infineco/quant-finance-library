# Fixed-beta SABR smiles

Run `dotnet run -c Release --project samples/SabrCalibration` for three deterministic fits.
The [example](../samples/SabrCalibration/Program.cs) uses a negative normal forward, a Black smile and
a displaced Black smile. Each starts at 80% of the generating alpha, zero rho and 0.3 nu.

## Contract

In `InFine.QuantFinance.ClosedForm`, use `SabrParameters(Alpha, Beta, Rho, Nu).Quote(forward, strike,
expiry, type, shift)` for a single Hagan implied `VolatilityQuote`. Use
`SabrBatch.Fit(new SabrSmile(forward, expiry, strikes, quotes, initial))` for one expiry/tenor.
For a book, keep the expiry/tenor keys in input order and use the same indices to read the results.

- Times are in years. Rates and relative volatilities are decimals. Alpha is positive in forward units
  to the power 1 − beta per root year. Beta is fixed in [0, 1], correlation rho is strictly between
  −1 and 1 and nu is nonnegative per root year. All inputs must be finite and expiry positive.
- All quotes in a slice must share their type and displacement. Volatilities are nonnegative.
  Normal requires beta zero, uses absolute forward units per root year (0.01 means 100 bp)
  and accepts either sign for forward and strike. Black and shifted Black use relative volatility
  (0.20 means 20%). Add the same shift in forward units to both forward and strike before evaluating
  Black. Both sums must be strictly positive. Only shifted Black permits a nonzero shift.
- Each observation has equal weight, including repeats. Minimize the sum of squared model minus market
  volatilities in the original quote units. There is no conversion to price, vega scaling or smoothing
  across tenors. Require at least three distinct effective strikes.
- The scalar quote API throws on invalid inputs or an unusable approximation. Batch-wide errors
  (null collection, nonpositive iteration limit or invalid tolerance) throw. A bad slice has its own status.

The approximation follows Hagan, Kumar, Lesniewski and Woodward, *Managing Smile Risk* (2002).
For [arithmetic beta zero](https://github.com/OpenGamma/Strata/blob/main/modules/pricer/src/main/java/com/opengamma/strata/pricer/impl/volatility/smile/SabrHaganNormalVolatilityFormula.java),
use z = nu (F − K) / alpha and multiply alpha by z/x(z) and
1 + (2 − 3 rho²) nu² T / 24. For Black use the [lognormal expansion](https://codebrowser.dev/quantlib/quantlib/ql/termstructures/volatility/sabr.cpp.html)
with scale (FK)^((1 − beta)/2), distance scale × log(F/K), and the fourth-order log-moneyness denominator.
In both cases x(z) is the integral from 0 to z of (1 − 2 rho u + u²)^(-1/2).
A quadratic series for z/x(z) below |z| = 1e-4 covers ATM and nu zero without division by zero.

## Reading a fit

The damped Gauss–Newton step uses central differences (1e-5 relative in alpha, absolute for nu
and up to 1e-5 for rho), a three-variable linear solve and strict cost decrease. The search rejects
out-of-domain steps. Damping starts at 1e-3, decreases fivefold on acceptance and grows tenfold on rejection.
Only absolute RMS within tolerance (default 1e-10) counts as `Converged`. Choose a budget appropriate
for the noise and quote units. One batch uses one numeric tolerance across all slices.

`Result(i)` snapshots the parameters, signed residuals in strike order, RMS, status and attempted steps.
An exact starting fit takes zero steps. `IterationLimit` (default 100 attempts) and `Stalled` (damping reaches
1e12) retain the best iterate. `InvalidInput`, `Underdetermined` (strike count) and `NumericalFailure`
(no usable initial cost, e.g. a nonpositive expansion) have null parameters, empty residuals and NaN RMS.
The approximation can fail for long expiries or extreme inputs. Three distinct strikes do not guarantee
identifiability. At nu zero rho drops out, and starting at nu = rho = 0 can stall on a curved smile.
Use a positive starting nu. A small RMS certifies repricing only.

## CPU, CUDA and repeated runs

```csharp
var batch = new SabrBatch(smiles, tolerance: 1e-10, maxIterations: 100);
batch.RunOnHost(workers: 1);
var cpu = batch.Result(0);

// x64 with the generated satellite and Hybridizer.Runtime.CUDAImports
var runner = HybRunner.Cuda(satellitePath).SetDistrib(4, 64);
batch.RunOnDevice(runner.Wrap(new SabrKernels()));
if (cuda.DeviceSynchronize() != cudaError_t.cudaSuccess) throw new InvalidOperationException();
var gpu = batch.Result(0);
```

The host validates, snapshots inputs and computes strike terms once. Both paths use FP64.
One CPU iteration or CUDA thread performs a complete fit, including derivatives, step acceptance,
stopping and final residual evaluation. CUDA uses a grid-stride loop. The standard wrapper transfers
arrays on each call. There is no CPU fallback. See [GPU CI](gpu-ci.md) for the satellite build.

For #41, reuse the prepared batch and wrapper. Each call restarts from the same inputs.
The public flat buffers match `SabrKernels.FitArray(Count, Tolerance, MaxIterations, Offsets, Inputs,
Points, Validation, Output, Residuals, Status, Iterations)`. Treat input buffers as immutable.

| Buffer | Layout |
| --- | --- |
| Offsets | Point indices, slice i spans [Offsets[i], Offsets[i+1]) |
| Inputs | Five doubles per slice, expiry, beta (−1 encodes normal), initial alpha, rho, nu |
| Points | Four doubles per quote, distance, scale, shape denominator, target |
| Validation | One integer status per slice, Pending for valid work |
| Output | Four doubles per usable fit, alpha, rho, nu, RMS |
| Residuals | One double per point for usable fits |
| Status, Iterations | One integer each per slice |

With no points there is a dummy element for marshalling. Read only outputs defined by the status.
Runs on one instance must be serialized. A resident benchmark must keep device buffers across launches,
synchronize before reading or stopping timers and account separately for preparation and transfers.

## Verification

- `dotnet test InFine.QuantFinance.ClosedForm.Tests -c Release --filter FullyQualifiedName~Sabr`
  checks independent seven-strike inputs, 1e-12 RMS and 3e-12 maximum absolute volatility and
  undiscounted unit-price errors, continuity, parameter limits and isolation of failures.
- `python tools/QuantLibParity/run.py --area sabr` with the [parity environment](../tools/QuantLibParity/README.md)
  generates Black and shifted Black inputs with QuantLib 1.44 and normal inputs by 50-digit quadrature.
  The arithmetic formula works across zero where a log-ratio reference is undefined.
- The GPU test requires a device and satellite. It compares 517 slices including failures at limits
  of 100 and one step with identical initial conditions and 1e-10 RMS tolerance. It requires matching
  statuses, at most one step difference, absolute differences up to 1e-9 in residuals and RMS and
  1e-7 in parameters for these cases. Finite differences amplify elementary-function roundoff.
  The test writes measured maxima to the TRX output.
