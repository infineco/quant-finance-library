"""Volatility: Dupire local volatility on SSVI (LocalVolatilitySurface) vs QuantLib, vs an independent call-price Dupire,
and the finite-difference prices under it vs QuantLib's local-volatility finite-difference engine.

Three families on the same SSVI surface (spot 100, r = 3%, q = 1.5%, rho = -0.4, eta = 0.9, gamma = 0.4, pillars 182/365/730/
1095 days with theta 0.02/0.045/0.10/0.17, theta linear in t, T = days/365):

* ``Local volatility vs QuantLib``: ``ql.LocalVolSurface`` over a ``ql.BlackVarianceSurface`` ("bicubic") built from the SSVI
  implied vols on a dense grid. QuantLib differentiates its OWN interpolated variance surface, so this family measures the
  formula plus QuantLib's bicubic interpolation error on a 1-unit strike grid; it is a cross-check, not an independent
  closed form (QuantLib has no SSVI local vol), and the tolerance is the generic one.
* ``Local volatility vs Dupire call-price form``: an independent computation in Python (mpmath, 40 digits): Dupire's
  equation in call prices with a dividend yield, sigma^2 = (C_T + (r - q) K C_K + q C) / (K^2 C_KK / 2), with
  C(T, K) = exp(-rT) Black76(F(T), K, sigma_imp(T, K), T) from the exact SSVI formula and 5-point central differences
  (h_T = 1e-6 T, h_K = 1e-6 K: truncation O(h^4) ~ 1e-24, rounding 1e-40 / h^2). No QuantLib involved; tolerance generic.
* ``Local-vol PDE price ...``: European options (out of the money: puts for k < 0, calls otherwise) priced by
  ``FdBlackScholesVanillaEngine`` with ``LocalVolatilities.FromSurface`` against ``ql.FdBlackScholesVanillaEngine(process, tGrid,
  xGrid, dampingSteps, Douglas, localVol=True)`` whose process holds the same bicubic ``ql.BlackVarianceSurface`` (so QuantLib
  differentiates ITS interpolation), both on the same grid sizes, and against the EXACT price: Black-76 on the SSVI implied
  volatility, which is what a perfect local-volatility pricer returns (Dupire). Three rows per case: InFine vs QuantLib, InFine
  vs exact, QuantLib vs exact. The first two use a documented tolerance, see ``PDE_TOLERANCE``.
"""
import math

import mpmath as mp
import QuantLib as ql

NAME = "localvol"

SPOT, R, Q = 100.0, 0.03, 0.015
RHO, ETA, GAMMA = -0.4, 0.9, 0.4
PILLAR_DAYS = [182, 365, 730, 1095]
PILLARS = [d / 365 for d in PILLAR_DAYS]
THETAS = [0.02, 0.045, 0.10, 0.17]
QL_POINTS = [(0.75, 100), (0.75, 85), (0.75, 120), (1.5, 100), (1.5, 80), (1.5, 125), (2.5, 100), (2.5, 90), (2.5, 115)]
# Independent family: the QuantLib points plus a grid over times before the first pillar, between pillars and near the last.
DUPIRE_T = [0.3, 0.75, 1.5, 2.5, 2.9]
DUPIRE_K = [70.0, 85.0, 100.0, 120.0, 150.0]
REFERENCE_DATE = (8, ql.December, 2026)
EXPIRY_STEP_DAYS, MAX_DAYS = 5, 1400
STRIKES = [float(k) for k in range(40, 301)]

