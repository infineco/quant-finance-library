# Changelog

All notable changes to this project are documented in this file.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project follows
[Semantic Versioning](https://semver.org/spec/v2.0.0.html). Versions come from git tags (`vMAJOR.MINOR.PATCH`), see
[docs/packaging.md](docs/packaging.md). From 1.0 the public API follows Semantic Versioning.

## [Unreleased]

### Added

- **Batched Black-Scholes PDE on the GPU, one option per thread** (`Pde`). `FdBlackScholesBatch.Create(spot, strike, maturity,
  volatility, rate, dividendYield, type, american, options)` prices many European and American vanillas at once with the scheme
  of `FdBlackScholesVanillaEngine` (Crank-Nicolson with Rannacher damping steps in `ln S` on the engine's concentrated grid,
  American projection after every step, price, delta and gamma read at the spot): `RunOnHost(maxDegreeOfParallelism)` runs the
  kernel core as plain C# (no Hybridizer, so also on arm64), `RunOnDevice(runner.Wrap(new FdBlackScholesBatchKernels()))`
  launches the `[EntryPoint]` `FdBlackScholesBatchKernels.Price`, where thread `j` solves option `j`. The grids are built on the
  host (same code as the engine, so both solve the same discrete problem) and passed with ten work arrays in an interleaved
  layout (node `i` of option `j` at `j + i * optionCount`, which coalesces the memory accesses of a warp; about 22 KB of device
  memory per option at 200 nodes). The kernel reuses the arithmetic of `FdmKernels`, which gains the offset/stride variants
  `AssembleOperatorStrided`, `ThetaStepStrided` and `InterpolateCubicStrided` (the existing methods call them with offset 0 and
  stride 1, results unchanged), and `TridiagonalKernels.Solve`. `Pde` now references the Hybridizer runtime and is hybridized
  by `InFine.QuantFinance.Cuda`. On the host the batch reproduces the engine to 6.4e-14 on prices of up to 80 (delta 2.5e-14,
  gamma 1.0e-13) and the Black-Scholes closed form within the engine's own error; the GPU tests (`FdBlackScholesBatchCudaTests`)
  compare the device with the host run and print the throughput.

- **Multi-factor and multi-asset Longstaff-Schwartz, on the host** (`LongstaffSchwartz`). `MultiFactorLongstaffSchwartz` prices
  American and Bermudan options on one or several assets by least-squares Monte Carlo: `Train` fits the exercise rule, `Value`
  prices it on independent paths (a genuinely low-biased estimate with its standard error), `Price` does both on the same paths
  (the original estimator). The continuation value is regressed, over the in-the-money paths, on `PolynomialBasis` (all
  monomials of total degree up to p in d state variables, optionally with the exercise value as an extra function) through
  `MultiFactorRegressor`, which solves the least squares by Householder QR (`Numerics.QrDecomposition`, not normal equations)
  with optional standardisation of the variables (`RegressionScaling`); a fit with too few paths or a rank-deficient design is
  refused and that date never exercises early. Multi-asset exercise values are `IMultiAssetCashFlowSource` (`MaxCallCashFlow`,
  `BasketCashFlow` call or put on a weighted basket), and `MultiAssetPaths.SimulateBlackScholes` builds correlated
  Black-Scholes paths with the arithmetic of `CorrelatedLogNormalMath` and `CholeskyCorrelation`. None of it touches a Hybridizer
  type, so it runs where the Hybridizer runtime does not load. The GPU algorithm and `QuadraticUnivariateRegressorStruct` are
  unchanged (single factor, GPU stays on the quadratic regressor); a multi-factor GPU version is not provided. Validated
  against the finite-difference engine (Bermudan and daily-exercise put: within the sampling error, with a low bias below 1e-3 of
  the price), an exact one-dimensional reduction of the two-asset geometric-basket put, the two-asset Bermudan max call
  benchmark of Broadie-Glasserman and Andersen-Broadie (8.08 / 13.90 / 21.34 for S0 = 90 / 100 / 110: LS 8.06 / 13.87 / 21.29,
  standard errors 0.02-0.03), and, on the Hybridizer host path, the existing quadratic Longstaff-Schwartz (identical price to
  6 digits).

- **PDE pricing under a Dupire local volatility** (`Pde`, `Volatility`). `LocalVolatilities.FromSurface(surface, minimumTime)`
  turns a `LocalVolatilitySurface` (SSVI or SVI) into the `LocalVolatility` delegate of `PdeMarket`, so the European, American,
  Bermudan and barrier engines run under the surface's local volatility; below `minimumTime` (default 1e-3 year, the surface
  needs t > 0) the surface is extended constantly in time, which is documented with its measured effect. Under the local
  volatility of an SSVI surface (monotone cubic theta, r and q nonzero) the PDE reproduces the SSVI implied volatilities of
  European options within 0.2 bp on 400 time steps x 800 nodes, and agrees with QuantLib 1.44
  `FdBlackScholesVanillaEngine(localVol=True)` over a bicubic `BlackVarianceSurface` to within QuantLib's interpolation
  error (QuantLib itself is 5e-3 off the exact price on a 4.7 option, InFine 1e-3). `Pde` therefore references `Volatility`.
