# Architecture

This document describes how the library is organised and why. Sections that describe a direction rather than the
current state are marked as such.

## Why the code looks the way it does

The goal is to write a pricer once in C# and run it on the .NET runtime, on a CUDA GPU or on AVX units
through Hybridizer. Kernels on those targets cannot afford virtual calls, allocation or exceptions, which shapes
the design: behaviour is composed through generics, not through interface dispatch.

## Concepts pattern

A *concept* is an interface marked `[HybridTemplateConcept]`, for example `ISpot`, `ILogSpot` (in
`InFine.QuantFinance.Models/Concepts`) and the premium concept in `Payoffs/Concepts`. Algorithms are generic
classes constrained on concepts:

```csharp
public class LongstaffSchwartz<Spot, Discounting, CashFlowSource, Regressor, ParallelExecutor>
    where Spot : ISpot
    where Discounting : IDiscounting
    where CashFlowSource : ICashFlowSource
    where Regressor : IRegressor<...>
    where ParallelExecutor : IParallelExecutor
```

Each concrete combination used on a device is declared with `[HybridRegisterTemplate(Specialize = typeof(...))]`
on the generic class. Hybridizer then emits a fully specialised kernel for that combination, so calls through the
interfaces become direct (inlinable) calls instead of virtual calls. On plain .NET the same generic code runs
as ordinary C#.

Consequence: a combination that is not registered is not available on the device. Adding a model, payoff or
executor means adding the registrations that use it.

## Executors

`IParallelExecutor` (in `InFine.QuantFinance.Scheduling`) abstracts how a loop and a reduction are run:

- `For(from, to, Action<alignedindex>)` runs a functor over a range of simulations.
- `Reduce(alignedstorage_double, from, to, reduce, neutral)` reduces an array.

Implementations present in the repository: `SequentialExecutor`, `SingleBlockParallelExecutor`
and `MultiBlockParallelExecutor`, together with serial, parallel and CUDA single-block reductions. Executors are
passed as a generic argument so that the choice is resolved at specialisation time. Their `For` and `Reduce`
are documented as callable from a single thread only.

## alignedindex and VectorUnit

`alignedindex` is a Hybridizer type for a loop index that may be vectorised: on AVX it stands for a vector of
lanes, on CUDA for a thread. Concept indexers have both an `int` and an `alignedindex` overload, and
`[ReturnTypeInference(... VectorTransitive)]` tells Hybridizer that the result is a vector when the index is.
Loops are written as `for (alignedindex i = VectorUnit.ID + from; i < to; i += VectorUnit.Count)`, and
`VectorUnit.Barrier()` synchronises the units of a block. These types come from
`Hybridizer.Runtime.CUDAImports`, which is why code using them does not load on arm64 hosts.

## Memory layout

Per-path data is stored as a structure of arrays in a flat buffer: for a spot matrix, the element for
simulation `simId` at date `timeIndex` is at

```
index = simId + simCount * timeIndex
```

Consecutive simulations are contiguous, which gives coalesced access on GPU and unit-stride loads on AVX. See
`ArrayDoubleSpot` in `InFine.QuantFinance.Models/Concepts/ILogSpot.cs`, which uses an `alignedstorage_double`
buffer.

## Monte Carlo pipeline

The intended flow of a path-dependent price:

1. Random numbers: generators in `InFine.QuantFinance.Random` (MRG32K3A, Philox, scrambled Sobol with a Brownian bridge, plus
   MKL and cuRAND wrappers).
2. Brownian increments: `IBrownian` implementations in `Models/Concepts`.
3. Diffusion: `EquityDiffusion` and `BlackScholesMerton` fill the spot matrix over a schedule; Heston, local-volatility,
   correlated log-normal and Hull-White diffusions also exist.
4. Payoff: payoff types (for example `EuropeanCallOption`, `VarianceSwap`) read the spot and write a premium
   per simulation.
5. Reduction: an executor reduces per-simulation premiums to a price.

Not all stages are wired end to end for every model and target; check the tests of each project for what is
currently exercised.

## Host market model and compilation to kernels

Users describe markets and products with dates; kernels only see arrays of doubles on one clock. The two sides
are kept apart by project boundaries:

- `InFine.QuantFinance.Market` is the host model: dates, holiday calendars, day counters, schedules, overnight indices
  (`OvernightIndex`: EStr, SOFR), curve instruments (deposits, FRAs, swaps, `OisSwap`, `TenorBasisSwap`) and bootstrapped curves
  (single-curve, an OIS curve, or a forecast curve discounted on an exogenous one with
  `PiecewiseYieldCurveBuilder.WithDiscountCurve`, which prices each `ICurveInstrument` with
  `ImpliedRate(discountCurve, forecastCurve)`). Idiomatic C# (exceptions, allocation, LINQ); it does not reference
  Hybridizer, so it loads on any host.