# --- finite-difference prices under the local volatility -------------------------------------------------------------
PDE_DAYS = [274, 548, 912]                 # 0.75, 1.50 and 2.50 years, none on a pillar (182/365/730/1095 days)
PDE_LOG_MONEYNESS = [-0.3, -0.1, 0.1, 0.3]  # K = F(T) exp(k); put when k < 0, call otherwise (out of the money)
PDE_TIME_STEPS, PDE_SPACE_NODES, PDE_DAMPING = 200, 200, 2   # QuantLib tGrid, xGrid, dampingSteps and the InFine PdeOptions
# QuantLib's local volatility is the Dupire formula on its bicubic interpolation of the variance surface, which is not
# smooth enough far in the wings of the grid (a negative local variance is an exception unless it is overwritten). The
# engine overwrites an illegal value with this volatility; it only acts where the density is below 1e-4 of the mass (0.2 and
# 0.6 give the same prices to the digits printed, at 200, 400 and 800 nodes).
QL_ILLEGAL_LOCAL_VOL = 0.3
# Tolerance of the comparisons, absolute, in price units on a spot of 100 (prices from 0.3 to 14):
#  * InFine vs exact: the discretisation error of InFine's scheme on 200 x 200 nodes (worst measured 1.4e-3, on the 2.5-year
#    out-of-the-money call, i.e. 1.4e-4 of the price), with a margin of 1.8.
#  * InFine vs QuantLib: the sum of the two errors against the exact price: |QL - exact| (QuantLib's interpolation error plus its
#    own discretisation, measured in the third row) plus the InFine bound above. A difference above that is a gap.
PDE_TOLERANCE_INFINE = 2.5e-3
QL_ERROR_BOUND = 7.0e-3   # QuantLib vs exact: measured 5.4e-3 (200 nodes) to 5.6e-3 (400 and 800 nodes), the interpolation error


def theta(t):
    """ATM total variance, linear between pillars, theta_1 t / T_1 before and theta_n t / T_n after (theta_0 = 0)."""
    if t <= PILLARS[0]:
        return THETAS[0] * t / PILLARS[0]
    if t >= PILLARS[-1]:
        return THETAS[-1] * t / PILLARS[-1]
    for i in range(len(PILLARS) - 1):
        if PILLARS[i] <= t <= PILLARS[i + 1]:
            return THETAS[i] + (t - PILLARS[i]) / (PILLARS[i + 1] - PILLARS[i]) * (THETAS[i + 1] - THETAS[i])


def total_variance(t, k, mod=math):
    """SSVI total variance w(t, k) = theta/2 (1 + rho phi k + sqrt((phi k + rho)^2 + 1 - rho^2)), phi = eta theta^-g (1+theta)^(g-1)."""
    th = theta(t)
    phi = ETA / (th ** GAMMA * (1 + th) ** (1 - GAMMA))
    x = phi * k + RHO
    return th / 2 * (1 + RHO * phi * k + mod.sqrt(x * x + 1 - RHO * RHO))


def forward(t, mod=math):
    return SPOT * mod.exp((R - Q) * t)


def implied_vol(t, strike):
    return math.sqrt(total_variance(t, math.log(strike / forward(t)), math) / t)


def quantlib_black_variance_surface():
    """(reference date, day counter, bicubic ql.BlackVarianceSurface) of the SSVI implied vols on the dense grid."""
    ref = ql.Date(*REFERENCE_DATE)
    ql.Settings.instance().evaluationDate = ref
    dc = ql.Actual365Fixed()
    days = sorted(set(range(EXPIRY_STEP_DAYS, MAX_DAYS, EXPIRY_STEP_DAYS)) | set(PILLAR_DAYS))
    dates = [ref + d for d in days]
    vols = ql.Matrix(len(STRIKES), len(dates))
    for j, d in enumerate(days):
        for i, strike in enumerate(STRIKES):
            vols[i][j] = implied_vol(d / 365, strike)
    surface = ql.BlackVarianceSurface(ref, ql.NullCalendar(), dates, STRIKES, vols, dc,
                                      ql.BlackVarianceSurface.ConstantExtrapolation,
                                      ql.BlackVarianceSurface.ConstantExtrapolation, "bicubic")
    surface.enableExtrapolation()
    return ref, dc, surface