- **`LocalVolatilityMonteCarlo`** (`Volatility`): host-side Monte Carlo paths under a local volatility, the Hybridizer-free twin
  of `LocalVolatilityDiffusion` (same table, same lookup, same log-Euler step; 1.6e-14 apart in log-spot on the coherence
  test), with `CoarsenNormals` / `CoarsenTimes` for the Richardson combination of two step sizes on one Brownian path. It
  prices on any host, Apple Silicon included; the SSVI repricing check (Sobol + Brownian bridge, Richardson error below 0.7 bp
  of implied volatility) now also runs outside the Hybridizer coherence suite.
- **Sample `06-LocalVolatility`**: SSVI calibration, local volatility next to the implied one, PDE repricing of the smile,
  barrier options by PDE and an autocallable by Monte Carlo under local versus flat volatility (runs on the host only).
- **Sample `07-FiniteDifferences`**: American and Bermudan puts by the 1D PDE against a binomial tree and the closed form, barriers
  against Reiner-Rubinstein (continuous) and the Broadie-Glasserman-Kou correction (discrete), discrete dividends, Heston ADI against
  the COS price plus an American Heston put, and a two-asset Bermudan max call by multi-factor Longstaff-Schwartz against the
  Broadie-Glasserman benchmark (host only, about 3 seconds, runs on Apple Silicon).
- **One-dimensional finite-difference engines** (new package `InFine.QuantFinance.Pde`). `FdBlackScholesVanillaEngine`
  prices European, American and Bermudan calls and puts; `FdBlackScholesBarrierEngine` prices the eight single-barrier
  types with a rebate, with continuous or discrete monitoring. The PDE is solved in `ln S` on a non-uniform grid
  concentrated on the strike, spot and barrier (`PdeGrid`, default bounds of +-5 standard deviations around the
  forward, documented in `PdeOptions`), with the theta scheme: Crank-Nicolson with Rannacher damping restarted after every
  event by default, implicit Euler as an option. The volatility is a delegate `sigma(t, S)` (`LocalVolatility`, ready for a
  Dupire local volatility; `LocalVolatilities.Constant` / `TimeDependent`), rates and dividend yield are flat or read from
  an `IYieldCurve` (`IRateFunction`, `FlatRate`, `CurveRate`), and discrete cash or proportional dividends follow
  QuantLib 1.44's spot model (`Dividend`, `PdeMarket`). `PdeResult` returns the price, delta, gamma, theta and the whole
  t = 0 solution (`ValueAt` for other spots). The per-step core is in `FdmKernels` (operator assembly, theta step, cubic
  interpolation, dividend jump, exercise projection, discrete knock-out): static, allocation-free methods on caller-owned
  arrays, for a batched GPU version later. Measured against the closed forms (European: order 2 in space and time;
  continuous barriers with rebate: below 8e-4 on the default grid), QuantLib 1.44 `FdBlackScholesVanillaEngine` (American
  and Bermudan within 1e-4 of the Richardson limit; dividends within 3e-4), an exact-transition quadrature for discrete
  barriers and dividends, and Broadie-Glasserman-Kou as a sanity bound. The American price is first order in time (the
  projection), which is documented.
