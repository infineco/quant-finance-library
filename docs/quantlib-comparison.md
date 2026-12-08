# Feature comparison with QuantLib

This page compares the functional scope of InFine.QuantFinance with [QuantLib](https://www.quantlib.org) 1.44, domain
by domain. It is a coverage map, not a benchmark. The QuantLib column summarises what QuantLib offers in that domain
and is not exhaustive. The last column says where a feature present in both libraries is checked number by number
against QuantLib by the [parity tool](../tools/QuantLibParity/README.md) (its area name, see its README for the row
counts).

Legend: ✅ covered · ⚠️ partial (the notes say what is missing) · ❌ not covered.

## Summary

| Domain | QuantLib 1.44 | InFine.QuantFinance |
| --- | --- | --- |
| Dates, calendars, day counts, schedules | ✅ | ⚠️ main markets only |
| Rates curves and linear instruments | ✅ | ✅ multi-curve, no fitted bond curves or futures |
| Rates volatility and short-rate models | ✅ | ⚠️ one-factor Hull-White, no SABR or cubes |
| Equity closed forms | ✅ | ⚠️ no American approximations or jump models |
| Equity volatility surfaces | ✅ | ✅ SVI / SSVI and Dupire |
| Monte Carlo | ✅ CPU | ✅ CPU and GPU, adjoint Greeks |
| American options by regression (LSM) | ✅ | ✅ single factor on the GPU, multi-factor on the host |
| Finite differences | ✅ broad framework | ⚠️ Black-Scholes 1D and Heston 2D, batched on the GPU |
| Market risk (VaR, ES, stress, backtests) | ⚠️ statistics only | ✅ |
| Portfolio construction and backtesting | ❌ | ✅ |
| Time series (GARCH, factors) | ⚠️ GARCH(1,1) | ✅ |
| Inflation, credit, FX, commodities | ✅ | ❌ |
| Platform | C++, SWIG bindings (Python, Java, C#), QuantLibXL | .NET 8, CUDA through Hybridizer, Excel-DNA add-in |

## Detail

### Dates, calendars, conventions

| Feature | QuantLib 1.44 | InFine | Notes | Parity area |
| --- | --- | --- | --- | --- |
| Holiday calendars | ✅ about 50 markets | ⚠️ | TARGET, NYSE, London, US Government Securities (SOFR), weekends only, joint calendars | `market`, `overnight` |
| Business-day conventions, end-of-month rule | ✅ | ✅ | | `market` |
| Day counters | ✅ | ✅ | Act/360, Act/365F, Act/365.25, 30/360 Bond Basis, 30E/360, 30E/360 ISDA, Act/Act ISDA, ICMA, AFB, Business/252. QuantLib also has Act/365L, Act/366, 30/360 US and NASD | `market` |
| Schedules (stubs, date generation rules) | ✅ | ✅ | Forward and backward generation, short and long stubs, end-of-month | `market` |

### Rates: curves and instruments

| Feature | QuantLib 1.44 | InFine | Notes | Parity area |
| --- | --- | --- | --- | --- |
| Piecewise bootstrap (deposits, FRAs, swaps) | ✅ | ✅ | Linear, log-linear and monotone cubic interpolation | `market` |
| Overnight indices and compounded coupons | ✅ | ✅ | €STR, SOFR, with lookback, lockout and observation shift | `overnight` |
| OIS swaps and OIS curve | ✅ | ✅ | | `ois` |
| Forecast curve on an exogenous discount curve | ✅ | ✅ | Euribor 6M on €STR, tenor basis swaps | `multicurve` |
| Futures helpers, convexity adjustment | ✅ | ❌ | | |
| Fitted bond curves (Nelson-Siegel, Svensson) | ✅ | ❌ | | |
| Cross-currency basis curves | ✅ | ❌ | | |
| Fixed-rate, floating-rate, zero-coupon bonds | ✅ | ✅ | Yield, clean and dirty price, durations, convexity, Z-spread | `market` |
| Callable, convertible, amortising bonds | ✅ | ❌ | | |
| Vanilla, OIS and basis swaps, FRAs | ✅ | ✅ | Single- and dual-curve pricing | `market`, `ois`, `multicurve` |
| CMS, range accruals, other structured coupons | ✅ | ❌ | | |

### Rates: volatility and models

| Feature | QuantLib 1.44 | InFine | Notes | Parity area |
| --- | --- | --- | --- | --- |
| Black-76, shifted Black-76, Bachelier | ✅ | ✅ | Prices, Greeks and implied vols, also as GPU kernels | `closedform`, `ratesvol` |
| Quote types for calibration (lognormal, shifted, normal) | ✅ | ✅ | `VolatilityQuote` | `ratesvol` |
| Hull-White one factor: bonds, caps, floors, European swaptions | ✅ | ✅ | Jamshidian decomposition | `models` |
| Hull-White on two curves (OIS discount, Euribor projection) | ⚠️ | ✅ | QuantLib's market prices are dual-curve but its Jamshidian and cap engines ignore the basis; InFine prices it exactly (documented as a convention difference) | `hwdual` |
| Hull-White calibration | ✅ | ✅ | Levenberg-Marquardt on swaptions and caps | `models`, `ratesvol`, `hwdual` |
| Hull-White Monte Carlo | ✅ | ✅ | CPU and GPU | |
| Other short-rate models (Black-Karasinski, CIR, G2++, GSR, Markov functional) | ✅ | ❌ | | |
| Libor market model | ✅ | ❌ | | |
| Bermudan swaptions (trees, finite differences) | ✅ | ❌ | | |
| SABR, ZABR, no-arbitrage SABR | ✅ | ❌ | | |
| Swaption volatility cubes, caplet stripping | ✅ | ❌ | | |

### Equity: closed forms and volatility

| Feature | QuantLib 1.44 | InFine | Notes | Parity area |
| --- | --- | --- | --- | --- |
| Black-Scholes-Merton prices, Greeks, implied vol | ✅ | ✅ | Also as GPU kernels | `closedform` |
| Heston semi-analytic pricing | ✅ | ✅ | COS method (4096 terms by default) | `models` |
| Heston calibration | ✅ | ✅ | | `models` |
| Bates, Heston variants, Merton jumps, variance gamma | ✅ | ❌ | | |
| American approximations (Barone-Adesi-Whaley, Bjerksund-Stensland, QD+) | ✅ | ❌ | American options are priced by PDE or LSM | |
| Continuous barriers (Reiner-Rubinstein) | ✅ | ✅ | Single barriers; no double or partial-time barriers | `closedform` |
| Geometric Asian (discrete and continuous) | ✅ | ✅ | No arithmetic approximations (Turnbull-Wakeman, Levy); arithmetic Asians are priced by Monte Carlo | `closedform` |
| Lookbacks (fixed and floating strike) | ✅ | ✅ | | `closedform` |
| Exchange (Margrabe), min/max (Stulz), geometric basket | ✅ | ✅ | No Kirk spread approximation | `closedform` |
| Digital, cliquet, compound, chooser options | ✅ | ❌ | | |
| SVI and SSVI slices and surfaces, calibration | ⚠️ SVI only | ✅ | Arbitrage checks (butterfly, calendar) | `misc` (SVI) |
| Dupire local volatility | ✅ | ✅ | Built analytically from the SSVI surface | `localvol` |
| Andreasen-Huge, stochastic local volatility | ✅ | ❌ | | |

### Numerical methods

| Feature | QuantLib 1.44 | InFine | Notes | Parity area |
| --- | --- | --- | --- | --- |
| Monte Carlo path simulation | ✅ CPU | ✅ CPU and GPU | Black-Scholes-Merton, Heston, correlated log-normal, Hull-White, local volatility | `models` |
| Path-dependent payoffs | ✅ | ✅ | Asian, barrier (Brownian-bridge correction), lookback, basket, rainbow, autocallable, worst-of, variance swap | `models` |
| Pathwise and adjoint (AAD) Greeks | ❌ natively | ✅ | Dual numbers; QuantLib needs an external AAD tool | |
| Random numbers | ✅ | ✅ | MRG32k3a, Mersenne Twister, Philox, Sobol (Joe-Kuo, scrambled), Brownian bridge. QuantLib also has Halton, Faure and Xoshiro, but no Philox | `misc` |
| Longstaff-Schwartz | ✅ | ✅ | Single factor on the GPU; multi-factor, multi-asset polynomial basis on the host | `models` |
| Finite differences, 1D Black-Scholes | ✅ | ✅ | European, American, Bermudan, barriers, discrete dividends, local volatility | `pde`, `mesher`, `localvol` |
| Finite differences, Heston 2D | ✅ | ✅ | ADI (Douglas, Craig-Sneyd, modified Craig-Sneyd, Hundsdorfer-Verwer) | `pde` |
| Batched PDE on the GPU | ❌ | ✅ | One option per thread | |
| Other FD models (Bates, SLV, Hull-White, G2++, 3D) | ✅ | ❌ | | |
| Trees (binomial, trinomial) | ✅ | ❌ | | |
| Optimisers | ✅ | ⚠️ | Levenberg-Marquardt, BFGS, quadratic programming; QuantLib also has simplex, differential evolution and simulated annealing | `misc` |
| Linear algebra | ✅ | ✅ | Cholesky (pivoted, robust), QR, symmetric eigen, nearest correlation matrix, tridiagonal solver | `misc` |

### Risk, portfolio and time series

| Feature | QuantLib 1.44 | InFine | Notes | Parity area |
| --- | --- | --- | --- | --- |
| VaR and expected shortfall | ⚠️ statistics classes | ✅ | Historical, parametric and Monte Carlo | `misc` |
| Covariance estimation | ⚠️ | ✅ | Sample, EWMA, Ledoit-Wolf | `misc` (sample) |
| VaR backtests | ❌ | ✅ | Kupiec, Christoffersen | |
| Stress tests, reverse stress | ❌ | ✅ | Scenario library | |
| Full revaluation of a book on the GPU | ❌ | ✅ | | |
| Mean-variance, efficient frontier, risk parity, risk budgeting, Black-Litterman | ❌ | ✅ | | |
| Strategy backtesting, stationary bootstrap | ❌ | ✅ | | |
| GARCH(1,1) | ✅ | ✅ | Fit and simulation, Student-t innovations | |
| Factor regression, statistical factors, performance statistics | ❌ | ✅ | | |

### Other asset classes

| Feature | QuantLib 1.44 | InFine | Notes |
| --- | --- | --- | --- |
| Inflation (indices, curves, swaps, caps) | ✅ | ❌ | |
| Credit (CDS, hazard-rate curves, ISDA engine) | ✅ | ❌ | |
| FX (Garman-Kohlhagen conventions, quantos, FX volatility) | ✅ | ❌ | |
| Commodities and energy | ✅ | ❌ | |

### Platform

| Feature | QuantLib 1.44 | InFine | Notes |
| --- | --- | --- | --- |
| Language | C++ | C# (.NET 8) | |
| Bindings | Python, Java, C#, R through SWIG | .NET only | |
| GPU execution | ❌ | ✅ | CUDA through Hybridizer: kernels are ordinary C#, every GPU entry point is tested against its CPU path |
| Spreadsheet | QuantLibXL (separate project) | ✅ | Excel-DNA add-in |
| Cross-check against the other library | n/a | ✅ | `tools/QuantLibParity`, run nightly in CI |