def quantlib_local_vols(points):
    ref, dc, surface = quantlib_black_variance_surface()
    lv = ql.LocalVolSurface(ql.BlackVolTermStructureHandle(surface),
                            ql.YieldTermStructureHandle(ql.FlatForward(ref, R, dc)),
                            ql.YieldTermStructureHandle(ql.FlatForward(ref, Q, dc)), SPOT)
    return [lv.localVol(t, k) for t, k in points]


def exact_prices(cases):
    """Black-76 on the exact SSVI implied volatility: the price any exact local-volatility pricer must return (Dupire)."""
    def cdf(x):
        return 0.5 * math.erfc(-x / math.sqrt(2.0))
    out = []
    for c in cases:
        t, strike, sign = c["t"], c["strike"], c["sign"]
        f = forward(t)
        sd = math.sqrt(total_variance(t, math.log(strike / f), math))
        d1 = (math.log(f / strike) + 0.5 * sd * sd) / sd
        out.append(math.exp(-R * t) * sign * (f * cdf(sign * d1) - strike * cdf(sign * (d1 - sd))))
    return out


def quantlib_pde_prices(cases):
    """ql.FdBlackScholesVanillaEngine with localVol=True on the process holding the bicubic variance surface."""
    ref, dc, surface = quantlib_black_variance_surface()
    process = ql.GeneralizedBlackScholesProcess(
        ql.QuoteHandle(ql.SimpleQuote(SPOT)),
        ql.YieldTermStructureHandle(ql.FlatForward(ref, Q, dc)),
        ql.YieldTermStructureHandle(ql.FlatForward(ref, R, dc)),
        ql.BlackVolTermStructureHandle(surface))
    out = []
    for c in cases:
        payoff = ql.PlainVanillaPayoff(ql.Option.Call if c["sign"] > 0 else ql.Option.Put, c["strike"])
        option = ql.VanillaOption(payoff, ql.EuropeanExercise(ref + c["days"]))
        option.setPricingEngine(ql.FdBlackScholesVanillaEngine(
            process, PDE_TIME_STEPS, PDE_SPACE_NODES, PDE_DAMPING, ql.FdmSchemeDesc.Douglas(), True, QL_ILLEGAL_LOCAL_VOL))
        out.append(option.NPV())
    return out


def pde_cases():
    cases = []
    for days in PDE_DAYS:
        t = days / 365
        for k in PDE_LOG_MONEYNESS:
            cases.append(dict(days=days, t=t, k=k, strike=forward(t) * math.exp(k), sign=1 if k >= 0 else -1))
    return cases


def dupire_call_price_local_vols(points):
    mp.mp.dps = 40
    rate, div, spot = mp.mpf(R), mp.mpf(Q), mp.mpf(SPOT)

    def call(T, K):
        T, K = mp.mpf(T), mp.mpf(K)
        F = forward(T, mp)
        w = total_variance(T, mp.log(K / F), mp)
        sd = mp.sqrt(w)
        d1 = (mp.log(F / K) + w / 2) / sd
        return mp.exp(-rate * T) * (F * mp.ncdf(d1) - K * mp.ncdf(d1 - sd))

    def d1(f, x, h):
        return (f(x - 2 * h) - 8 * f(x - h) + 8 * f(x + h) - f(x + 2 * h)) / (12 * h)

    def d2(f, x, h):
        return (-f(x - 2 * h) + 16 * f(x - h) - 30 * f(x) + 16 * f(x + h) - f(x + 2 * h)) / (12 * h * h)

    out = []
    for t, k in points:
        t, k = mp.mpf(t), mp.mpf(k)
        ct = d1(lambda T: call(T, k), t, mp.mpf("1e-6") * t)
        ck = d1(lambda K: call(t, K), k, mp.mpf("1e-6") * k)
        ckk = d2(lambda K: call(t, K), k, mp.mpf("1e-6") * k)
        variance = (ct + (rate - div) * k * ck + div * call(t, k)) / (k * k * ckk / 2)
        out.append(float(mp.sqrt(variance)))
    return out


