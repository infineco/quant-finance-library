# InFine.QuantFinance compared with QuantLib and FinancePy

Which library can price the trade, and which results have we checked independently?
This comparison covers [InFine.QuantFinance (QFL) at 7b376b2](https://github.com/infineco/quant-finance-library/tree/7b376b2529cdc020be35f0933f6e7850c7d0db73),
[QuantLib 1.44](https://github.com/lballabio/QuantLib/tree/v1.44/ql) and
[FinancePy at 8afc72a2](https://github.com/FinancePy-Org/FinancePy/tree/8afc72a2b527e5380a62bc6a9a8a56f587c63060/financepy).
The reference versions match the two comparison tools in this repository.

## At a glance

| If you need to… | Where to start | What to check first |
| --- | --- | --- |
| Build EUR or USD curves and explain a swap valuation | All three support curve construction and swap pricing. QFL reports signed cash flows and quote-level DV01. | Calendar, fixing history, discount and projection curves |
| Price callable bonds or Bermudan swaptions | All three offer interest-rate trees. QFL uses one-factor Hull–White. | Exercise dates, coupon timing and tree refinement |
| Build a cross-currency curve, strip caplets or price CMS coupons | QuantLib has dedicated tools for all three. FinancePy also offers cross-currency products and caplet stripping. | A trade pricer alone cannot bootstrap a curve. |
| Prototype FX exotics or credit baskets in Python | FinancePy exposes product classes for both. QuantLib has additional engines, including experimental credit models. | QFL covers vanilla FX and single-name CDS. |
| Run a portfolio optimisation, stress test or strategy backtest in .NET | QFL combines portfolio, risk and backtesting modules with selected CUDA kernels. | Measure end-to-end time at the intended batch size. |

**How to read the tables.** Each cell describes a concrete capability. **—** means no dedicated implementation
was identified in the reviewed source. An example, a building block and a full product are distinguished explicitly.
QuantLib coverage includes C++ features that may be absent from its Python bindings.
The **Checks** column lists selected numerical comparisons in QFL. **Q** names a QuantLibParity area.
**F** names a FinancePyParity area and its number of comparisons. A blank check does not imply a missing product.
See [how the checks work](#numerical-evidence) for limits and exceptions.

## Dates, curves and swaps

See the [QFL market model](architecture.md#host-market-model-and-compilation-to-kernels),
[QuantLib curve helpers](https://github.com/lballabio/QuantLib/tree/v1.44/ql/termstructures/yield)
and [FinancePy curve builders](https://github.com/FinancePy-Org/FinancePy/tree/8afc72a2b527e5380a62bc6a9a8a56f587c63060/financepy/market/curves).

| Feature | QFL | QuantLib | FinancePy | Checks |
| --- | --- | --- | --- | --- |
| Calendars | TARGET, NYSE, London, US government securities, weekends and joint calendars | Broad country and exchange coverage | Country and financial-centre calendars, including TARGET, London and New York | Q `market`, `overnight` |
| Schedules and accruals | Forward and backward schedules, stubs, end of month, ACT/ACT variants, 30/360 variants, Business/252 | Additional market-specific rules and day counts | Schedules, day counts and business-day adjustments | Q `market` |
| Deposits, FRAs and swaps | Piecewise bootstrap with linear, log-linear and monotone cubic interpolation | Piecewise curves with instrument helpers and multiple interpolators | `IborSingleCurve`, deposits, FRAs and swaps | Q `market` |
| Overnight coupons and OIS | €STR and SOFR, lookback, lockout, observation shift, OIS bootstrap | Overnight indices, compounded coupons, OIS helpers | OIS swaps, OIS basis swaps and `OISCurve` | Q `overnight`, `ois` |
| Multiple curves | Euribor projection on €STR discounting, tenor basis swaps | Exogenous discount curve and basis helpers | `IborDualCurve` and IBOR basis swaps | Q `multicurve` |
| Quote DV01 | Rebuild discount and projection curves after individual or simultaneous bumps | Reprice after bumping quotes linked to curve helpers | Par-rate risk reports and curve shockers | Q `multicurve`, F `dv01` 14 |
| [Swap cash flows](swap-cash-flow-report.md) | Signed amounts, accruals, rates, discount factors and PV by payment | Leg cash flows, coupon inspectors and discounted leg values | Fixed and floating leg payment and valuation details | F `swap` 72 |
| Short-rate futures | — | Futures and overnight index futures helpers | IBOR futures, convexity adjustment and OIS futures | |
| Cross-currency basis | — | Swaps and experimental curve helpers | Fixed/float, float/float and basis swaps | |
| Parametric bond curves | — | Fitted bond discount curves, Nelson–Siegel and Svensson | Bond curve fits and parametric discount curves | |
| CMS and range accruals | — | Dedicated coupons and pricers | — | |

The `multicurve` checks include off-pillar prices, annuities and quote bumps. The `swap` checks go down to
individual payments. A correct aggregate NPV can hide two offsetting coupon errors.

## Bonds, rate models and volatility

| Feature | QFL | QuantLib | FinancePy | Checks |
| --- | --- | --- | --- | --- |
| Fixed, floating and zero-coupon bonds | Clean and dirty prices, yield, duration, convexity and spread analytics | Fixed, floating, zero-coupon and amortising bonds | `Bond`, `BondFRN` and `BondZero` | Q `market` |
| [Callable and puttable bonds](callable-fixed-rate-bonds.md) | Fixed coupons, dated calls and puts, Hull–White rollback | Experimental callable bond and tree engines | `BondEmbeddedOption` and short-rate trees | F `bond` 6 |
| Convertible bonds | — | Convertible bonds with binomial engines | `BondConvertible` and equity tree | |
| Rate options | Black-76, shifted Black and Bachelier, Greeks and implied vols | Black and Bachelier formulae and pricing engines | Black, shifted Black and Bachelier models | Q `closedform`, `ratesvol` |
| Hull–White | One factor, bond options, caps, floors, European swaptions, calibration and simulation | Analytic, lattice and finite-difference engines | `HWTree`, caps, floors and swaptions | Q `models`, `ratesvol` |
| Discount and projection curves in Hull–White | Deterministic forward basis in the model payoff | Dual-curve market targets. Jamshidian and analytic cap engines omit this basis. | Dual-curve swaps. Equivalent model treatment unverified. | Q `hwdual` |
| [Bermudan swaptions](hull-white-tree.md) | Recombining trinomial tree with exact event dates | Tree and finite-difference swaption engines | `IborBermudanSwaption` and short-rate trees | F `bermudan` 4 |
| Other rate models | — | Black–Karasinski, CIR, G2++, GSR and market models | Black–Karasinski and Black–Derman–Toy trees, G2++, CIR simulation and LMM Monte Carlo | |
| [SABR](sabr.md) | Fixed-beta batch calibration. Black, shifted Black and beta-zero normal quotes | SABR, no-arbitrage SABR and ZABR | Black, shifted and normal SABR | Q `sabr`, F `sabr` 54 |
| Volatility term structures | Individual smile fits | Swaption matrices and cubes, optionlet stripping | Swaption volatility surface and caplet volatility curve | |

For example, fitting SABR independently at several expiries does not specify how to interpolate a swaption
volatility cube. A user of QFL supplies the expiry and tenor for each fit and manages interpolation separately.

## Equity derivatives and volatility

See the [QFL pricing engines](architecture.md#closed-form-pricing),
[QuantLib engines](https://github.com/lballabio/QuantLib/tree/v1.44/ql/pricingengines)
and [FinancePy equity products](https://github.com/FinancePy-Org/FinancePy/tree/8afc72a2b527e5380a62bc6a9a8a56f587c63060/financepy/products/equity).

| Feature | QFL | QuantLib | FinancePy | Checks |
| --- | --- | --- | --- | --- |
| European vanillas | Black–Scholes–Merton, analytic Greeks and implied volatility | Analytic engines and implied volatility | Black–Scholes analytics and implied volatility | Q `closedform` |
| European digitals | Cash-or-nothing and asset-or-nothing calls and puts | Binary payoffs and analytic European engine | Equity digital options and digital pricing functions | Q `digitals`, F `digital` 36 |
| American exercise | Finite differences and Longstaff–Schwartz | Trees, finite differences, regression, Barone–Adesi–Whaley and Bjerksund–Stensland | Trees, finite differences, regression and analytic approximations | Q `pde`, `models` |
| Barriers | Single barriers, analytic, Monte Carlo and finite differences | Single, double and partial-time barriers | Equity and FX barriers, touch options | Q `closedform`, `models`, `pde` |
| Asians | Geometric formulas and arithmetic Monte Carlo with known fixings | Geometric engines, arithmetic simulation and approximations | Geometric, Curran, Turnbull–Wakeman and Monte Carlo | Q `closedform`, `models`, F `asian` 12 |
| Lookbacks | Fixed and floating strikes | Continuous and partial lookback engines | Fixed and floating equity and FX lookbacks | Q `closedform`, `models` |
| Multiple assets | Margrabe exchange, Stulz min/max, geometric baskets, rainbow and worst-of payoffs | Exchange, basket, Stulz and Kirk spread engines | Basket and rainbow options | Q `closedform`, `models` |
| Autocallables | Monte Carlo payoffs | Path-dependent payoff framework | `EquityAutocallable` simulation | |
| Chooser, compound and cliquet options | — | Dedicated instruments and analytic engines | Dedicated equity products | |
| Heston | Fourier cosine pricing, calibration, simulation and 2D PDE | Analytic and COS engines, calibration, Monte Carlo, PDE and model variants | Fourier pricing, volatility smiles and Monte Carlo | Q `models`, `pde` |
| [Merton jumps](merton-jump-diffusion.md) | European calls and puts, batched Poisson mixture | `Merton76Process` and jump-diffusion engine | `MertonJumpDiffusion` | Q `closedform`, F `merton` 18 |
| Bates and variance gamma | — | Both models and pricing engines | — | |
| Variance swaps | Realised variance simulation and replication from an option strip | Monte Carlo and replication engines | Equity and FX variance swaps | Q `models`, F `variance` 2 |
| SVI and SSVI | Slices, fitted surfaces and static arbitrage checks | Experimental SVI smile sections | SVI and SSVI surface calibration | Q `misc` for SVI |
| Local volatility | Analytic Dupire from SSVI, simulation and PDE | Local volatility surfaces, Andreasen–Huge and Heston stochastic local volatility | Dupire from option prices or implied volatility grids | Q `localvol` |

## FX, credit, inflation and commodities

For the distinction between instrument support and model coverage, see
[QuantLib instruments](https://github.com/lballabio/QuantLib/tree/v1.44/ql/instruments),
[QuantLib experimental modules](https://github.com/lballabio/QuantLib/tree/v1.44/ql/experimental)
and [FinancePy products](https://github.com/FinancePy-Org/FinancePy/tree/8afc72a2b527e5380a62bc6a9a8a56f587c63060/financepy/products).

| Feature | QFL | QuantLib | FinancePy | Checks |
| --- | --- | --- | --- | --- |
| [FX forwards and vanillas](fx-forwards-and-smile.md) | Separate spot, expiry and delivery dates, four delta conventions and strike inversion | FX forwards, Garman–Kohlhagen process and delta calculator | Spot, forwards, vanilla options and deltas | F `fx` 42 including smile |
| FX smiles | ATM and 10/25-delta risk reversals and market strangles for one expiry | Delta-to-strike conversion, volatility structures and Vanna–Volga tools | Multi-tenor `FXVolSurface` and `FXVolSurfacePlus` | Included in `fx` |
| FX exotics | Generic equity barrier and digital kernels | Barrier and binary engines with FX processes | Dedicated FX barriers, digitals, double digitals, touches and lookbacks | |
| [Equity quanto](equity-quanto.md) | Fixed-conversion forward and European options, equity delta, FX vega and correlation sensitivity | Quanto options and pricing engines | Quanto forward and European options | F `quanto` 30 |
| [Single-name CDS](single-name-cds.md) | Piecewise hazard bootstrap, premium and protection legs, par spread and quote CS01 | Hazard curves, midpoint, integral and ISDA engines | CDS curves, O’Kane–Turnbull and ISDA models | F `cds` 12 |
| Portfolio credit | — | Experimental baskets, CDS options, CDOs and loss models | CDS baskets, tranches, index portfolios and index options | |
| [Inflation swaps](inflation-swaps.md) | Zero-coupon and year-on-year, published fixings, lagged interpolation and supplied projections | Inflation indices, curve helpers and both swap types | CPI index curve and both swap types | F `inflation` 16 |
| Inflation-linked bonds and options | — | CPI bonds, caps and floors | Inflation-linked bonds | |
| Commodities and energy | — | Experimental commodity curves, energy futures and swaps | — | |

## Numerical methods and execution

| Feature | QFL | QuantLib | FinancePy | Checks |
| --- | --- | --- | --- | --- |
| Monte Carlo | CPU and CUDA paths for GBM, correlated assets, Heston, Hull–White and local volatility | Process and path generators, product engines | NumPy and Numba simulations for equity, rates and credit | Q `models` |
| Random numbers | MRG32k3a, Mersenne Twister, Philox, scrambled Sobol and Brownian bridge | Mersenne Twister, Sobol, Halton, Xoshiro and Brownian bridge | Uniform and Gaussian Sobol draws, pseudorandom paths | Q `misc` for Sobol and bridge |
| Longstaff–Schwartz | Single factor on GPU, multiple factors on CPU | Least-squares Monte Carlo engines | Equity LSMC with selectable regression basis | Q `models` on x64 |
| Trees | Reusable one-factor Hull–White trinomial tree | Binomial and trinomial tree frameworks | Equity CRR and short-rate trees | F `bermudan` and `bond` above |
| Black–Scholes PDE | 1D non-uniform grids, early exercise, barriers, cash dividends and local volatility | Finite-difference vanilla, barrier and local volatility engines | Black–Scholes finite differences and PSOR | Q `pde`, `mesher`, `localvol` |
| Multi-factor PDE | 2D Heston with several ADI schemes | Heston, Bates, G2, Heston–Hull–White and other operators | — | Q `pde` for Heston |
| Differentiation | Dual numbers, pathwise and hand-written adjoint Monte Carlo Greeks | Analytic Greeks and sensitivity tools | Product Greeks and risk reports | |
| Optimisation and linear algebra | BFGS, Levenberg–Marquardt, quadratic programming, QR, Cholesky and symmetric eigensolvers | Local and global optimisers, matrix decompositions | NumPy and SciPy routines used in fits | Q `misc` |

## Risk, portfolios and time series

See the [QFL risk engine](architecture.md#portfolio-risk-monte-carlo-var-by-full-revaluation),
[portfolio construction](architecture.md#portfolio-construction-risk-parity-and-risk-budgeting)
and [backtesting engine](architecture.md#backtesting).

| Feature | QFL | QuantLib | FinancePy | Checks |
| --- | --- | --- | --- | --- |
| Delta hedging | Discrete rebalancing, funding, trading fees and terminal P&L | [Discrete hedging example](https://github.com/lballabio/QuantLib/blob/v1.44/Examples/DiscreteHedging/DiscreteHedging.cpp) | Black–Scholes hedge paths with costs | F `hedge` 384 |
| VaR and expected shortfall | Historical, parametric and full-revaluation Monte Carlo | Risk statistics and Gaussian statistics | — | Q `misc` for historical and Gaussian statistics |
| Covariance | Sample, EWMA and Ledoit–Wolf | Sample covariance and matrix tools | — | Q `misc` for sample covariance |
| Risk diagnostics | Kupiec and Christoffersen backtests, stress and reverse stress | Sensitivity analysis | Curve risk, carry and roll-down reports | |
| Portfolio construction | Mean–variance optimisation, efficient frontier, risk parity, risk budgeting and Black–Litterman | — | — | |
| Strategy backtesting | Rebalancing rules, historical returns and stationary bootstrap | — | — | |
| Time series | GARCH(1,1), Student-t innovations, factor regression and performance statistics | GARCH and GJR-GARCH models | — | |

## Platform and performance

| | QFL | QuantLib | FinancePy |
| --- | --- | --- | --- |
| Primary API | C# and .NET 8 | C++ with bindings including Python, Java and C# | Python with NumPy, SciPy and Numba |
| GPU execution | [Hybridizer CUDA kernels](gpu.md) for selected pricing, risk and simulation workloads | No comparable built-in CUDA execution path identified | No comparable built-in CUDA execution path identified |
| Excel | [Excel-DNA add-in](excel.md) for selected functions | QuantLibXL, a separate project | — |

The [QFL benchmark](benchmarks/lot2-2026-12-19/README.md) compares its own CPU and CUDA implementations.
On a Ryzen 7 5800X with 16 workers and an RTX 3060 Ti, fitting 65,536 SABR smiles took **38.84 ms on CPU**
and **33.13 ms on GPU** including transfers. For the same batch size, hedging took 45.46 ms versus 47.34 ms
and Merton pricing took 6.67 ms versus 10.64 ms. At 64 elements the CPU won all three comparisons.
A cross-library speed comparison would require running the same inputs through all three libraries.

## Numerical evidence

Results for QFL `7b376b2` on 19 December 2026. A row can represent one number, a path or the maximum
error across a grid. The totals measure different things and cannot be used to rank library coverage.

| Suite | Outcome | Scope |
| --- | --- | --- |
| [FinancePyParity on develop](https://github.com/infineco/quant-finance-library/actions/runs/50521747789) | **702 of 702 within tolerance** | 136 comparisons in lot 1, 456 in lot 2 and 110 in lot 3. The 384 hedging rows measure P&L and costs on shared paths. |
| [QuantLibParity](https://github.com/infineco/quant-finance-library/tree/7b376b2529cdc020be35f0933f6e7850c7d0db73/tools/QuantLibParity) on macOS ARM64 | **0 unexplained gaps across 3,173 rows** | 2,809 classified as identical, 238 close, 18 Monte Carlo consistent, 105 documented convention differences and 3 Longstaff–Schwartz rows skipped because the runtime assembly requires x64. |

### What the checks establish

- **Rates.** The dual-curve Hull–White checks separate market target prices from model prices. An independent
  numerical integration checks the QFL basis treatment where the QuantLib engines use a single curve.
- **SABR and Merton.** The SABR comparisons check volatility quotes and refitted smiles. Different parameter
  sets can produce the same quotes. The QuantLib suite uses high-precision integration for normal SABR
  and a Poisson-weighted sum of QuantLib Black prices for Merton.
- **FX.** The reference solves for smile nodes using FinancePy prices and deltas with SciPy. It discounts
  spot deltas to the valuation date. This tests five nodes under a shared convention.
- **CDS.** The FinancePy fixture adjusts protection start, final coupon accrual and survival observation
  dates to match QFL. The comparison covers a common contract under O’Kane–Turnbull pricing.
  QFL does not implement the ISDA standard model.
- **Exercise and inflation.** The tree tests use 160 and 320 steps per year. Inflation tests supply rising
  and falling CPI paths and check leg PVs, net PV and par rates. They do not test CPI curve construction.

### Reproduce the results

Follow the [QuantLibParity instructions](https://github.com/infineco/quant-finance-library/blob/7b376b2529cdc020be35f0933f6e7850c7d0db73/tools/QuantLibParity/README.md)
and [FinancePyParity instructions](https://github.com/infineco/quant-finance-library/blob/7b376b2529cdc020be35f0933f6e7850c7d0db73/tools/FinancePyParity/README.md)
for the pinned environments, tolerances and reports. Both tools exercise QFL on the CPU.
[CUDA checks](gpu-ci.md) compare QFL device results with their host equivalents.

## Where QFL could expand next

These are candidate features based on the comparison. Each has a concrete first acceptance test.

| Candidate | Existing QFL building blocks | First independent test |
| --- | --- | --- |
| Interest-rate futures in curve construction | IMM dates, FRAs, OIS and the piecewise curve builder | Compare futures-to-FRA conversion with FinancePy, then reprice overnight futures against QuantLib. |
| Caplet stripping and swaption cubes | Black, Bachelier, SABR fits and discount curves | Recover input cap prices from stripped caplets and compare off-grid swaption quotes with QuantLib. |
| Multi-tenor FX smiles and barriers | Delta inversion, calibrated smile nodes and barrier pricing | Recover quoted wing premiums at each tenor, then compare FX barrier prices with FinancePy under matched monitoring. |
| Inflation curve calibration | Published fixings, projection interface and inflation swaps | Bootstrap from zero-coupon quotes, reprice the pillars and compare intermediate CPI levels with QuantLib. |
| ISDA-style CDS conventions | Dated CDS legs, survival bootstrap and CS01 | Compare accrued premium, upfront amount and par spread with the QuantLib and FinancePy ISDA engines using unmodified dates. |