- **Heston finite-difference engine** (`Pde`). `FdHestonVanillaEngine` prices European, American and Bermudan calls and
  puts under Heston (v0, kappa, theta, xi, rho) with deterministic rate and yield (flat or `IRateFunction`), on a tensor
  grid in `ln S` and `v` (`PdeGrid` for the spot axis; the variance axis is a sinh concentration around 0 and v0 up to
  the mean plus 6 standard deviations of the square-root process). The time stepping is ADI (`HestonAdiScheme`): modified
  Craig-Sneyd (default, theta 1/3, second order, unconditionally stable with the mixed derivative), Hundsdorfer-Verwer,
  Craig-Sneyd and Douglas, with an explicit mixed derivative and two tridiagonal sweeps per step through
  `TridiagonalKernels` (work arrays allocated once per call, the step allocates nothing); the first steps use fully
  implicit half-steps. The degenerate `v = 0` boundary is handled as in QuantLib's `FdmHestonOp` (convection-reaction row
  with the upwind forward difference, no condition imposed). `HestonPdeResult` gives price, delta, gamma, the sensitivity
  to the initial variance and vega, and the whole solution (`ValueAt`). Against the COS price (4096 terms, which agrees
  with QuantLib's `AnalyticHestonEngine`): second-order convergence when the Feller condition holds (error 8e-5 on a
  price of 8.6 at 200 steps x 800 x 200 nodes, 3e-4 at 100 x 400 x 100), about order 1 when it is violated, and a slow
  1e-2 on a xi = 1 stress case (QuantLib's engine is as far from the analytic price there); against QuantLib 1.44
  `FdHestonVanillaEngine` American prices agree to 4e-4 at a fine grid and to 1e-3 at 100 x 200 x 100.

- **Tridiagonal solver and finite-difference grids** (`Numerics`), the building blocks of the PDE engines.
  `TridiagonalKernels.Solve` (Thomas algorithm) and `Multiply` are allocation-free kernel code on caller-owned arrays,
  with an offset and a stride so that many systems can be stored contiguously or interleaved (one per GPU thread);
  `Tridiagonal.Solve` / `Multiply` are the validated host wrappers. `Fdm1dMesher.Uniform` and
  `Fdm1dMesher.Concentrating` build a grid with its `Dplus` / `Dminus` spacings; the concentrated grid (Tavella-Randall,
  optionally with a node exactly on a strike, spot or barrier) matches QuantLib 1.44's `Concentrating1dMesher` node by
  node.
- **Local volatility in the Monte Carlo diffusion, on CPU and GPU** (`Models`, `Volatility`, `Numerics`).
  `LocalVolatilityTable.Build` tabulates a `LocalVolatilitySurface` on the simulation steps (midpoint of each step) and a
  uniform `ln S` grid; `LocalVolatilityGrid : IVolatility` carries the table and `EquityDiffusion` reads it unchanged
  (linear interpolation in `ln S`, flat outside the range, allocation-free `UniformGridKernels.LinearFlat`).
  `LocalVolatilityDiffusion<Rate, LogSpot, Brownian, Schedule>` is the registered `ISimulatable` for the device, and
  `EquityDiffusion<LocalVolatilityGrid, ...>` is registered for `ConstantRate` and `CurveRate`.
- **Dupire local volatility on SSVI and SVI surfaces** (`Volatility`). `LocalVolatilitySurface` wraps any
  `VolatilitySurface` and evaluates Gatheral's total-variance form of Dupire's formula (eq. 1.10) in `(t, k)` or
  `(t, spot level)`; the denominator is the existing butterfly function `g(k)`. Points with butterfly or calendar
  arbitrage are floored (denominator floor, minimum and maximum local variance) and reported through
  `LocalVarianceEvaluation.Flags` / `TryLocalVariance`; the result is never NaN.
- **`VolatilitySurface.TotalVarianceTimeDerivative(t, k)`** (`Volatility`): `dw/dt` at fixed log-forward moneyness.
  Analytic on `SsviVolatilitySurface` (`theta'(t)` times the new `SsviParameters.TotalVarianceThetaDerivative`, which
  includes `phi'(theta)`) and on `SviVolatilitySurface`; a central finite difference for any other surface.
- **Monotone-cubic ATM total variance for SSVI** (`Volatility`). `SsviThetaInterpolation.MonotoneCubic` (new
  `SsviVolatilitySurface` constructor overload) interpolates `theta_t` with the Fritsch-Carlson/Hyman monotone cubic
  already used by `Market`, so `theta'` and the local volatility have no jump at the pillars and calendar no-arbitrage is
  preserved. Linear interpolation stays the default and is unchanged.
- **Multi-curve bootstrap: a forecast curve discounted on an exogenous curve** (`Market`). `PiecewiseYieldCurveBuilder.WithDiscountCurve`
  bootstraps a projection curve (6M Euribor) while every instrument is priced against a fixed discount curve (the OIS curve),
  through the new `ICurveInstrument.ImpliedRate(discountCurve, forecastCurve)`. It is a default interface method that returns the
  single-curve `ImpliedRate(forecastCurve)`, right for `Deposit` and `ForwardRateAgreement` (as in QuantLib, they never use the
  discounting curve); `VanillaSwap` and `OisSwap` implement it with their par rate on the two curves, so existing implementers and
  callers are unaffected and a builder without `WithDiscountCurve` behaves as before. The pillar of an instrument stays its
  `MaturityDate`, which is QuantLib's `Pillar::LastRelevantDate` on every business day of 2025-2026 for the Euribor deposit, FRAs,
  swaps and basis swaps. The Euribor 6M curve (deposit, FRAs 6x12 and 12x18, swaps 2Y-50Y) built on an EStr curve reproduces QuantLib 1.44
  (`SwapRateHelper(discountingCurve=...)`, `FraRateHelper`, `PiecewiseLogLinearDiscount` / `PiecewiseLinearZero`): discount factors
  within 1e-11 relative and dual-curve par rates and NPVs of off-pillar and forward-starting swaps within 1e-12.
- **`TenorBasisSwap`** (`Market`): a short-tenor Ibor leg plus a spread against a longer-tenor leg, the quote being the par spread
  of the short leg. Given the curve of the longer tenor, it bootstraps the short-tenor curve (3M Euribor from the 6M curve and the OIS
  curve) as `ICurveInstrument` with `WithDiscountCurve`; `FromTenor`, `ParSpread`, `Npv`, leg PVs and annuities. Matches QuantLib 1.44
  `IborIborBasisSwapRateHelper` (spread on the bootstrapped base index) and `ql.IborLeg` legs priced on the two curves. The new
  `multicurve` area of `tools/QuantLibParity` compares all of this.
- **QuantLib parity tool** (`tools/QuantLibParity`). A re-runnable comparison of the library with QuantLib 1.44 (closed
  forms, models, market, overnight coupons, OIS swaps, multi-curve bootstrap, rates volatility quotes, dual-curve
  Hull-White, numerics, risk statistics, finite-difference grids and engines, Dupire local volatility; the README lists
  the areas and their row counts): a C# harness computes the InFine values, Python computes the QuantLib side,
  classifies every difference and exits non-zero on any unexplained gap or on an allowlist entry that no longer matches.
  Documented conventions live in `allowlist.json` with their justification. The new `QuantLib parity` workflow runs it
  manually, nightly and on pull requests that touch the compared projects. It is not part of `QuantFinance.sln` and is
  not shipped.
- **Hull-White on two curves: OIS discounting, Euribor projection** (`ClosedForm`). `HullWhite.WithForecastCurve`
  attaches a forecast discount curve `F(0, t)` to a model whose short rate lives on the discount (EStr) curve `D(0, t)`;
  the model assumes that for every period `[S, E]` the ratio of the forecast to the discount forward factor, `rho =
  (F(S) / F(E)) (D(E) / D(S))`, is deterministic. Then an Euribor coupon is worth `rho D(t, S) - D(t, E)` and the
  instruments stay exact: `IndexCaplet` / `IndexFloorlet` / `IndexCap` / `IndexFloor` are `(1 + tau K)` bond puts or
  calls of strike `rho / (1 + tau K)` (`HullWhiteKernels.CapletWithBasis`), and `IndexSwaption` is the option on a
  signed combination of OIS bonds (weight `rho_i` at each floating start, `-1` at each end, `-K tau_k` at each fixed
  payment), priced by Jamshidian's decomposition extended to signed weights (`HullWhiteKernels.BondPortfolioOption`,
  also for a swap that starts after its expiry); `IndexForwardSwapRate` and `BasisRatio` give the dual-curve forward and
  the basis. `HullWhiteCalibrationTarget.IndexSwaption` / `IndexCap` take the market price from a `VolatilityQuote` with
  the dual-curve forward and the OIS annuity, and `HullWhiteCalibrator` calibrates the model with its forecast curve.
  The single-curve API is unchanged and reduces exactly from the new one when the forecast curve is the discount curve.
  Validated against a numerical integration of the payoff from its definition (1e-10 in the tests, 1e-14 against an
  independent mpmath integrator in the parity tool), and against QuantLib 1.44: the market prices equal `SwaptionHelper`
  / `CapHelper.marketValue` (1e-12) while QuantLib's `JamshidianSwaptionEngine` and `AnalyticCapFloorEngine` ignore the
  basis whatever the index curve is (they price the swap as an OIS swap), so QuantLib's calibration to dual-curve prices
  fits a model that cannot represent them (12.7% price error on the test grid against 4.0% for the dual-curve model);
  the new `hwdual` area of `tools/QuantLibParity` documents the difference. `samples/02-YieldCurve` is rebuilt on an
  EStr OIS curve, a Euribor 6M curve and a dual-curve Hull-White calibration.
