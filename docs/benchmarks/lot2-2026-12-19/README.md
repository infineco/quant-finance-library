# Lot 2 measurements — 19 December 2026

Measured by [GPU run 50515311897](https://github.com/infineco/quant-finance-library/actions/runs/50515311897)
on internal PR #65, source head `5a65d8d`, tested merge `6fe940e884c4629919dc87f8adc102a37c7bffdf`.
Raw [measurements.json](measurements.json) and [environment.txt](environment.txt) are copied unchanged
from the workflow artifact. See the [protocol](../../lot2-benchmarks.md) for reproduction and boundaries.

Hardware: AMD Ryzen 7 5800X (8 cores, 16 logical processors), NVIDIA GeForce RTX 3060 Ti,
driver 595.112.07; CUDA toolkit 13.0.48 in the CUDA 13.0 development container;
Hybridizer 7.6.3, .NET 8.0.32, Ubuntu 24.04.2. The CUDA 13.2 value printed by nvidia-smi
is driver compatibility, not the toolkit version. Release, FP64, two warmups, seven samples.
CPU parallelism is capped at 16 workers. Timings are host elapsed, synchronized for CUDA.

Median milliseconds (dispersion and all samples are in JSON):

| Workload | Count | CPU serial | CPU 16 workers | CUDA resident | Upload + allocation | Download + unmarshal | CUDA total |
|---|---:|---:|---:|---:|---:|---:|---:|
| hedge | 64 | 1.3017 | 0.6036 | 1.3747 | 0.3086 | 0.0204 | 1.7527 |
| merton | 64 | 0.1742 | 0.0898 | 0.3296 | 0.1086 | 0.0275 | 0.5211 |
| sabr | 64 | 0.7378 | 0.4115 | 1.2152 | 0.3222 | 0.0289 | 1.6211 |
| hedge | 65536 | 469.6513 | 45.4553 | 25.1994 | 21.4092 | 0.5964 | 47.3449 |
| merton | 65536 | 60.6426 | 6.6685 | 6.7664 | 2.8177 | 0.8144 | 10.6357 |
| sabr | 65536 | 359.0513 | 38.8382 | 24.8642 | 5.8868 | 1.7828 | 33.1305 |

All six cases passed the pre-timing and post-timing numerical gates, with zero non-converged
Merton prices or SABR fits on CPU and CUDA. Largest errors across both sizes: hedge P&L
1.43e-13 (tolerance 1e-8), hedge fees 8.89e-16; Merton prices 7.11e-14 (tolerance 1e-9),
Poisson tails identical; SABR parameters/RMS 4.56e-15 and residuals 8.89e-16 (tolerance 1e-7).
These displayed bounds round upward; exact maxima are in JSON. Merton terms and SABR
statuses matched exactly. Parallel CPU outputs matched serial outputs exactly.

On this machine, all small CUDA batches are slower than parallel CPU because launch and
transfer overhead dominate. At 65,536 elements, resident hedging takes about 25.2 ms against
45.5 ms on parallel CPU, but transfers bring CUDA total to 47.3 ms. Merton's CUDA total is
10.6 ms against 6.7 ms on parallel CPU. SABR's CUDA total is 33.1 ms against 38.8 ms on
parallel CPU, a modest measured gain. Resident timings alone would overstate application gains.
Do not extrapolate these figures to another GPU, CPU, batch or calibration regime.

Limitations: seven samples from one runner session, no affinity pinning or exclusive-host
reservation against unrelated repositories; no confidence interval claim. Small CPU cases
can remain sensitive to tiered JIT and scheduler noise. Resident timings include host launch,
reflection and synchronization overhead. Transfer phases include memory management and are
not pure PCIe bandwidth tests. Dataset preparation is excluded equally on both backends.
SABR uses synthetic fixed-beta Black smiles; other quote types and difficult/noisy fits are
covered by library tests rather than this timing grid. Iteration counters are computed on
both backends but not downloaded; the reported calibration outputs are parameters, RMS,
residuals and status. Failed fits are counted, never silently dropped.

Validation: protected GPU solution run: 2,396 passed, 10 skipped, zero failures. Local macOS
solution run: 2,261 passed, 84 native-resource skips, zero failures. All three new benchmark
tests pass locally and in GPU CI. The CUDA benchmark itself has no skipped workload.