def run(h, rec):
    cases = pde_cases()
    ql_pts = QL_POINTS
    dup_pts = [(t, k) for t in DUPIRE_T for k in DUPIRE_K]
    points = ql_pts + dup_pts
    inf = h.run(NAME, {"spot": SPOT, "r": R, "q": Q, "rho": RHO, "eta": ETA, "gamma": GAMMA, "pillars": PILLARS,
                       "thetas": THETAS, "t": [p[0] for p in points], "strike": [p[1] for p in points],
                       "pdeT": [c["t"] for c in cases], "pdeStrike": [c["strike"] for c in cases],
                       "pdeSign": [c["sign"] for c in cases], "pdeTimeSteps": PDE_TIME_STEPS,
                       "pdeSpaceNodes": PDE_SPACE_NODES, "pdeDampingSteps": PDE_DAMPING})
    assert all(inf["regular"]), "a comparison point hit a local-variance floor"
    mine_ql, mine_dup = inf["localVol"][:len(ql_pts)], inf["localVol"][len(ql_pts):]

    for (t, k), a, b in zip(ql_pts, mine_ql, quantlib_local_vols(ql_pts)):
        rec.add("Local volatility vs QuantLib", f"t={t:g} K={k:g}", a, b,
                note="ql.LocalVolSurface over ql.BlackVarianceSurface(bicubic) on the SSVI implied vols (expiries every 5 days "
                     "+ pillars to 1400 days, strikes 40..300 step 1, constant extrapolation), flat r, q, Actual365Fixed; "
                     "QuantLib differentiates its interpolated surface, so its interpolation error is part of the difference")
    for (t, k), a, b in zip(dup_pts, mine_dup, dupire_call_price_local_vols(dup_pts)):
        rec.add("Local volatility vs Dupire call-price form", f"t={t:g} K={k:g}", a, b,
                note="independent: mpmath 40 digits, Black76 prices from the exact SSVI formula, 5-point central differences "
                     "of C in T and K, Dupire with dividend yield")

    exact = exact_prices(cases)
    qlp = quantlib_pde_prices(cases)
    grid = f"{PDE_TIME_STEPS} time steps x {PDE_SPACE_NODES} space nodes, {PDE_DAMPING} damping steps"
    for c, mine, q, e in zip(cases, inf["pdePrice"], qlp, exact):
        case = f"{'call' if c['sign'] > 0 else 'put'} T={c['t']:.4f} k={c['k']:g}"
        ql_error = abs(q - e)
        ok = abs(mine - q) <= ql_error + PDE_TOLERANCE_INFINE
        rec.add("Local-vol PDE price vs QuantLib", case, mine, q, status="close" if ok else "gap",
                note=f"InFine FdBlackScholesVanillaEngine + LocalVolatilities.FromSurface vs ql.FdBlackScholesVanillaEngine(localVol=True, "
                     f"illegalLocalVolOverwrite={QL_ILLEGAL_LOCAL_VOL}) over the bicubic BlackVarianceSurface, both on {grid}; "
                     f"tolerance |QuantLib - exact| ({ql_error:.2e}) + {PDE_TOLERANCE_INFINE:.0e}")
        rec.add("Local-vol PDE price vs exact SSVI price", case, mine, e,
                status="close" if abs(mine - e) <= PDE_TOLERANCE_INFINE else "gap",
                note=f"InFine PDE on {grid} against Black-76 on the SSVI implied vol (Dupire: the exact price); tolerance {PDE_TOLERANCE_INFINE:.0e}")
        rec.add("QuantLib local-vol PDE price vs exact SSVI price", case, q, e,
                status="close" if ql_error <= QL_ERROR_BOUND else "gap",
                note="QuantLib's own error: its Dupire formula differentiates the bicubic interpolation of the implied variance "
                     "(a systematic error that does not shrink with the grid, measured 5.6e-3 on the 2.5-year put at 200, 400 "
                     "and 800 nodes, 1.2e-3 of the price); tolerance 7e-3 documents it")