- **Bachelier (normal) model and normal implied volatility** (`ClosedForm`). `BachelierKernels` (allocation-free, with
  `PriceAt` / `PriceArray`, `GreeksAt` / `GreeksArray` and `ImpliedVolatilityAt` / `ImpliedVolatilityArray` `[EntryPoint]`
  loops for the GPU) and the validating host API `Bachelier.Price` / `Greeks` price calls and puts on a forward that may be
  zero or negative, with delta, gamma, vega, theta, rho, vanna, volga and dual delta. The price is the intrinsic value plus
  `|F - K| (-phiTilde(x))` with an accurate `phiTilde`, so it keeps full relative accuracy far out of the money, where the
  textbook formula (and QuantLib's `bachelierBlackFormula`) loses digits. `ImpliedVolatility.Bachelier` inverts it with
  Jäckel's "Implied Normal Volatility" (rational initial guess and one Householder step): a few ulps of relative error for
  any price that carries information on the volatility, intrinsic and zero-time-value prices handled explicitly (0 or NaN).
- **Shifted (displaced) Black-76** (`ClosedForm`). `ShiftedBlack76.Price` / `Greeks`, `ImpliedVolatility.ShiftedBlack76` and
  the kernels `ShiftedBlack76Kernels` (price and implied volatility, with `[EntryPoint]` array loops) price and invert
  Black-76 on `F + shift` and `K + shift`, which must both be positive, so a lognormal quote can describe zero or slightly
  negative rates.
- **Quote type for Hull-White calibration targets** (`ClosedForm`). `VolatilityQuote` (`Lognormal`, `ShiftedLognormal(vol,
  shift)`, `Normal`) and the new `HullWhiteCalibrationTarget.Swaption` / `Cap` overloads taking it compute the market price of
  the target with Black-76, shifted Black-76 or Bachelier. The overloads taking a Black volatility are unchanged. The market
  prices match QuantLib 1.44's `SwaptionHelper` / `CapHelper` with `ql.Normal` / `ql.ShiftedLognormal`, and a calibration to a
  normal-volatility swaption grid reaches the same `(a, sigma)` as `ql.JamshidianSwaptionEngine` with `ql.LevenbergMarquardt`.
  forms, models, market, overnight coupons, OIS swaps, numerics, risk statistics, finite-difference grids, Dupire
  local volatility and the finite-difference prices under it; the README lists the areas and their row counts): a C# harness computes the InFine values, Python
  forms, models, market, overnight coupons, OIS swaps, numerics, risk statistics, finite-difference grids, Dupire
  local volatility and the finite-difference engines (Black-Scholes and Heston); the README lists the areas and their row counts): a C# harness computes the InFine values, Python
  computes the QuantLib side, classifies every difference and exits non-zero on any unexplained gap or on an allowlist
  entry that no longer matches. Documented conventions live in `allowlist.json` with their justification. The new
  `QuantLib parity` workflow runs it manually, nightly and on pull requests that touch the compared projects. It is not
  part of `QuantFinance.sln` and is not shipped.