- `InFine.QuantFinance.Numerics` holds the allocation-free numerical kernels both sides share: the interpolation
  kernels, `DiscountCurveKernels`, which evaluate a curve stored as flat arrays, and `TridiagonalKernels` (Thomas
  algorithm and tridiagonal product on caller-owned buffers, with an offset and stride for batched systems). It
  references nothing. The host-side `Tridiagonal` wrappers and the `Fdm1dMesher` finite-difference grids (uniform and
  Tavella-Randall concentrated, as QuantLib's `Concentrating1dMesher`) sit beside them.
  Hybridizer transforms these methods because `[Kernel]` code calls them; they need no attribute.
- `InFine.QuantFinance.Models` holds the kernel concepts and references `Numerics`, not `Market`.

Compilation happens on the host, once per pricing:

1. `SimulationGridBuilder` turns a valuation date, a day counter, the product event dates and an optional maximum
   step into a `SimulationGrid`: pillar times from 0, event times exact, gaps split into equal refinement steps, and
   a map from each event date to its pillar index. `new PrecalculatedSchedule(grid.ToTimesArray())` is the kernel
   schedule; `grid.PillarIndex(date)` is the time index a payoff reads.
2. `MarketCompiler.CompileDiscountCurve(curve, grid)` turns an `IYieldCurve` into a `CompiledDiscountCurve`. An
   interpolated curve is copied node for node and evaluated through the same kernels, so the device reproduces the
   host curve exactly; other curves are sampled at the pillars.
3. `CurveDiscounting` and `CurveRate` (in `Models/Concepts`) read the compiled curve: discount factors precomputed
   on the pillars and interpolated at any other time, and as drift the forward over each step,
   `r_k = -ln(P(t_{k+1}) / P(t_k)) / dt_k`, which makes the discounted spot a martingale on the grid.

## Closed-form pricing

`InFine.QuantFinance.ClosedForm` holds the analytic formulas used as references and as risk engines:

- `NormalDistribution`: `Cdf` (Cody erfc, full relative accuracy in the tails), `Pdf` and the AS241 `InverseCdf`.
- `Black76Kernels`: Black (1976) on a forward, the core of everything else. `NormalisedPrice(sign, F, K, v)` with
  `v = sigma sqrt(T)` is the form implied-volatility solvers iterate on; `Price` adds the discount factor and
  `Greeks` returns price, delta, gamma, vega, theta, rho, vanna, volga and dual delta as `out` parameters.
- `BlackScholesKernels`: generalised Black-Scholes-Merton with a dividend yield, expressed as a Black-76 option on
  `F = S exp((r - q) T)`; its Greeks follow from the Black-76 ones by the chain rule, and it adds dividend rho.
- `BlackScholes` and `Black76`: host API taking an `OptionType`, validating arguments and returning an
  `OptionGreeks` struct (conventions for theta, rho and the others are documented on that type).
- `BachelierKernels` and `Bachelier`: the normal model `dF = sigma dW` on a forward that may be zero or negative. The price is
  the intrinsic value plus `|F - K| (-phiTilde(x))`, `x = -|F - K| / (sigma sqrt(T))` and `phiTilde(x) = Phi(x) + phi(x) / x`
  (Mills-ratio continued fraction beyond `x = -4`), accurate in the far wings; Greeks follow the Black-76 layout (`Greeks`,
  `GreeksAt`, `GreeksArray`). The implied volatility (`ImpliedVolatility.Bachelier`, `BachelierKernels.ImpliedVolatility`) is
  Jäckel's normal implied volatility: a rational guess for the root of `phiTilde(x) = -timeValue / |F - K|` and one Householder
  step, a few ulps from the far wing to the money.
- `ShiftedBlack76Kernels` and `ShiftedBlack76`: Black-76 on `F + shift` and `K + shift` (both positive), with price, Greeks
  (those of Black-76 on the shifted inputs) and implied volatility.
- `VolatilityQuote` (`Lognormal`, `ShiftedLognormal(vol, shift)`, `Normal`) gives a volatility the model it is quoted in; the
  Hull-White calibration targets use it to compute their market price (below).

The kernels take the option sign as an `int` (+1 call, -1 put), allocate nothing and never throw. Degenerate inputs
(`T = 0`, `sigma = 0`) give the intrinsic value of the forward instead of NaN. `PriceAt` / `GreeksAt` evaluate one
element of a batch and `PriceArray` / `GreeksArray` are the `[EntryPoint]` loops over them; the per-element methods
use plain arrays, so they can be tested without the Hybridizer runtime. `BlackScholesMertonPrimitive.CallPut`
remains and delegates to the same kernel.

## Algorithmic differentiation (tangent mode)

`InFine.QuantFinance.Arithmetic` (no dependencies) holds forward-mode dual numbers in `AutoDiff`: `Dual` (value and one
tangent) and `Dual4` (value and four tangents in named fields, so a pass yields four first-order sensitivities). Both are
readonly structs with operators and static functions only (arithmetic mixed with `double`, `Exp`, `Log`, `Sqrt`, `Pow`,
`Abs`, `Max`, `Min`, `Sin`, `Cos`), so they stay in registers in a kernel. `Dual4` uses scalar fields rather than a
`fixed` buffer: a fixed buffer needs `unsafe`, cannot be readonly and is indexed through a pointer, which on GPU sends it to
local memory.

Conventions:

- Branches follow the primal: comparisons compare values and return `bool`, so code keeps the control flow it has on
  doubles and the derivative is that of the branch taken.
- Kinks take a one-sided derivative chosen by argument order: `Max`/`Min` return their first argument on a tie and `Abs`
  differentiates `+x` at 0. `Max(S - K, 0)` at `S = K` therefore has derivative 1 (exercised), `Max(0, S - K)` has 0.
- The chain rule keeps an exact zero on a direction whose tangent is zero, even where the derivative is infinite
  (`Sqrt(0)`), so constants never become NaN.
- First order only: gamma and other second-order Greeks need nested duals or, for Monte Carlo payoffs with kinks,
  likelihood-ratio weights; neither is implemented.

Dual counterparts of pricing code sit next to the double code and repeat its operations in the same order, so the value
part is the double result: `DualNormalDistribution` (`Cdf`, `Pdf`, `Erfc`, primal from `NormalDistribution`) and
`BlackScholesDual` (Black-76 and generalised Black-Scholes) in ClosedForm, which references Arithmetic;
`DualLogNormalMath` (the exact log-normal step, a `Dual4` path from given draws with constant or per-step parameters, and
`DiffusePath`, the dual correlated multi-asset path) in `Models/Diffusion`; the `Dual4` overloads of `AsianMath`,
`MultiAssetMath` (basket and best-/worst-of) and `PathwiseGreeks` (discounted European and Asian premiums of a dual path)
in `Payoffs/Equity`. Seeding spot, volatility, rate and dividend yield on the four directions of a `Dual4` path gives the
pathwise Monte Carlo delta, vega, rho and dividend rho in the pricing pass. The pathwise estimator needs a payoff that is
Lipschitz in the inputs (calls, puts, Asians); digitals and barriers need likelihood-ratio or smoothing instead.

The former generic `Real<T, Ops>` / `Condition<T>` abstraction was removed: `Condition<T>` boxed its result through
`object`, which no kernel target supports, and nothing in the solution used it.

## Adjoint (reverse-mode) Greeks

A tangent pass gives four sensitivities, so the cost of all of them grows with the number of inputs. The adjoint gives
every first-order sensitivity of a Monte Carlo price in one backward sweep per path, at a small multiple of the cost of
one valuation whatever the number of inputs (Giles and Glasserman, "Smoking adjoints", Risk, 2006). The adjoints are
written by hand, without a tape, so they stay kernel code: static functions on plain arrays with offsets, no allocation,
no exception, the caller passing the scratch (one range per thread on a device).

Per path: the forward sweep of the model stores what the backward sweep needs and returns the discount factor; a payoff
adjoint returns the discounted payoff `P` and writes `dP/dx` for every log-spot `x` it reads; the backward sweep runs the
steps in reverse, carrying the adjoint of the state, and adds `dP/d(input)` to a gradient accumulator. A kernel lets each
thread accumulate its paths in place and the host divides by the path count.

- Models (`Models/Diffusion`):
  - `LogNormalAdjoint`: one asset with a term structure (volatility, rate and dividend yield per step, unequal steps), so
    the gradient is the delta and the bucketed vegas, rhos and dividend sensitivities: `[0]` spot, `[1 + k]` sigma_k,
    `[1 + n + k]` r_k, `[1 + 2n + k]` q_k. The log-normal step has a unit Jacobian in the state, so the backward sweep reads
    the draws, not the path: `xbar_k = xbar_{k+1} + dP/dx_k`, `dP/dsigma_k += xbar_{k+1} (sqrt(dt_k) z_k - sigma_k dt_k)`,
    `dP/dr_k += (xbar_{k+1} - P) dt_k` (drift and discount factor).
  - `CorrelatedLogNormalAdjoint`: the D-asset diffusion of `CorrelatedLogNormalDiffusion`; the forward sweep stores the
    correlated draws `y = L z`, so the backward sweep is O(D) per step (no Cholesky product). Gradient: D deltas, D vegas,
    D dividend sensitivities, then the rate of each step. The correlation is not differentiated (that needs the adjoint of
    the Cholesky factorisation).
  - `HestonAdjoint`: the full-truncation Euler scheme of `HestonStep`; the Jacobian in `(x, v)` is not the identity, so the
    backward sweep carries both adjoints and reads the stored variances. Gradient: delta, v_0, kappa, theta, xi, rho, rate.
    The kink of `v^+ = max(v, 0)` is differentiated with derivative `1{v > 0}`: at `v = 0` the truncated variance is a
    constant, the convention of duals written `Dual.Max(0.0, v)`, and the only one that stays finite (the other side gives
    `sqrt(v^+)` an infinite derivative).
- Payoffs (`Payoffs/Equity/AdjointGreeks`): European call/put and arithmetic average-price Asian on one asset, arithmetic
  basket and best-/worst-of on D assets, all on log paths in the multi-asset layout and paid at the last pillar.
- Host (`Payoffs/Equity/AdjointMonteCarlo`): `LogNormal`, `CorrelatedLogNormal` and `Heston` take an `AdjointPayoff` handle,
  the model inputs, a path count and a callback that fills the draws of path p (so a bumped run can reuse them), validate
  everything and return a `GradientEstimate`: price and gradient means with their standard errors.

Validity is that of the pathwise estimator: the discounted payoff must be Lipschitz in the inputs. Calls, puts, Asians and
baskets qualify; so do worst-of and best-of options, a minimum or maximum of smooth functions being Lipschitz and
differentiable except where two performances tie, which has probability zero unless two assets are perfectly correlated
with identical parameters. Kinks follow the dual conventions (an intrinsic value of exactly 0 is differentiated as
exercised, a tie goes to the asset seen first), so the adjoint equals the tangent of `Dual4` code on every path, kinks
included. Under Heston the derivative of `sqrt(v^+)` is unbounded near 0, so with the Feller condition violated the samples
of the volatility-parameter sensitivities are heavy-tailed.

Tests (`Payoffs.Tests/AdjointGreeksTests`, `HestonAdjointTests`, Philox paths): adjoint = tangent (each input seeded in turn
on `Dual4` or `Dual` over the same draws) on every path and every input, to 1e-10 (observed 3e-14 for the term structure,
7e-15 for baskets and best-/worst-of, 1e-13 for Heston including about 1000 truncated steps); adjoint = central
bump-and-revalue with common random numbers on smooth (softplus) payoffs to 1e-7 (observed 7e-10 or better); bucketed
vegas, rhos and dividend sensitivities sum to the parallel tangent Greeks of the constant model (1e-14); term-structure
European price, delta and every bucket within 3 standard errors of Black-Scholes with the effective parameters; two-asset
worst-of and exchange Greeks within 3 standard errors of Stulz and Margrabe.

Cost (`benchmarks`, `AdjointGreeksBenchmarks`): arithmetic basket call on D = 20 correlated assets, 50 steps, 1000 paths
per operation, pre-generated draws; valuation is the host reference of the diffusion kernel and the basket payoff, the
adjoint returns the price and all 3 D + 50 = 110 sensitivities, tangent mode seeds four inputs per `Dual4` pass and
recomputes the path for each pass. BenchmarkDotNet 0.15.8 short job, in-process, .NET 8.0.28 Arm64 RyuJIT, Apple M5 Pro:

| Method | Sensitivities | Mean | Ratio |
| --- | ---: | ---: | ---: |
| Valuation | 0 | 4.00 ms | 1.00 |
| Adjoint | 110 | 5.46 ms | 1.36 |
| Tangent, 1 `Dual4` pass | 4 | 6.17 ms | 1.54 |
| Tangent, 10 passes (deltas and vegas) | 40 | 61.80 ms | 15.44 |
| Tangent, 28 passes (all inputs) | 110 | 173.06 ms | 43.23 |

The adjoint costs 1.36 valuations for 110 sensitivities; tangent mode costs about 1.5 valuations per four inputs, so it
passes the adjoint from the fifth input on and grows linearly. On these paths the two gradients agree to 7e-14. No method
allocates (measured with `GC.GetAllocatedBytesForCurrentThread`; the 120 and 320 bytes BenchmarkDotNet reports for the two
longest runs are harness overhead).

Not done: second-order Greeks, correlation sensitivities, likelihood-ratio weights for discontinuous payoffs, and the
device kernels themselves (the cores are kernel-compatible but no `[EntryPoint]` wraps them yet).

## Volatility surfaces

`InFine.QuantFinance.Volatility` is host-only (exceptions, allocation) and builds implied-volatility surfaces in total
variance `w(t, k) = sigma^2 t` on log-forward moneyness `k = ln(K / F(t))`, following Gatheral and Jacquier,
"Arbitrage-free SVI volatility surfaces" (2014):

- `SviRawParameters`: a raw SVI slice with its derivatives in `k`; `SsviParameters` / `SsviSlice`: SSVI with the
  power-law `phi`, and the paper's sufficient no-arbitrage conditions (Theorems 4.1, 4.2 and eq. 4.5).
- `ArbitrageChecks`: the butterfly function `g(k)` and implied density, grid checks for butterfly and calendar
  arbitrage on any `ITotalVarianceSlice`.
- `SviCalibrator`: one expiry, quasi-explicit start (exact constrained linear least squares on an `(m, sigma)` grid)
  then a bounded Levenberg-Marquardt polish in a reparametrisation where every SVI constraint, Lee's wing bound
  included, is a box. `SsviCalibrator`: all expiries at once, with a non-decreasing ATM curve and, by default, the
  eq. 4.5 region, so the result is free of static arbitrage by construction. Both use `Numerics.LevenbergMarquardt`.
- `VolatilitySurface`: `Slice(t)`, `TotalVariance(t, k)`, `ImpliedVolatility(t, K)` and Black-76 prices through
  `ClosedForm.Black76`, on an `IForwardCurve` (constant, or spot with `Market` discount and dividend curves).
  `SviVolatilitySurface` interpolates linearly in total variance at fixed `k` between pillars;
  `SsviVolatilitySurface` interpolates the ATM total variance `theta`, so every expiry is an exact SSVI slice.
  Before the first and after the last pillar the SVI surface keeps the implied volatility flat at fixed `k`
  (`w` proportional to `t`) and the SSVI surface keeps the ATM implied volatility flat (`theta` proportional to `t`).
- `LocalVolatilitySurface`: Dupire local volatility from the implied surface in total-variance form (Gatheral,
  "The Volatility Surface", eq. 1.10), `sigma_loc^2 = (dw/dt) / g(k)` with `g` the butterfly function of
  `ArbitrageChecks`, in `(t, k)` or `(t, S)` through the forward curve. `dw/dt` is `VolatilitySurface.TotalVarianceTimeDerivative`
  (analytic for SSVI and SVI, a central difference otherwise). Calendar or butterfly arbitrage makes the value
  floored, with the cause in `LocalVarianceEvaluation.Flags`; it is never NaN. `SsviThetaInterpolation.MonotoneCubic`
  makes `theta_t` continuously differentiable (monotone, through the origin and the pillars, then a line of the end
  slope) so the local volatility is continuous at the pillars; the default linear `theta_t` makes it jump there.
- `LocalVolatilityTable.Build(local, pillarTimes)` compiles that local volatility, on the host and once per pricing, to a
  flat array `sigma[step * nodeCount + node]`: row `i` is the step `[t_i, t_{i+1}]` evaluated at its midpoint (the surface
  has no local volatility at `t = 0`, and the midpoint is the second-order choice for a volatility frozen over the step),
  the nodes are uniform in `ln S` (default 1024 nodes over the forwards plus or minus 6 at-the-money standard deviations,
  shared by every row). `Models.Concepts.LocalVolatilityGrid : IVolatility` takes that array
  (`new LocalVolatilityGrid(table.Values, table.RowCount, table.NodeCount, table.LnSMin, table.LnSMax)`) and its
  indexer `volatility[lnS, simId, timeIndex]` is `Numerics.UniformGridKernels.LinearFlat`: linear in `ln S`, flat beyond
  the range, no allocation, no exception. `EquityDiffusion` reads the volatility at the log-spot of the start of the
  step, so a local-volatility model needs no change to the diffusion kernel;
  `Models.Diffusion.LocalVolatilityDiffusion<Rate, LogSpot, Brownian, Schedule>` is the registered `ISimulatable` for the
  device (the drift is `r - q`, the discount rate `r`). The grid lives in `Models` and the table in `Volatility`
  because `Models` does not reference `Volatility` (nor `Volatility` the Hybridizer runtime): the table holds plain
  arrays and the two meet through the constructor arguments. The Euler scheme with a frozen volatility has a
  first-order weak error: refine the steps where the smile is steep (short maturities), or extrapolate two step sizes on
  the same Brownian path (see `Test_LocalVolatility` in the coherence tests, which reprices an SSVI surface this way).
- `LocalVolatilityMonteCarlo` is the host-side (Hybridizer-free, so it also runs on arm64) twin of that kernel path: the same
  table, the same `LinearFlat` lookup and the same log-Euler step, with the drift read from the surface's forward curve
  (`ln F(t_{i+1}) / F(t_i)`, so `S / F` is a martingale on the grid). It simulates one path at a time from standard normal
  draws that the caller supplies (pseudo-random, or scrambled Sobol with `Random.BrownianBridge`), allocation-free, and
  `CoarsenNormals` / `CoarsenTimes` give the draws and the times of the grid with every other pillar removed, driven by the
  same Brownian path, for the Richardson combination `2 P_fine - P_coarse`. It lives in `Volatility` rather than next to the
  kernel because `Models` must not reference `Volatility` and `Volatility` must not reference `Random` (the draws come from the
  caller); the coherence tests check that it reproduces `LocalVolatilityDiffusion` to 1.6e-14 in log-spot, and
  `LocalVolatilityMonteCarloTests` reprices the SSVI surface with it (Richardson error below 0.7 bp of implied volatility).

## Finite-difference PDE engines

`InFine.QuantFinance.Pde` solves the Black-Scholes PDE (and, below, the Heston PDE) in `x = ln S`,
`V_t + a V_xx + (r - q - a) V_x - r V = 0` with `a = sigma(t, S)^2 / 2`, on a non-uniform grid, backwards from the payoff to
`t = 0`. It depends on `ClosedForm` (option type, barrier kernels), `Market` (`IYieldCurve`), `Numerics` (the tridiagonal
solver and `Fdm1dMesher`) and `Volatility` (only for the `LocalVolatilities.FromSurface` adapter below; the dependency goes
this way because the surface library must stay free of the pricing engines, and the engines read the surface through one
delegate).

- **Per-step core: `FdmKernels`.** Public static methods on caller-owned arrays, no allocation, no exception, no LINQ:
  `AssembleOperator` (three-point non-uniform stencils for the tridiagonal operator, free ends closed by zero gamma in `S`,
  Dirichlet ends as zero rows), `ThetaStep` (one theta-scheme step, `(I - theta dt L) V_new = (I + (1 - theta) dt L) V_old`, solved
  by `TridiagonalKernels.Solve`), `InterpolateCubic` (value, slope and curvature from the four nodes around a point),
  `ApplyDividend` (the jump `V(t-, S) = V(t+, S (1 - y) - D)` by cubic interpolation), `ProjectExercise` and `ApplyKnockOut`.
  Nothing there reads a delegate, a curve or a list, so the batched GPU pricer below reuses the same arithmetic through the
  offset/stride variants `AssembleOperatorStrided`, `ThetaStepStrided` and `InterpolateCubicStrided` (the methods above call them
  with offset 0 and stride 1). The host code around them (`FdmSolver`, `TimeGrid`,
  `FdmSetup`) builds the time levels, evaluates `sigma(t, S)` and the rates, and calls the kernels in the order of the
  backward roll: step, discrete knock-out, dividends, exercise projection, Dirichlet values.
- **Grid.** `PdeGrid.Create` places the nodes on `[ln S_min, ln S_max]`: with one concentration point it is exactly
  `Fdm1dMesher.Concentrating` (Tavella-Randall, QuantLib's `Concentrating1dMesher`), with several (strike, spot, barrier) the nodes
  equidistribute the sum of the densities that give each point's sinh map; the strike, the spot and the barrier are nodes. The
  default bounds are `+-StandardDeviations` (5) standard deviations of `ln S_T` around the forward of the stock including the
  dividends, widened so that the spot lies at least half a width inside each end; `MinSpot` / `MaxSpot` override them, and a
  continuous barrier is the end of the grid on its side (`PdeOptions`).
- **Scheme.** Theta scheme: Crank-Nicolson with two implicit half-steps (Rannacher) after the payoff and after every event
  (dividend, monitoring date, exercise date) by default, `PdeScheme.ImplicitEuler` as an option. With the damping it is second
  order in space and time on smooth data and Gamma is free of the Crank-Nicolson oscillations at the strike. The rates are
  averaged over each step, `IRateFunction` being flat or the instantaneous forward of an `IYieldCurve`.
- **Exercise.** American exercise is the projection `V = max(V, payoff)` after each step, as in QuantLib; it is first order in time
  (the error of the default 100 steps is a few 1e-3 of the price), so the American price should be read with more steps or by
  Richardson extrapolation. Bermudan exercise applies it on the exercise dates only.
- **Barriers.** A continuous barrier is a Dirichlet end of the grid (rebate for a knock-out); a continuous knock-in is rolled
  with the vanilla value at the barrier recorded on each level, so it holds with a local volatility. Discrete monitoring puts a node
  on the barrier and knocks out the nodes beyond it on each date, the barrier node taking the average of its value and the
  rebate (Pooley-Vetzal-Forsyth); a discrete knock-in is vanilla minus knock-out plus the discounted rebate. A dividend that
  carries the stock through a continuous barrier counts as a hit.
- **Dividends.** QuantLib 1.44's spot model: the quoted stock falls from `S` to `S (1 - y) - D` on the ex-date and the option pays
  on the quoted stock; the volatility applies to that stock. The escrowed model is not implemented.
- **Outputs.** `PdeResult`: price, delta and gamma at the spot (cubic interpolation of the nodal values in `ln S`), theta from the
  PDE (`-(a S^2 V_SS + (r - q) S V_S - r V)` at the spot, zero in the exercise region), the whole `t = 0` solution (`Spots`, `Values`)
  and `ValueAt(s)` for other spots.
- **Local volatility.** `LocalVolatility` is a delegate `(t, S) -> sigma`, evaluated at the nodes on the time levels of the step,
  which is the entry point for a Dupire surface; `LocalVolatilities.TimeDependent` is piecewise linear in time.
  `LocalVolatilities.FromSurface(LocalVolatilitySurface, minimumTime = 1e-3)` is the adapter from the SSVI/SVI local volatility:
  `(t, S) => surface.LocalVolatility(max(t, minimumTime), S)`. The surface needs `t > 0` and the engines evaluate the volatility on
  the time levels of every step, the first of which is `t = 0`, so below `minimumTime` the surface is extended constantly in time.
  That floor is the only approximation of the adapter: it biases a price by an amount of order `minimumTime / T` of the
  local-volatility variance, and a much smaller floor is worse, not better, because the local volatility of an SSVI wing grows
  without bound as `t -> 0` and a coarse time step then samples that spike at the very first level (measured on the
  400 x 800 grid, the 1e-3 floor gives at most 0.2 bp of implied volatility on 0.25-3 year options with |k| <= 0.3 and 1e-5 gives up to 5 bp; the engine's
  own `ReferenceVolatility` reads the volatility at step midpoints and is unaffected). Under the local volatility of an SSVI surface
  with monotone cubic `theta`, European prices reproduce the SSVI implied volatilities within 0.2 bp on 400 time steps x 800 nodes
  (`LocalVolatilitySurfaceTests`), the noise-free counterpart of the Monte Carlo repricing, and agree with QuantLib 1.44's
  `FdBlackScholesVanillaEngine(localVol=True)` over a bicubic `BlackVarianceSurface` to within QuantLib's own interpolation error
  (about 1e-3 of the price, see the `localvol` area of `tools/QuantLibParity`).
- **Heston: `FdHestonVanillaEngine`.** The two-dimensional equation in `x = ln S` and `v`,
  `u_tau = v/2 u_xx + (r - q - v/2) u_x + xi^2 v/2 u_vv + kappa (theta - v) u_v + rho xi v u_xv - r u`, solved on a tensor grid
  (node `(i, j)` at `j * nx + i`): the spot axis is a `PdeGrid` (same domain rules as the 1D engines, with the expected average
  variance as volatility), the variance axis runs from 0 to the largest `E[v_t] + 6 sd[v_t]` (exact moments of the square-root
  process) and is concentrated around `v = 0` and `v0` (`FdHestonOptions.VarianceDensity`). Time stepping is ADI
  (`HestonAdiScheme`): the operator is split in the mixed derivative `F0` (explicit, central differences in both directions), the
  spot direction `F1` and the variance direction `F2` (implicit, each a tridiagonal system per grid line solved by
  `TridiagonalKernels.Solve` with offset/stride on the contiguous or strided lines of the array). Default modified Craig-Sneyd with
  `theta = 1/3`, Hundsdorfer-Verwer (`theta = 1/2 + sqrt(3)/6`), Craig-Sneyd and Douglas as options (In 't Hout and Welfert 2007;
  Haentjens and In 't Hout 2012); the first steps after the payoff are two fully implicit half-steps of the Douglas scheme
  (`DampingSteps`). Boundaries: the value is linear in `S` at both ends of the spot axis; at `v = 0`, which the process reaches
  when `2 kappa theta < xi^2`, the diffusion terms vanish and the row is the convection-reaction equation with the forward
  (upwind) difference, as in QuantLib's `FdmHestonOp`, with no condition imposed; at the top of the variance axis the second
  derivative is dropped and the backward difference is used. The drift of the variance is centred where the cell Peclet number
  allows and upwinded elsewhere. American exercise projects on the whole grid after every step. `HestonPdeResult` reads price,
  delta, gamma and the variance sensitivity (vega) at `(S0, v0)` from the tensor cubic through 4 x 4 nodes.
  Accuracy (100 notional, against the COS price with 4096 terms): second order in time and space when the Feller condition holds
  (3e-4 at 100 steps x 400 x 100 nodes, 8e-5 at 200 x 800 x 200, the spot error being that of the 1D engine); order about 1 when it
  is violated (1e-3 to 2e-3 at 100 x 400 x 100 for a Feller ratio 0.3 to 0.5), and about 1e-2 for a ratio of 0.08 (QuantLib's
  engine is as far off there), because the solution is not smooth at `v = 0` and the boundary row is first order.

- **Batched PDE on the GPU: `FdBlackScholesBatch` and `FdBlackScholesBatchKernels`.** Many European and American vanillas, each with
  its own spot, strike, maturity, volatility, rate, dividend yield and type, priced by the scheme of
  `FdBlackScholesVanillaEngine` (constant coefficients per option; no local volatility, discrete dividends or Bermudan
  exercise). One option is one CUDA thread: the thread runs the whole backward roll (the operator assembled once, then per
  step a copy into the implicit arrays, `ThetaStepStrided`, the American projection) and reads price, delta and gamma at the
  spot with `InterpolateCubicStrided`; the Thomas algorithm is sequential in the node index, so the parallelism is across
  options, not inside a system. *Layout:* the grid (`x`, `s`, `dplus`, `dminus`) and ten work arrays hold node `i` of option `j`
  at `j + i * optionCount` (the offset and stride of `TridiagonalKernels`), so the threads of a warp touch neighbouring words at
  every access; 14 arrays of `nodeCount * optionCount` doubles, about 22 KB per option at 200 nodes, and `HybRunner` copies them
  both ways on each call (split a very large book into several batches). *Grid:* computed on the host per option with the
  engine's code (`PdeGrid.Create` bisects, allocates and calls `Math.Asinh`), so the kernel and the engine solve the same
  discrete problem. *Time levels:* regenerated in the kernel with the expressions of `TimeGrid.Create` (Rannacher half-steps
  included). *Host and device:* `RunOnHost` runs `FdBlackScholesBatchKernels.PriceOption` as plain C# on a contiguous copy of each
  grid (offset 0, stride 1; it matches the interleaved run bit for bit); `RunOnDevice` launches the entry point `Price` through a
  `HybRunner` wrapper. A singular system yields NaN and a non-zero `Status` instead of an exception. On the host the batch agrees
  with the engine to 6.4e-14 on prices of up to 80 (the engine reassembles the operator at every step with the rate
  `(r dt) / dt`, which can differ from `r` in the last bit), so the validation chain is engine (QuantLib parity, closed forms)
  to batch on the host to batch on the device. Europeans also match the Black-Scholes closed form within the engine's error.

The references used by the tests are the Black-Scholes and barrier closed forms, QuantLib 1.44 `FdBlackScholesVanillaEngine` (European
with dividends, American and Bermudan, the American ones on the Richardson limit), and an exact-transition quadrature written for
the tests (`DiscreteBarrierReference`), which prices discretely monitored knock-outs with dividends without a time discretisation.
The Heston engine is compared with the COS pricer of `ClosedForm` and with QuantLib 1.44 `FdHestonVanillaEngine` (equal grids,
fine grids and the Richardson limit of the American price), the 1D and Heston engines also in `tools/QuantLibParity` (`pde` area).

## Portfolio risk: covariance estimation

`InFine.QuantFinance.Risk` is host-side (apart from the full-revaluation kernels below) and works on a T x N matrix of returns (`double[,]`, rows = dates oldest first).
`Returns` builds simple or log returns from prices; `Covariance` has the sample covariance (unbiased or maximum
likelihood), correlation/volatility conversions and annualisation; `EwmaCovariance` is the RiskMetrics recursion
(`lambda = 0.94`, zero-mean, started at the first outer product or seeded from a warm-up window) usable one return
vector at a time or in batch with identical results; `LedoitWolf` shrinks the sample covariance towards constant
correlation (Ledoit and Wolf, "Honey, I shrunk the sample covariance matrix", 2004) or towards a scaled identity
(Ledoit and Wolf, JMVA 2004) and returns the optimal intensity with the sample and target matrices.

The dense linear algebra they need lives in `Numerics` and is host-only too (not for kernels): `Matrix` helpers,
`SymmetricEigen` (cyclic Jacobi, O(n^3) per sweep, intended for n up to a few hundred), `Cholesky` (plain with failure
detection, pivoted rank-revealing, and `Robust`, which repairs an indefinite input first), and `NearestMatrix`
(nearest positive semi-definite matrix by eigenvalue clipping; nearest correlation matrix by Higham's alternating
projections with Dykstra's correction, 2002).

## Portfolio risk: Monte Carlo VaR by full revaluation

`FullRevaluationEngine` (in `InFine.QuantFinance.Risk`) simulates M correlated market scenarios over a horizon and
reprices every position of a portfolio in each of them; VaR and ES are then `HistoricalRisk` measures of the simulated
P&L, and `MonteCarloVarResult.Decompose` is `HistoricalRisk.Decompose` over the M x N per-unit P&L matrix with the
quantities as positions (P&L is linear in the quantities, so the Euler allocation holds for options too).

- Risk-factor model: F factors with a level and a kind. `LogNormal` (spots): `X = X0 exp(x - v/2)`, a martingale;
  `SimpleReturn`: `X = X0 (1 + x)`, which makes a linear book exactly delta-normal; `Additive` (implied volatilities,
  a flat rate): `X = X0 + x`. The moves `x` are normal with covariance `Horizon * covariance`, the per-period covariance
  of the moves in the units their kind implies (sample, EWMA or Ledoit-Wolf estimate). Zero-variance factors are held constant, which
  is how a fixed volatility or rate is expressed; the others are factorised by `Cholesky.Robust`.
- Instruments: linear spot positions and Black-Scholes-Merton European options (vol and rate read from factors,
  constant dividend yield), with expiries optionally shortened by `TimeDecay` years so that the P&L includes theta.
- Kernel layer (`FullRevaluationKernels`): structure of arrays, one unit of work per scenario. `GenerateScenario`
  draws `z_j` from the Philox counter (seed, path = scenario, stream; words 2j and 2j+1, inverse CDF) or from scrambled
  Sobol point `s`, dimension `j`, correlates them in place with the row-major lower Cholesky factor and maps them to
  levels in a per-worker scratch row; `RevalueScenario` loops over the instruments with `BlackScholesKernels.Price` and
  writes `pnl[s]` and optionally `instrumentPnl[i * M + s]`. The cores take plain arrays, so the host runs them
  directly on any machine; `SimulateScenarios` is the grid-stride `[EntryPoint]` (one scratch row per thread).
- Execution: the host cuts the scenario range into chunks run sequentially or with `Parallel.For`. Every scenario is a
  pure function of its index, so the results are bit-identical for any chunking. `FullRevaluationBatch` exposes the
  flat kernel arguments for a device launch (`HybRunner.Cuda(binary).SetDistrib(grid, block).Wrap(new
  FullRevaluationKernels()).SimulateScenarios(...)`); that path is covered by a `GpuFact` test only.

### Scenario stress tests

`StressTestEngine.Run(portfolio, factors, scenarios)` (same assembly) reprices the book deterministically under named
scenarios with the same kernel function as the Monte Carlo engine (`FullRevaluationEngine.RevalueUnitPnl`), so there is
one pricer. A `StressShock` has a mode (`Relative` x(1+s), `Absolute` +s, `LogReturn` x e^s, `Set` =s) and targets one
factor by name or every factor of a `RiskFactor.Group` ("equity", "vol", "rates"...). A factor-specific shock overrides
the group shock for that factor; duplicates and unknown factor names throw, a group without members is a no-op.
`StressScenario.TimeDecayYears` shortens option expiries (no shock + decay = theta; nothing = exactly 0). Attribution is
one-at-a-time: each shock alone (with the decay kept) minus the decay-only P&L, plus a time-decay line, plus an
`Interaction` remainder so that contributions and interaction sum to the total. `StressScenarioLibrary` holds a few
generic, explicitly illustrative scenarios (not calibrated to historical dates). `ReverseStress` scales a shock direction
(64-step scan then bisection) until a loss threshold is hit.

## Portfolio construction: risk parity and risk budgeting

`InFine.QuantFinance.Portfolio` is host-side and builds on `Risk` (covariances) and `Numerics` (Cholesky).
`RiskParityOptimizer.Solve(covariance, budgets)` returns the long-only weights whose relative risk contributions equal
the budgets (`EqualRiskContribution` for `b_i = 1/n`), through the convex formulation of Spinu (2013):
`min 1/2 y'Sigma y - sum b_i ln y_i` over `y > 0`, then `w = y / sum y`. The default is damped Newton (Cholesky of
`Sigma + diag(b/y^2)`, backtracking that keeps `y > 0`): 5 to 15 iterations whatever the size and conditioning.
Cyclical coordinate descent (Griveau-Billion, Richard and Roncalli, 2013) is implemented too, as the fallback when Newton
stalls and as an independent cross-check; it is O(n^2) per sweep but converges linearly and slowly for highly correlated
assets. The weights do not depend on the scale of the covariance. A covariance that is not positive semi-definite is rejected.

`RiskBudgeting` holds the naive baselines (`InverseVolatility`, `InverseVariance`), the contribution report and
volatility targeting. `Contributions` uses the conventions of `ParametricRisk.Decompose`: marginal `(Sigma w)_i / sigma_p`,
absolute `w_i x marginal_i` (sums to `sigma_p`), relative `absolute / sigma_p` (sums to 1; equal to component VaR over total
VaR in the delta-normal decomposition). `VolatilityTargetLeverage` / `ScaleToVolatility` scale weights to a target
volatility (an optional leverage cap), in the same period units as the covariance; financing costs are not modelled.

## Portfolio construction: mean-variance optimisation

`QuadraticProgramSolver` (same assembly) solves dense strictly convex QPs `min 1/2 x'Qx + c'x` subject to `Ax = b`,
`Gx <= h` and bounds, by the Goldfarb-Idnani dual active-set method (1983): start at the unconstrained minimiser, add
the most violated constraint, keep the multipliers dual feasible, update `J = L^-T Q_A` and the triangular `R` with
Givens reflections (O(n^2) per active-set change). It was preferred to ADMM (OSQP) because it ends on an exact KKT point,
needs no phase 1, and detects infeasibility as an unbounded dual step; the final `x` and multipliers are recomputed from
the factorisation of the final active set. The result carries multipliers in the convention
`Qx + c + A'y + G'z - zl + zu = 0`, the active set, the iteration count and a status (`Optimal`, `Infeasible`,
`NotConvex`, `MaxIterationsReached`). A semi-definite `Q` (sample covariance with more assets than dates) gets a ridge
`1e-10 max(diag Q)`, increased tenfold until the Cholesky pivots clear `1e-12 max(diag Q)`, and reported; linear
programmes (`Q = 0`) are out of scope.

`MeanVarianceOptimizer(mu, Sigma, PortfolioConstraints)` builds on it. Constraints: a budget (default fully invested),
bounds (`LongOnly`, `Box`, `ActiveBounds` around a benchmark) and `LinearConstraint`s (group / sector caps, any
`L <= a'w <= U`). Requests: `MinimumVariance`, `MinimumVarianceForTargetReturn`, `MaximumUtility(lambda, benchmark?)`
(`max mu'a - lambda/2 a'Sigma a` on weights or active weights), `MaximumReturn`, `MaximumReturnForTargetVariance`,
`MinimumTrackingError`, `MaximumActiveReturnForTrackingError`, `MaximumSharpeRatio(r_f)` and `EfficientFrontier(k)`
(k target returns equally spaced from the minimum-variance to the maximum-return portfolio). Three techniques recur:

- The utility is solved as `min 1/2 a'Sigma a - t mu'a` with `t = 1/lambda`; its solution path is piecewise affine in
  `t`. The maximum return (a linear programme) is the last, constant piece, found by walking `t` up by decades until two
  solutions share active set and weights; among tied maximisers it is the one of minimum variance.
- Risk targets (variance or tracking error) bracket `t`, bisect until both ends share an active set, then solve the
  quadratic `variance(t) = target` on that affine piece, so the target is met to rounding.
- The maximum Sharpe ratio uses the homogenisation `y = kappa w`: `min y'Sigma y` with `(mu - r_f)'y = 1`, every
  constraint rewritten with `kappa = 1'y / budget` on the right-hand side, `kappa >= 0`, then `w = y / kappa`. It is exact
  for linear constraints when some feasible portfolio beats `r_f` (otherwise `Infeasible`).

Infeasible constraints, unattainable targets and an unbounded return are statuses with a message, not exceptions;
malformed input (dimensions, non-finite or asymmetric data) throws.

## Time series: performance statistics and GARCH

`InFine.QuantFinance.TimeSeries` is host-side and builds on `Risk` (`Returns` for returns from prices, `HistoricalRisk` for
VaR / ES) and `Numerics` (BFGS, finite differences, Cholesky).

`PerformanceStatistics` works on simple periodic returns and takes the annualisation factor explicitly (`Periodicity` holds the
usual constants). Geometric annualised return `prod(1+r)^(k/n) - 1`; volatility `sd sqrt(k)`; Sharpe `mean(r - rf/k) / sd sqrt(k)`;
Sortino with the target downside deviation `sqrt(mean(min(r - mar/k, 0)^2))` over all observations; drawdown `1 - W_t / max W_s`
as a non-negative fraction, with peak, trough and recovery positions (`MaxDrawdown` on returns, `MaxDrawdownOfLevels` on prices);
Calmar, hit ratio, rolling mean / volatility / Sharpe (NaN until the window is full, aligned on the last observation), and a
`HistoricalVarEs` passthrough. Variance, skewness and excess kurtosis come in two conventions, `Population` and `SampleAdjusted`
(divisor `n-1`, Fisher-Pearson `G1`, `G2`: the Excel / pandas values, the default).

`Garch11` fits `sigma^2_t = omega + alpha eps^2_{t-1} + beta sigma^2_{t-1}` by maximum likelihood with normal or unit-variance
Student-t innovations, a constant mean (estimated or zero), optional variance targeting and a choice of `sigma^2_1` (sample
variance or exponentially weighted backcast). The constraints `omega > 0`, `alpha, beta >= 0`, `alpha + beta < 1`, `nu > 2` are removed
by a reparametrisation (`omega = v e^u`, persistence and share through logistic maps, `nu = 2 + e^u`), so the optimiser works in R^n
and cannot leave the feasible set; boundary solutions are limits `u -> +/-infinity` and are reported by `AtBoundary`. The optimiser is
`Numerics.Bfgs`, a BFGS quasi-Newton method with a strong-Wolfe line search and central-difference gradients, started from three
(alpha, beta) points; it was chosen over Levenberg-Marquardt (a likelihood is not a sum of squares) and Nelder-Mead (slow beyond a few
parameters, no gradient test). Standard errors invert the central-difference Hessian of the log-likelihood (`Numerics.FiniteDifferences`,
steps relative to each parameter); the Bollerslev-Wooldridge sandwich is available. Forecasts use `v + (alpha+beta)^(h-1)(sigma^2_{T+1} - v)`
and the annualised volatility term structure averages them in closed form; `Simulate` draws seeded paths from its own xoshiro256**
generator so that results do not depend on the .NET version. The log-likelihood is checked against a stand-alone Python implementation
(`TimeSeries.Tests/reference/garch_loglik.py`).

## Backtesting

`InFine.QuantFinance.Backtesting` builds on `Portfolio`, `Risk`, `TimeSeries`, `Random` (Philox) and `ClosedForm`.
Its two kernel classes are `BacktestKernels` and `DeltaHedgeKernels`.

- `DeltaHedge` tracks cash and shares for a written European option on an equally spaced ex-dividend spot grid.
  Its single-path ledger and batch simulation share the same funding, dividend, trade and settlement arithmetic.
  The [discrete hedge example](https://github.com/infineco/quant-finance-library/tree/develop/samples/DiscreteDeltaHedge)
  compares three grids using the same daily increments.
- Data: `ReturnPanel` holds T x N simple returns with the end date of each period (`DateOnly`) and an optional per-period cash
  return; `FromPrices` builds it from (T+1) x N prices. It is immutable and copies its inputs.
- No look-ahead: the decision for period `t` is taken at the close of period `t - 1` and earns row `t`. An `IStrategy` receives a
  `StrategyContext` whose `ReturnWindow` holds rows `0 .. t-1` only; every accessor (`[t, i]`, `Date`, `CashReturn`, `Tail`)
  checks the row and throws `ArgumentOutOfRangeException` beyond it, and the panel itself is not reachable from the window.
  A strategy returns target weights or null (hold). Built-ins: buy-and-hold, constant mix, inverse volatility, equal risk
  contribution / risk budgets (`RiskParityOptimizer`) and minimum variance (`MeanVarianceOptimizer`, long-only by default), the
  last three on a rolling `CovarianceEstimator` (sample, Ledoit-Wolf constant correlation or EWMA over the last `Lookback` rows).
- Engine: `RebalanceSchedule` (every k periods from the start, explicit period indices, or calendar: after the last observation
  of each week / month / quarter / year). Holdings are kept in money: a target is traded against the pre-trade value, purchases,
  sales and costs (`bps x notional + fixed x trades`, trades under a relative tolerance skipped) go through cash, so the cash
  residual absorbs the costs; holdings drift between rebalances, cash earns the cash return (negative cash borrows at it), an
  optional cap scales targets down to a gross exposure. The result has values, net returns, post-trade weights, cash weight,
  gross and net exposure, turnover (traded notional / value) and costs per period; statistics are `PerformanceStatistics` on the
  net returns.
- Bootstrap: stationary block bootstrap (Politis and Romano, 1994) with mean block length L (`L = 1` is the i.i.d. bootstrap);
  row `I_s` of path `p` uses Philox block (seed, s, p, stream), so each path is a pure function of its index and results are
  bit-identical for any chunking. `StationaryBootstrap.RunConstantMix` evaluates constant mix inside the kernel core
  (`BacktestKernels.EvaluateConstantMixPath`: flat arrays, one holdings scratch row per worker, Welford moments and drawdown
  on the fly; `SimulateConstantMixPaths` is the grid-stride `[EntryPoint]`); `StationaryBootstrap.Run` takes any strategy and runs
  the engine on each materialised history, host-only because the optimiser-based strategies allocate and throw. The engine and
  the kernel share `BacktestKernels.Rebalance` / `Grow`, so the two runners agree exactly on wealth, drawdown and turnover.

## Short-rate model: one-factor Hull-White

`dr = (theta(t) - a r) dt + sigma dW`, fitted exactly to an initial curve through the decomposition `r = x + phi`:
`dx = -a x dt + sigma dW`, `x(0) = 0`, `phi(t) = f(0, t) + sigma^2 B(0, t)^2 / 2` with `B(t, T) = (1 - e^{-a (T - t)}) / a`. Neither
the prices nor the simulation differentiate the forward curve (`theta` is only reported).

- Analytic (`ClosedForm`): `HullWhiteKernels` holds the kernel-compatible cores (allocation-free, NaN instead of exceptions):
  `ln P(t, T | x)`, zero-coupon bond options as Black-76 on the forward bond with `sigma_P = B(T, S) sqrt(sigma^2 (1 - e^{-2aT}) / (2a))`,
  caplets/floorlets as bond puts/calls, and coupon-bond options and swaptions by Jamshidian's decomposition, the critical state
  found by a bracketed Brent iteration on the monotone bond price. `HullWhite` is the validating host API on a curve given as
  `P(0, t)` and `f(0, t)` functions (an `IYieldCurve`'s methods, or a `CompiledDiscountCurve`), with caps/floors on period
  arrays; `HullWhiteCalibrator` fits `(a, sigma)` or `sigma` alone to swaption or cap prices (targets quoted by a Black volatility or by a
  `VolatilityQuote`: lognormal, shifted lognormal or normal)
  with `Numerics.LevenbergMarquardt` on relative price errors.
- Two curves: `HullWhite.WithForecastCurve` projects a floating index (Euribor) on a second curve while the short rate stays on the discount
  (OIS) curve, with a deterministic ratio `rho = (F(S) / F(E)) (D(E) / D(S))` of forecast to discount forward factors per period. A Euribor coupon
  is then worth `rho D(t, S) - D(t, E)`: caplets are `(1 + tau K)` bond puts of strike `rho / (1 + tau K)` (`CapletWithBasis`), and a swaption is
  the option on a signed bond portfolio, priced by Jamshidian's decomposition with signed weights (`BondPortfolioOption`: unique root of
  `sum w_j P(T_e, t_j; x)`, one Black-76 term per time, numeraire the earliest bond). The `Index*` methods and the `IndexSwaption` / `IndexCap`
  targets are these; the single-curve methods are unchanged and are the `rho = 1` case. QuantLib 1.44's Jamshidian and analytic cap engines
  always use `rho = 1`: see `tools/QuantLibParity` (`hwdual`).
- Monte Carlo (`Models`): `CompiledHullWhite` reduces the model on a grid (starting at 0) to flat arrays. `(x(t_{k+1}),
  int_{t_k}^{t_{k+1}} x ds)` given `x(t_k)` is Gaussian with known means, variances and covariance `sigma^2 B(dt)^2 / 2`, so each step
  is drawn exactly from two independent normals through the 2x2 Cholesky factor (`HullWhiteStep`). The discount factor
  `D(0, t_k) = P(0, t_k) exp(-V(t_k)/2 - I(t_k))` has `E[D] = P(0, t_k)` on any grid, a single step included. `HullWhiteModel<Brownian>`
  is the kernel writing `x` and `ln D` per path and pillar; `HullWhiteDiscounting : IDiscounting` and `HullWhiteRate : IRate` read
  them, so existing payoffs and diffusions run on stochastic rates. On a step, `HullWhiteRate` is the average short rate
  `ln(D_k / D_{k+1}) / dt` (the stochastic analogue of `CurveRate`); off the grid both readers condition on the last pillar
  (`D(0, t_k) P(t_k, t | x_k)`, `x_k e^{-a (t - t_k)} + phi(t)`).

## Multi-asset diffusion, baskets and autocallables

Correlated assets are simulated by correlating independent normals with a Cholesky factor, then taking the usual exact log-normal step per asset.

- Correlation (`Models/Concepts`): `CholeskyCorrelation.FromCorrelation` (host) validates a correlation matrix (symmetry, unit diagonal,
  to `Tolerance = 1e-12`) and returns the row-major lower factor `L[i * D + j]`. A positive definite matrix gets the plain Cholesky
  factor; a singular but valid one (perfect correlation, a repeated asset, a rank-deficient factor model) gets the unpivoted
  semi-definite factor, where a zero pivot leaves a zero column, so two perfectly correlated assets are driven by the same draw.
  An indefinite matrix throws unless `repairIndefinite: true`, which goes through `Cholesky.Robust` (eigenvalue clipping) and reports
  `Repaired` and the Frobenius `Adjustment`. `Independent(D)` is the identity factor. The kernel side is `Component` and
  `CorrelateInPlace`: allocation-free, no exceptions, lower triangle only. The former `GaussianCopula` / `ICorrelator` in `Random`
  were removed (they had no factor); `CholeskyCorrelation` lives in `Models` because the diffusion calls it and `Models` does not
  reference `Random`.
- Diffusion (`Models/Diffusion`): `CorrelatedLogNormalDiffusion<Rate, LogSpot, Brownian, Schedule>` has per-asset constant volatility and
  dividend yield and a drift rate read from `Rate`. Layout: asset `d` at pillar `t` is column `t * D + d` (time-major, asset-minor),
  so with the structure-of-arrays rule consecutive simulations stay contiguous for every (pillar, asset); the spot is an ordinary
  `ILogSpot` with `(steps + 1) * D` columns and the Brownian an `IBrownian` with `steps * D` columns. Each step draws
  `y = L z` and applies the exact step `ln S + (r - q - sigma^2/2) dt + sigma sqrt(dt) y` (`CorrelatedLogNormalMath.LogStep`;
  `DiffusePath` is the Hybridizer-free host reference with the same operations in the same order). Registered for `ConstantRate` and
  `CurveRate` on `ArrayDoubleSpot`, `ArrayBrownian`, `PrecalculatedSchedule`.
- Payoffs (`Payoffs/Equity`): `MultiAssetOptions.cs` has `BasketOption` (weighted arithmetic basket of performances `S_d(T)/reference_d`, or
  geometric; negative weights allow spread options), `RainbowOption` (best-of / worst-of call or put) and `WorstOfDownAndInPut`
  (pays `max(K - W(T), 0)` if the worst performance was at or below the barrier at a monitoring pillar; maturity only gives a European
  barrier). `Autocallable` is a worst-of note with Phoenix and Athena features: coupon barrier per date (Athena is coupon barrier =
  autocall barrier with memory, Phoenix has a lower coupon barrier), optional memory of missed coupons, autocall barrier per date,
  and a knock-in capital-protection barrier monitored at chosen pillars. To keep vector lanes in step the kernel has no early exit: an
  `alive` flag (1 until redeemed) weights each cash flow instead of a `break` (`AutocallMath`, Hybridizer-free and shared with the
  tests). Each path returns the discounted sum and the index of its redemption date; the host `AutocallSummary` derives price,
  standard error, redemption probability per date and expected life.
- References (`ClosedForm`): `MultiAssetKernels` has Margrabe's exchange option, Stulz's min/max options on two assets (puts by parity
  from the exchange option) and the geometric basket option (`GeometricBasketLogMoments`, `GeometricBasketPrice`), the control variate
  of the arithmetic basket. `BivariateNormalDistribution.Cdf` is the Drezner-Wesolowsky/Genz bivariate normal used by Stulz.

## Longstaff-Schwartz

`InFine.QuantFinance.LongstaffSchwartz` prices American options by least-squares Monte Carlo. Over simulated
paths it works backwards in time: it regresses the discounted continuation cash flows on a function of the spot
(a quadratic univariate regressor is provided) over the in-the-money paths, and exercises where the immediate
payoff exceeds the fitted continuation value. The sums needed for the regression are accumulated through the
executor's reductions, so the algorithm is the same on every executor. American call and put cash-flow sources
are included. The 2016 benchmark material is under `research/`.

`MultiFactorLongstaffSchwartz` is the host-side generalisation to several state variables and assets (CPU only; the GPU path stays
on the quadratic univariate regressor). The regression basis is `PolynomialBasis` (monomials of total degree at most p in the
spots, optionally plus the exercise value), fitted per exercise date on the in-the-money paths by Householder QR
(`MultiFactorRegressor`, variables standardised by default so that spots of order 100 do not ruin the conditioning). Paths are a
`MultiAssetPaths` (structure-of-arrays, asset d at date t in column `t * D + d`), simulated by
`MultiAssetPaths.SimulateBlackScholes` with `CorrelatedLogNormalMath` and `CholeskyCorrelation`; the exercise value is an
`IMultiAssetCashFlowSource` (`MaxCallCashFlow`, `BasketCashFlow`). `Train` then `Value` on independent paths gives a low-biased
estimate; `Price` is the original in-sample estimator. A GPU version would reduce the Gram matrix and right-hand side of a
fixed-maximum-size basis the way `QuadraticUnivariateRegressorStruct` reduces its 3 x 3 system, with the conditioning cost of the
normal equations.

## Excel add-in

`InFine.QuantFinance.Excel` is an Excel-DNA add-in exposing closed-form pricing, implied volatility, dates, curve
bootstrapping and SVI fitting as `QF.*` worksheet functions. All logic lives in the cross-platform
`InFine.QuantFinance.Excel.Core` (argument coercion, a versioned object cache whose handles change when an object is
replaced, the function implementations), which is unit-tested on any OS; the `net8.0-windows` shim only declares the
functions and maps error sentinels to Excel errors. See [excel.md](excel.md).

## Open-core target split (direction, not current state)

The intended direction is an open-core model:

- Open: the host API (concepts, models, payoffs, pricers) and a pure .NET backend (sequential and
  multi-threaded executors).
- Commercial: the Hybridizer backends (CUDA and AVX generation and their tuned executors).

Today the repository is a single set of projects that mixes both, and the library is MIT-licensed (see [LICENSE](../LICENSE)). The
split above is a goal for the restructuring, not something already implemented.
