# Roadmap

This roadmap is derived from the open issues of the project. It is a plan, not a commitment: scope and
order can change as the work progresses. Issue numbers refer to the GitHub issues of this repository.

## Near term

**Open-source release 0.1**: the first public package and documentation set.

- Packaging: NuGet packages, source link, versioning and the release process (#78).
- Documentation: English documentation, API reference and GitHub Pages (#77, #82), GPU guide and Hybridizer
  requirements (#83), README (#84).
- Samples: runnable examples and Excel workbooks (#81, #76).
- Public repository: publication and protected branches (#86).

**GPU continuous integration**

- Nightly GPU CI and a published CI image (#80).
- Continuous integration matrix for operating systems, formatting, coverage, CodeQL and Dependabot (#79).

## Next

- Batched finite-difference pricing on the GPU: one one-dimensional PDE per thread on the allocation-free `FdmKernels`
  (in progress).
- Longstaff-Schwartz American pricing on the GPU without host-created delegates, by replacing them with
  functors (#65). The multi-factor regressor (QR, several assets) stays on the host until then: a GPU version needs the same
  functor rewrite, and a fixed-size basis reduced on the device (see `docs/architecture.md`).
- Finite-difference follow-ups: second-order American exercise (penalty or Ikonen-Toivanen instead of the projection, which is
  first order in time), Heston with discrete dividends and local volatility, local-stochastic volatility.
- Second-order Greeks.
- Single-precision GPU kernels.

## Recently delivered

- Multi-curve rates: overnight indices (EStr, SOFR), OIS swaps and curves, forecast curves bootstrapped on an exogenous discount
  curve, tenor basis swaps, dual-curve Hull-White, Bachelier and shifted Black volatilities.
- One-dimensional Black-Scholes and Heston finite-difference engines (`Pde`), Dupire local volatility on SSVI surfaces (PDE and
  Monte Carlo, CPU and GPU), multi-factor Longstaff-Schwartz on the host, and the QuantLib parity tool that checks them.

## Upstream Hybridizer fixes

Issues we track with the Hybridizer vendor, which affect what the library can do on the GPU today:

- FieldTools support for array fields.
- Race condition in `alignedstorage`.
- Runtime data loss with chained launches and concurrent reads (#66).
- Correct CUDA translation of `double.IsNegativeInfinity` (#69).

## Not on the roadmap

Rates coverage is the multi-curve toolkit above (overnight and Ibor indices, OIS and basis curves, swaps, one-factor
Hull-White with caps, floors and swaptions, normal and shifted-lognormal vols). Not planned yet: SABR and rates volatility cubes,
Bermudan swaptions in Hull-White trees or PDEs, multi-factor rates and Libor market models, inflation, credit and FX. Requests
for them are welcome as feature requests, but they will be prioritised against the list above.