- **Overnight indexed swaps and the OIS curve** (`Market`). `OisSwap` is a fixed leg against the compounded overnight leg of an
  `OvernightIndex` (€STR, SOFR), annual by default, paid `PaymentLagDays` business days after each period end, with notional,
  payer or receiver direction, an optional overnight spread and the ISDA 2021 lookback, lockout and observation shift. Built by
  `FromTenor` / `FromForwardTenor` / `FromDates` (the last one also builds seasoned swaps, valued from the fixings of the index
  history); `ParRate`, `Npv`, `Pv01`, `ParSpread`, `FixedLegAnnuity`, `OvernightLegPresentValue` and the cash flows take a
  discount curve and a forecast curve (single-curve overloads too). Payments on the valuation date are excluded, as in QuantLib's
  `DiscountingSwapEngine`. `OisSwap` is an `ICurveInstrument` whose pillar is the last payment date (QuantLib's
  `Pillar::LastRelevantDate`), so `PiecewiseYieldCurveBuilder` bootstraps a single OIS curve from an overnight `Deposit` and OIS
  quotes from 1W to 50Y. `OisConventions.EstrOis` (spot 2, payment lag 1) and `SofrOis` (spot 2, payment lag 2) hold the market
  conventions: Actual/360, annual legs, ModifiedFollowing, end-of-month rule of QuantLib's `OISRateHelper`. Dates, par rates,
  NPVs, PV01s, par spreads and bootstrapped curves agree with QuantLib 1.44 `MakeOIS`, `OISRateHelper` and
  `PiecewiseLogLinearDiscount` / `PiecewiseLinearZero` (rates within 1e-12, discount factors within 1e-11 relative;
  the new `ois` area of `tools/QuantLibParity`, 67 comparisons covering 6636 swap schedules, 6000 generic schedules and 4 bootstrapped curves).
