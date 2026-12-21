# Identical CPU and CUDA lot 2 workloads

Run from the repository root with .NET 8. The executable is also a reproducible example:

```sh
dotnet build InFine.QuantFinance.Cuda -c Release -p:HybridizeCuda=true
dotnet build QuantFinance.sln -c Release
QFL_COMMIT=$(git rev-parse HEAD) dotnet run -c Release --no-build \
  --project benchmarks/InFine.QuantFinance.Benchmarks -- --lot2 artifacts/lot2
# CPU only, explicitly recording CUDA as unavailable:
dotnet run -c Release --project benchmarks/InFine.QuantFinance.Benchmarks -- \
  --lot2 artifacts/lot2-cpu --cpu-only
dotnet test benchmarks/InFine.QuantFinance.Benchmarks.Tests -c Release
```

CUDA requires an x64 CUDA host and the generated satellite beside the executable.
A missing device or failed agreement gate makes the CUDA command fail; there is no CPU fallback.
On an internal pull request apply the `gpu` label. The protected `gpu.yml` runs the example
following all solution tests and uploads `lot2-benchmarks` containing `measurements.json`
and `environment.txt`. The latter captures CPU model, driver, GPU, toolkit and .NET versions.
The workflow retains its internal-branch/label guard, read-only permissions, serialized
runner and timeout. No repository settings are needed.

## Data and API

`Lot2Data.Hedge(count)`, `.Merton(count)` and `.Sabr(count)` prepare the exact flat
kernel buffers. `Cpu(workers)` reruns the same workload with an explicit worker ceiling.
`Arguments` supplies the CUDA entry point; `Inputs` and `Outputs` describe checksum and
validation buffers. This is a benchmark utility API, not a packaged pricing interface.
`Lot2Runner.Run(outputDirectory, cpuOnly)` writes schema version 1 JSON.

Both sizes (64 and 65,536) use FP64 and the same settings on both devices:

* Hedge: 252 daily steps, Philox seed 41, one stream per path, Box-Muller draws;
  spot/strike 100, one year, drift 5%, yield 1%, realized and hedge volatility 20%,
  funding 3%, proportional costs 0.1%, Black-Scholes premium. Common log returns
  are generated once and converted to one time-major spot panel, shared by CPU/CUDA.
  The workload is complete funded hedge accounting including settlement and fees;
  RNG and panel preparation are outside both timings.
* Merton: alternating calls/puts, spots `90+i%21`, strikes `70+i%61`, maturities
  `0.1+0.1*(i%30)`, rates `-0.01+0.01*(i%5)`, yields `0.005*(i%3)`,
  volatilities `0.1+0.05*(i%9)`. Jump intensity 2, log mean -0.1, log volatility
  0.2, tail tolerance 1e-12, maximum 1,000 terms, on both devices.
* SABR: nine equally weighted Black volatility quotes per smile, forward 0.03,
  strikes `forward+j*0.003`, j=-4..4; expiry `0.5+0.25*(i%10)`;
  synthetic truth alpha `0.04+0.005*(i%5)`, beta 0.5, rho `-0.3+0.1*(i%7)`,
  nu `0.4+0.1*(i%4)`. Initial alpha/beta/rho/nu = 0.035/0.5/0/0.3,
  absolute RMS stopping tolerance 1e-10, 100 iterations. Each invocation restarts
  from these guesses. This benchmark covers fixed-beta lognormal smiles.

SHA-256 identifies ordered input buffers (including hedge draws), serialized by
BinaryWriter: UTF-8 length-prefixed type name, Int32 length, little-endian Int32 or
IEEE754 binary64 values. Inputs are shared, never independently generated on CUDA.
Floating-point transcendental implementations can produce different checksums on other
platforms; compare checksums within a run before comparing hardware results.

## Validation and timing boundaries

A serial CPU run establishes the reference. Parallel CPU and CUDA must agree on every
output before timings are published. Absolute tolerances are 1e-8 for path P&L/costs,
1e-9 for Merton prices/tail bounds, and 1e-7 for SABR parameters/RMS/residuals.
Merton term counts and SABR status codes must match exactly. NaN and infinity always fail.
Maximum errors follow the output order: hedge P&L/fees; Merton prices/tails;
SABR parameter-and-RMS buffer/residuals. Non-converged counts are reported explicitly.
Tests exercise rejection, checksums, repeatability, restart semantics and parallel agreement;
the existing pricing tests provide independent numerical references.

Two warmups precede seven measured samples. JSON includes every sample, mean, median,
min/max and population standard deviation. CPU modes are serial and Parallel.For with
Environment.ProcessorCount as the worker ceiling, not a claim that every worker is active.
CUDA uses 16 blocks per SM, 128 threads per block. Every phase synchronizes and checks
CUDA errors. Pointer entry points prevent automatic marshaling during resident launches.

* `resident`: host elapsed launch + synchronization on preallocated device buffers,
  with no transfers; includes reflection/launch overhead, not a CUDA-event-only duration.
* `uploadIncludingAllocation`: allocation and H2D marshaling of all argument buffers,
  including initial output buffers, followed by synchronization.
* `downloadIncludingUnmarshal`: output D2H copies and unmarshaling plus synchronization.
* `totalIncludingAllocationAndFree`: independently measured complete upload, launch,
  download and free. It is not constructed by subtracting or adding median timings.

Data preparation, JIT/compiler startup, runner construction and validation are outside
both CPU and CUDA timing. CPU output buffers are also preallocated. GPU totals include
allocation/free while CPU does not allocate per invocation. Both execute the complete
pricing/accounting/calibration work on identical inputs. No speedup is inferred for
hardware that was not measured. Small batches can be dominated by launch overhead.
Build uses Release/.NET 8 and the repository CUDA flags in `build/hybridizer/Hybridizer.targets`
(C++17, host -O3, automatic device architecture, NO_EXCEPTION; no fast-math flag).

## Recorded results

See the [19 December 2026 measured report](benchmarks/lot2-2026-12-19/README.md),
including unchanged JSON artifacts and hardware metadata.