- **Overnight indices and compounded overnight coupons** (`Market`). `OvernightIndex` (name, fixing calendar, day counter,
  history of past fixings with a clear error naming a missing date, daily forecast from an `IYieldCurve`) with the
  `Estr()` (TARGET) and `Sofr()` factories. `OvernightIndexedCoupon` compounds the daily fixings over the accrual period
  with a spread added to the compounded rate and the ISDA 2021 variants: lookback, lockout (rate cut-off) and observation
  shift; past fixings come from the history, future ones from the curve, with an exact `P(start) / P(end)` shortcut
  when there is no lockout. `OvernightLeg.Build` creates a leg from a `Schedule` with a payment lag. Results agree with
  QuantLib 1.44 `OvernightIndexedCoupon` within 1e-12 on the rate (149 unit cases and 120 random ones in
  `tools/QuantLibParity`, observed 1e-14). An observation shift without lookback changes nothing, as in QuantLib with an
  explicit `lookbackDays = 0`; QuantLib with the argument left null overstates the rate on accrual dates that are not
  business days, which is not reproduced.
- **`UsGovernmentSecuritiesCalendar`** (`Market`), the SIFMA bond-market calendar (`Instance`) and the SOFR calendar
  (`Sofr`), matching QuantLib 1.44 `UnitedStates(GovernmentBond)` and `UnitedStates(SOFR)` on every day from 1990 to 2070.
  The NYSE calendar does not fit SOFR (Columbus and Veterans days, Good Friday).

### Fixed

- **Euribor end-of-month rule and forward-start date** (`Market`). `Deposit.FromTenor` and `ForwardRateAgreement.FromTenors` with
  `endOfMonth` only rolled to the end of the target month when the start date was a calendar month end; QuantLib's
  `Calendar::advance` (hence its Euribor index) does it when the start is the last business day of its month, so a 6M deposit from
  Friday 28 November 2025 ended on 28 May 2026 instead of 29 May. `VanillaSwap.FromForwardTenor` rolled the forward start with
  the swap's ModifiedFollowing convention; QuantLib's `MakeVanillaSwap` / `SwapRateHelper` add the forward start to the spot date
  as a plain period and roll it Following (Preceding if negative), so a 5Y forward start falling on Sunday 30 June 2030 is Monday
  1 July, not Friday 28 June. Both now agree with QuantLib 1.44; other behaviour is unchanged.
- **End-of-month schedules on a last business day, and dates that roll onto the same day** (`Market`). `ScheduleBuilder` with
  the end-of-month rule only snapped the interior dates when the anchor was a calendar month end; QuantLib also does it when
  the anchor is the last business day of its month (a Friday 30 October when the 31st is a Saturday), so a 18-month schedule
  from 30 April 2025 to 30 October 2026 had its interior date on 30 October 2025 instead of 31 October. It also kept a
  generated date that rolls onto the same business day as its neighbour (the effective date 30 May 2025 and the grid date
  31 May 2025 rolled back to the 30th: an empty first period), and a snapped next-to-last date landing on the termination
  date. Both now follow QuantLib 1.44 `Schedule` (60000 random schedules around month ends agree).
- **Actual/Actual ICMA on end-of-month schedules** (`Market`). The notional periods before and after the reference period
  of a long stub ignored the end-of-month rule (six months before 28 February was 28 August, not 31 August), so a long
  first or last coupon on a month-end schedule had a slightly wrong year fraction. `DayCountContext.EndOfMonth` carries
  the rule; `Schedule` sets it.
- **Interior stubs of schedules with an explicit first or next-to-last date** (`Market`). `ScheduleBuilder` marked every
  interior period as regular, including the one between a Backward first date (or a Forward next-to-last date) and the
  grid, so under Actual/Actual ICMA such a stub accrued a whole period: a 3-month stub on a semiannual bond paid 2.0
  instead of 1.0 per 100. That period is now a stub, measured against the notional period on the grid side.
- **Actual/Actual AFB ending on 28 February** (`Market`). Counting whole years back from 28 February did not land on
  29 February in a leap year (ISDA memo rule): 1 Mar 2023 -> 28 Feb 2025 gave 1.99726 instead of 2. Found by comparing
  with QuantLib 1.44, which now agrees on every tested date pair.
- **Accrued interest of a coupon paid before the end of its period** (`Market`). With a payment date rolled back
  (Preceding, or ModifiedFollowing at a month end), `FixedRateBond.AccruedInterest` still accrued a coupon already paid
  to the seller, which made the clean price one coupon too low on those days. It is now minus the days to the end of the
  period, as for an ex-coupon settlement, and zero once the final payment is made.
- **BFGS false convergence at the edge of a domain** (`Numerics`). A finite-difference slope that could not be computed
  was reported as zero, so a start within one step of a non-finite region passed the gradient test at iteration 0. A
  one-sided difference is now used when one side exists; a start with no finite side is rejected.
- **`HistoricalRisk.Decompose` with a non-positive VaR** (`Risk`). It threw and discarded the ES allocation already
  computed. A negative VaR is now allocated like a positive one; a VaR of exactly zero gives NaN marginal and component
  VaR and keeps the ES and incremental figures. `MonteCarloVarResult.Decompose` follows.

### Changed

- **`samples/02-YieldCurve` is a post-LIBOR curve sample** (`samples`). It builds an EStr OIS curve and a Euribor 6M curve
  discounted on it, prices a swap on both curves and calibrates a dual-curve Hull-White model to normal-volatility swaptions; the
  fixed-rate bond part moved out (the bond API is unchanged). Its illustrative Euribor deposit and FRA quotes give a smooth
  24-28 bp zero-rate basis to EStr along the whole curve instead of a kink at the 2-year swap.
- **Heston COS default of 4096 cosine terms instead of 512** (`ClosedForm`). With large vol of vol and strong correlation
  (xi = 1, rho = -0.9, Feller condition violated) 512 terms left errors up to 1.2% of the price against QuantLib 1.44
  `AnalyticHestonEngine`, and `HestonCalibrator` used the same default, so a calibration crossing that region priced with
  that error. `HestonKernels.DefaultTerms` is now 4096 (below 1e-8 absolute, forward 100, from T = 0.25 to 10 on that
  case). A price costs 8 times more: pass `terms: 512` (or `HestonCalibrationOptions.Terms = 512`) to keep the former speed
  on mild parameter sets, where 512 terms already give 1e-9. The GPU benchmark keeps N = 512 so that its published
  timings stay comparable.
- **`Risk.Backtesting` is now `Risk.VarBacktest`.** The old name clashed with the `InFine.QuantFinance.Backtesting`
  namespace and did not resolve in code referencing both packages. `Backtesting` remains as an obsolete forwarder.

## [1.15.1] - 2026-10-17

First public release. The library was extracted from an internal research codebase; this entry
summarises the feature set by area. Everything runs on plain .NET 8; the Hybridizer paths (CUDA) are optional and are
described in [docs/gpu.md](docs/gpu.md).

### Added

- **Packaging.** Fourteen NuGet packages (`InFine.QuantFinance.*`, see [docs/packaging.md](docs/packaging.md)) with symbol
  packages (`.snupkg`), SourceLink to the exact commit, XML documentation, README and icon, versioned from git tags with
  MinVer. A release workflow builds, tests, packs, publishes to nuget.org and creates the GitHub Release.
- **Kernel-compatible foundations.** Executors (`SequentialExecutor`, `SingleBlockParallelExecutor`,
  `MultiBlockParallelExecutor`), `alignedindex` and reductions that run the same loop sequentially, on threads or as a
  CUDA kernel through Hybridizer (`Scheduling`). Concept interfaces (spot, Brownian, schedule, discounting, rate,
  volatility) composed through generics, so each combination is specialised without virtual calls (`Models`).
- **Closed-form pricing** (`ClosedForm`). Black-Scholes-Merton and Black-76 prices with analytic Greeks (delta, gamma,
  vega, theta, rho, dividend rho, vanna, volga, dual delta), robust normal distribution (Cody erfc, AS241 inverse),
  implied volatility, barrier, geometric Asian and lookback options, Heston by Fourier cosine with calibration,
  Hull-White zero-coupon bond options, caps/floors and swaptions (Jamshidian) with calibration, multi-asset references
  (Margrabe, Stulz, geometric basket).
- **Monte Carlo** (`Random`, `Models`, `Payoffs`, `LongstaffSchwartz`). MRG32K3A, Philox and scrambled Sobol generators
  (Joe-Kuo direction numbers), Brownian bridge, MKL and cuRAND wrappers. Black-Scholes-Merton, Heston, correlated
  multi-asset log-normal and one-factor Hull-White diffusions, curve-based discounting. Payoffs: European, Asian,
  barrier and lookback options, variance swaps, baskets, best-of / worst-of and Athena / Phoenix autocallables with a
  control variate for Asians. Longstaff-Schwartz pricing of American options.
- **Sensitivities** (`Arithmetic`, `Models`, `Payoffs`, `ClosedForm`). Forward-mode dual numbers (`Dual`, `Dual4`) and
  dual counterparts of the Black-Scholes pricers and diffusions; pathwise Monte Carlo Greeks; hand-written adjoint
  (reverse-mode) Greeks for log-normal, correlated log-normal and Heston paths, which give every first-order
  sensitivity in one backward sweep (measured cost 1.4 valuations for 110 sensitivities).
- **Market objects** (`Market`). Dates, holiday calendars (weekends, TARGET, NYSE, London, joint), day counters,
  schedule generation, deposits, FRAs, swaps, bonds, bootstrapped and interpolated yield curves, and the compilation of
  a curve and a schedule onto a simulation grid for the kernels.
- **Volatility surfaces** (`Volatility`). Raw SVI and SSVI slices, butterfly and calendar arbitrage checks, calibration
  of one expiry or a whole surface (arbitrage-free by construction with SSVI), surfaces with Black-76 prices.
- **Risk** (`Risk`). Returns, sample / EWMA / Ledoit-Wolf covariance, historical and parametric VaR and ES with Euler
  decomposition, Monte Carlo VaR by full revaluation (host and GPU kernels, Philox or Sobol), scenario stress tests with
  attribution and reverse stress.
- **Portfolio construction** (`Portfolio`). Risk parity and risk budgeting, a Goldfarb-Idnani quadratic-programming
  solver, mean-variance optimisation with constraints (frontier, maximum Sharpe, tracking error), Black-Litterman.
- **Time series** (`TimeSeries`). Performance statistics (return, volatility, Sharpe, Sortino, drawdown, Calmar,
  rolling measures), GARCH(1,1) maximum-likelihood estimation with normal or Student-t innovations, forecasts and
  simulation, factor regression and factor covariance models.
- **Backtesting** (`Backtesting`). A return panel with no look-ahead, built-in strategies, a rebalancing engine with
  costs, turnover, cash and leverage, and a parallel stationary block bootstrap (also as a GPU kernel).
- **Numerical building blocks** (`Numerics`). Interpolation kernels, Levenberg-Marquardt, BFGS, finite differences,
  Cholesky (plain, pivoted, robust), symmetric eigen-decomposition, nearest correlation matrix.
- **Excel add-in** (not a NuGet package). `QF.*` worksheet functions for pricing, implied volatility, dates, curves,
  SVI fitting and portfolio risk, shipped as an `.xll`; see [docs/excel.md](docs/excel.md).
- **GPU.** On-demand CUDA satellite generation with Hybridizer on Windows and Linux, GPU = CPU checks of every kernel
  entry point, nightly GPU CI; see [docs/gpu.md](docs/gpu.md).

### Known limitations

- Only equity-style products and a short-rate model exist; no multi-curve rates, credit or FX coverage.
- The CUDA satellite (`InFine.QuantFinance_CUDA.dll`) is generated from the repository and is not part of the NuGet
  packages. The packages reference `Hybridizer.Runtime.CUDAImports` 3.7.1, an AMD64-stamped assembly: code that touches
  Hybridizer types needs an x64 process.
- Longstaff-Schwartz cannot run on the device yet (it hands host-created delegates to its kernels).
- AVX / OMP binaries are not produced.
- XML documentation is incomplete: some public members have no summary and some parameters are undocumented.

[Unreleased]: https://github.com/infineco/quant-finance-library/compare/v1.15.1...HEAD
[1.15.1]: https://github.com/infineco/quant-finance-library/releases/tag/v1.15.1
