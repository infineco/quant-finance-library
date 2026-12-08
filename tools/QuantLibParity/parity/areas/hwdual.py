"""Hull-White on two curves vs QuantLib 1.44: dual-curve market prices, model prices, and calibration.

The short rate lives on the discount (OIS, EStr-like) curve D, the index (Euribor-like) forecasts on a second curve F; the model
assumes a deterministic ratio rho = (F(S) / F(E)) (D(E) / D(S)) between the forecast and the discount forward factor of every
period (HullWhiteKernels.cs derives the formulas). QuantLib's SwaptionHelper / CapHelper compute the *market* price dual-curve
(annuity on D, forward on the index's own curve), but its model engines ignore the basis: JamshidianSwaptionEngine reads only
the fixed leg (the floating leg is the par floater of the model curve) and AnalyticCapFloorEngine prices (1 + tau K) bond puts
of strike 1 / (1 + tau K). Hence three kinds of rows:

  * market prices of the InFine targets vs ``marketValue()`` of the helpers (a pure comparison: identical);
  * model prices with the index forecasting on the discount curve (one curve, QuantLib and InFine agree), and with the Euribor
    curve: InFine's single-curve Swaption / Cap equal QuantLib's engines (they ignore the basis too), while the dual-curve
    prices are a documented difference (allowlist ``hw-dual-quantlib-ignores-basis``);
  * the dual-curve prices against an independent numerical integration written here in mpmath (20 digits): the payoff of the swap
    value, or of the Euribor coupon from its definition, integrated over the Gaussian state at expiry in the RISK-NEUTRAL measure
    (E[exp(-int r) g(x)] with the joint Gaussian (x, int x): the integral of x given x is closed-form), with the zero-coupon bond
    in Brigo-Mercurio's form A(t, T) exp(-B r). This shares neither the forward-measure shift nor Jamshidian's decomposition
    with the library.

Calibration: six ATM normal-vol swaptions; QuantLib calibrates its basis-ignoring model value to the dual-curve market price
(LevenbergMarquardt, Jamshidian); InFine run in the same configuration agrees, and the dual-curve (exact) calibration is checked
by repricing the grid with the independent integrator.
"""
import math

import mpmath as mp
import QuantLib as ql

NAME = "hwdual"
mp.mp.dps = 20

TODAY = ql.Date(15, 1, 2026)
DC = ql.Actual365Fixed()
CAL = ql.NullCalendar()
RPE = ql.BlackCalibrationHelper.RelativePriceError
A, SIGMA, SHIFT = 0.05, 0.009, 0.02

NODES = [0, 1, 2, 3, 5, 7, 10, 15, 20, 31]
ZD = [0.0190, 0.0190, 0.0198, 0.0210, 0.0228, 0.0245, 0.0262, 0.0280, 0.0288, 0.0290]
BASIS = [0.0030, 0.0030, 0.0031, 0.0032, 0.0034, 0.0035, 0.0036, 0.0036, 0.0035, 0.0034]
ZF = [z + b for z, b in zip(ZD, BASIS)]

KINDS = {"normal": (ql.Normal, 0.0, 0.0085), "shifted": (ql.ShiftedLognormal, SHIFT, 0.35), "lognormal": (ql.ShiftedLognormal, 0.0, 0.30)}
VOLS = {k: v[2] for k, v in KINDS.items()}
SWAPTION_GRID = [(ey, ty, koff) for ey in (1, 2, 5, 10) for ty in (2, 5, 10) for koff in (-0.01, 0.0, 0.01)]
CAP_LENGTHS = [2, 3, 4, 5, 7, 10]
CAL_GRID = [(1, 5, 0.0095), (2, 5, 0.0092), (5, 5, 0.0085), (10, 5, 0.0075), (1, 10, 0.0090), (5, 10, 0.0070)]
# swaptions integrated in mpmath (a subset of the grid, payer and receiver) and with a 2-day spot lag between expiry and start
MP_SWAPTIONS = [(1, 5, -0.01), (2, 5, 0.01), (5, 5, 0.0), (10, 10, 0.01), (5, 10, -0.01), (2, 10, 0.0)]
MP_CAPS = [2, 5]
LAG_SWAPTIONS = [(1, 5, 2, -0.005), (3, 4, 2, 0.01), (5, 10, 2, 0.0)]


def _t(d):
    return (d - TODAY) / 365.0


def _curve(z):
    dates = [TODAY + int(round(365 * y)) for y in NODES]
    return ql.DiscountCurve(dates, [math.exp(-zz * y) for zz, y in zip(z, NODES)], DC)


# ---------------------------------------------------------------------------------------------------- mpmath reference
class _MpCurve:
    """exp(-z_i t_i) at the nodes, log-linear in between: the curve of the harness, in mp arithmetic."""

    def __init__(self, z):
        self.t = [mp.mpf(y) for y in NODES]
        self.l = [-mp.mpf(zz) * y for zz, y in zip(z, NODES)]

    def _seg(self, t):
        i = 1
        while i < len(self.t) - 1 and t > self.t[i]:
            i += 1
        return i

    def log_df(self, t):
        t = mp.mpf(t)
        i = self._seg(t)
        w = (t - self.t[i - 1]) / (self.t[i] - self.t[i - 1])
        return self.l[i - 1] + w * (self.l[i] - self.l[i - 1])

    def df(self, t):
        return mp.e ** self.log_df(t)

    def fwd(self, t):
        i = self._seg(mp.mpf(t))
        return -(self.l[i] - self.l[i - 1]) / (self.t[i] - self.t[i - 1])


class _MpHw:
    """Brigo-Mercurio one-factor Hull-White on the discount curve; risk-neutral Gaussian integration of a payoff at expiry."""

    def __init__(self, a, sigma, disc, fcst):
        self.a, self.s, self.D, self.F = mp.mpf(a), mp.mpf(sigma), disc, fcst
        self._memo, self._rho = {}, {}

    def B(self, t, T):
        return (1 - mp.e ** (-self.a * (T - t))) / self.a

    def _coef(self, t, T):
        """(ln A(t, T) - B(t, T) phi(t), B(t, T)), so that P(t, T) = exp(coef0 - B x); memoised."""
        key = (t, T)
        c = self._memo.get(key)
        if c is None:
            a, s = self.a, self.s
            tt, TT = mp.mpf(t), mp.mpf(T)
            b = self.B(tt, TT)
            f0 = self.D.fwd(tt)
            ln_a = self.D.log_df(TT) - self.D.log_df(tt) + b * f0 - s * s / (4 * a) * (1 - mp.e ** (-2 * a * tt)) * b * b
            phi = f0 + s * s / 2 * self.B(0, tt) ** 2
            c = self._memo[key] = (ln_a - b * phi, b)
        return c

    def P(self, t, T, x):
        """P(t, T) = A(t, T) exp(-B(t, T) r(t)) with r(t) = x + phi(t) (Brigo-Mercurio 3.39 and the phi of section 3.3)."""
        c0, b = self._coef(t, T)
        return mp.e ** (c0 - b * x)

    def rho(self, s, e):
        key = (s, e)
        r = self._rho.get(key)
        if r is None:
            r = self._rho[key] = self.F.df(s) / self.F.df(e) * (self.D.df(e) / self.D.df(s))
        return r

    def risk_neutral(self, expiry, g):
        """E[exp(-int_0^T r) g(x(T))] for a payoff g that is monotone in x (one sign change: the kink is located and split)."""
        a, s, T = self.a, self.s, mp.mpf(expiry)
        v = s * s * (1 - mp.e ** (-2 * a * T)) / (2 * a)  # Var x(T)
        j = (T - 2 * self.B(0, T) + (1 - mp.e ** (-2 * a * T)) / (2 * a)) / (a * a)  # int_0^T B(0, s)^2 ds
        var_i = s * s * j  # Var int_0^T x ds
        c = s * s * self.B(0, T) ** 2 / 2  # Cov(x(T), int x)
        phi_int = -self.D.log_df(T) + s * s / 2 * j  # int_0^T phi
        sd = mp.sqrt(v)
        w = mp.e ** (-phi_int + (var_i - c * c / v) / 2)

        def integrand(x):
            return g(x) * mp.e ** (-x * x / (2 * v) - c * x / v) / mp.sqrt(2 * mp.pi * v)

        lo, hi = -14 * sd, 14 * sd
        glo, ghi = g(lo), g(hi)
        if (glo > 0) == (ghi > 0):
            return w * mp.quad(integrand, mp.linspace(lo, hi, 9)) if glo > 0 else mp.mpf(0)
        root = mp.findroot(g, (lo, hi), solver="anderson", tol=mp.mpf(10) ** -22, maxsteps=200)
        if glo > 0:
            return w * mp.quad(integrand, mp.linspace(lo, root, 7))
        return w * mp.quad(integrand, mp.linspace(root, hi, 7))

    def swap_value(self, expiry, pay, acc, K, starts, ends, x):
        """Value at expiry of the payer swap: floating coupons rho_i P(S_i) - P(E_i) minus the fixed leg."""
        v = mp.mpf(0)
        for s, e in zip(starts, ends):
            v += self.rho(s, e) * self.P(expiry, s, x) - self.P(expiry, e, x)
        for p, tau in zip(pay, acc):
            v -= K * tau * self.P(expiry, p, x)
        return v

    def swaption(self, sign, expiry, pay, acc, K, starts, ends):
        return self.risk_neutral(expiry, lambda x: sign * self.swap_value(expiry, pay, acc, K, starts, ends, x))

    def caplet(self, sign, start, end, tau, K):
        """The Euribor coupon from its definition: tau L = rho / P(S, E; x) - 1 paid at E, discounted to S by P(S, E; x)."""
        rho = self.rho(start, end)

        def g(x):
            p = self.P(start, end, x)
            return sign * p * (rho / p - 1 - tau * K)

        return self.risk_neutral(start, g)


# ---------------------------------------------------------------------------------------------------- run
def run(h, rec):
    ql.Settings.instance().evaluationDate = TODAY
    hd = ql.YieldTermStructureHandle(_curve(ZD))
    hf = ql.YieldTermStructureHandle(_curve(ZF))
    model = ql.HullWhite(hd, A, SIGMA)
    jam = ql.JamshidianSwaptionEngine(model, hd)
    cap_engine = ql.AnalyticCapFloorEngine(model, hd)

    def index_on(handle):
        return ql.IborIndex("TEST6M", ql.Period(6, ql.Months), 0, ql.EURCurrency(), CAL, ql.Unadjusted, False, DC, handle)

    def swpn(idx, ey, ty, kind, strike=None, vol=None):
        vt, shift, v0 = KINDS[kind]
        return ql.SwaptionHelper(ql.Period(ey, ql.Years), ql.Period(ty, ql.Years), ql.QuoteHandle(ql.SimpleQuote(v0 if vol is None else vol)),
                                 idx, ql.Period(1, ql.Years), DC, DC, hd, RPE, ql.nullDouble() if strike is None else strike, 1.0, vt, shift)

    def caph(idx, length, kind):
        vt, shift, v0 = KINDS[kind]
        return ql.CapHelper(ql.Period(length, ql.Years), ql.QuoteHandle(ql.SimpleQuote(v0)), idx, ql.Semiannual, DC, False, hd, RPE, vt, shift)

    def legs(hp):
        und = hp.underlying()
        fixed = [ql.as_fixed_rate_coupon(c) for c in und.fixedLeg()]
        floating = [ql.as_floating_rate_coupon(c) for c in und.floatingLeg()]
        return dict(pay=[_t(c.date()) for c in fixed], acc=[c.accrualPeriod() for c in fixed],
                    starts=[_t(c.accrualStartDate()) for c in floating], ends=[_t(c.accrualEndDate()) for c in floating])

    sets_in, refs = [], []
    for label, forecast, handle in [("dual", True, hf), ("single", False, hd)]:
        idx = index_on(handle)
        swaptions, sw_ref = [], []
        for (ey, ty, koff) in SWAPTION_GRID:
            atm = swpn(idx, ey, ty, "normal").swaptionStrike()
            K = atm + koff
            hp = {k: swpn(idx, ey, ty, k, K) for k in KINDS}
            hp["normal"].setPricingEngine(jam)
            sign = -1 if K <= atm else 1  # SwaptionHelper: receiver when strike <= forward, payer above
            swaptions.append(dict(ey=ey, ty=ty, koff=koff, expiry=_t(hp["normal"].swaptionExpiryDate()), K=K, type=sign, **legs(hp["normal"])))
            sw_ref.append(dict(market={k: v.marketValue() for k, v in hp.items()}, model=hp["normal"].modelValue(), forward=atm))
        caps, cap_ref = [], []
        for length in CAP_LENGTHS:
            hp = {k: caph(idx, length, k) for k in KINDS}
            hp["normal"].setPricingEngine(cap_engine)
            start, end = TODAY + ql.Period(6, ql.Months), TODAY + ql.Period(length, ql.Years)
            fsch = ql.Schedule(start, end, ql.Period(6, ql.Months), CAL, ql.Unadjusted, ql.Unadjusted, ql.DateGeneration.Forward, False)
            swap = ql.VanillaSwap(ql.VanillaSwap.Receiver, 1.0, fsch, 0.04, DC, fsch, idx, 0.0, DC)
            swap.setPricingEngine(ql.DiscountingSwapEngine(hd, False))
            dates = list(fsch)
            caps.append(dict(length=length, K=swap.fairRate(), starts=[_t(d) for d in dates[:-1]], ends=[_t(d) for d in dates[1:]],
                             acc=[(b - a) / 365.0 for a, b in zip(dates[:-1], dates[1:])]))
            cap_ref.append(dict(market={k: v.marketValue() for k, v in hp.items()}, model=hp["normal"].modelValue()))
        # calibration grid: ATM normal vols
        cal_targets, cal_helpers = [], []
        for ey, ty, vol in CAL_GRID:
            hp = swpn(idx, ey, ty, "normal", None, vol)
            cal_helpers.append(hp)
            cal_targets.append(dict(expiry=_t(hp.swaptionExpiryDate()), K=hp.swaptionStrike(), vol=vol, **legs(hp)))
        m = ql.HullWhite(hd, 0.1, 0.01)
        eng = ql.JamshidianSwaptionEngine(m, hd)
        for hp in cal_helpers:
            hp.setPricingEngine(eng)
        m.calibrate(cal_helpers, ql.LevenbergMarquardt(1e-14, 1e-14, 1e-14), ql.EndCriteria(2000, 200, 1e-14, 1e-14, 1e-14))
        qa, qs = m.params()
        qrms = math.sqrt(sum((hp.modelValue() / hp.marketValue() - 1) ** 2 for hp in cal_helpers) / len(cal_helpers))
        sets_in.append(dict(name=label, forecast=forecast, vols=VOLS, swaptions=swaptions, caps=caps,
                            cal=dict(a0=0.1, sigma0=0.01, eval_a=qa, eval_sigma=qs, targets=cal_targets)))
        refs.append(dict(name=label, swaptions=sw_ref, caps=cap_ref, cal=dict(a=qa, sigma=qs, rmse=qrms,
                                                                               market=[hp.marketValue() for hp in cal_helpers])))

    # spot-lag swaptions (the floating leg starts two days after the expiry): no QuantLib helper, only the independent integration
    def disc(handle, t):
        return handle.discount(t)

    lag_cases = []
    for ey, ty, lag, koff in LAG_SWAPTIONS:
        exercise = TODAY + ql.Period(ey, ql.Years)
        start = exercise + lag
        fixed_dates = [start + ql.Period(k, ql.Years) for k in range(0, ty + 1)]
        float_dates = [start + ql.Period(6 * k, ql.Months) for k in range(0, 2 * ty + 1)]
        pay, acc = [_t(d) for d in fixed_dates[1:]], [(b - a) / 365.0 for a, b in zip(fixed_dates[:-1], fixed_dates[1:])]
        starts, ends = [_t(d) for d in float_dates[:-1]], [_t(d) for d in float_dates[1:]]
        floating = sum((disc(hf, a) / disc(hf, b) - 1.0) * disc(hd, b) for a, b in zip(starts, ends))
        forward = floating / sum(t * disc(hd, p) for t, p in zip(acc, pay))
        lag_cases.append(dict(ey=ey, ty=ty, lag=lag, koff=koff, expiry=_t(exercise), K=forward + koff, type=1, pay=pay, acc=acc,
                              starts=starts, ends=ends))
    sets_in.append(dict(name="lag", forecast=True, vols=VOLS, swaptions=lag_cases, caps=[], cal=dict(a0=0.1, sigma0=0.01, eval_a=0.1, eval_sigma=0.01, targets=[])))

    # ---- InFine
    inf = h.run(NAME, dict(nodes=NODES, zd=ZD, zf=ZF, a=A, sigma=SIGMA, shift=SHIFT, sets=sets_in))

    # ---- comparisons with QuantLib
    for sin, sref, sout in zip(sets_in[:2], refs, inf["sets"][:2]):
        label = sin["name"]
        tag = "index on the Euribor curve" if sin["forecast"] else "index on the discount curve"
        for sw, ref, out in zip(sin["swaptions"], sref["swaptions"], sout["swaptions"]):
            case = f"{label}: {sw['ey']}Yx{sw['ty']}Y K={sw['K']:.5%} ({'payer' if sw['type'] > 0 else 'receiver'})"
            for kind in KINDS:
                rec.add("HW dual-curve swaption target market price vs SwaptionHelper.marketValue", f"{case}, {kind} quote",
                        out["market"][kind], ref["market"][kind],
                        "annuity on the discount curve times the (Bachelier | shifted Black | Black) price at the dual-curve forward swap rate; "
                        "QuantLib quotes the out-of-the-money swaption")
            if sin["forecast"]:
                rec.add("HW single-curve Swaption vs JamshidianSwaptionEngine (QuantLib ignores the basis)", case, out["single"], ref["model"],
                        "Euribor swaption on a distinct discount curve: QuantLib's Jamshidian engine reads only the fixed leg; the library's single-curve "
                        "Swaption does the same (critical rate by Brent 1e-8 in QuantLib, 1e-15 here)")
                rec.add("HW dual-curve IndexSwaption vs JamshidianSwaptionEngine (QuantLib ignores the basis)", case, out["index"], ref["model"],
                        "the dual-curve price accounts for the Euribor/EStr basis (rho on every floating period); QuantLib's engine does not")
            else:
                rec.add("HW IndexSwaption without a basis vs JamshidianSwaptionEngine", case, out["index"], ref["model"],
                        "forecast curve = discount curve: both reduce to the single-curve Jamshidian price (critical rate by Brent 1e-8 in QuantLib)")
        for cp, ref, out in zip(sin["caps"], sref["caps"], sout["caps"]):
            case = f"{label}: {cp['length']}Y semi-annual K={cp['K']:.5%}"
            for kind in KINDS:
                rec.add("HW dual-curve cap target market price vs CapHelper.marketValue", f"{case}, {kind} quote", out["market"][kind], ref["market"][kind],
                        "caplets from 6M at the helper's strike (fair rate of the semi-annual swap on the Euribor curve), discounted on the discount curve")
            if sin["forecast"]:
                rec.add("HW single-curve Cap vs AnalyticCapFloorEngine (QuantLib ignores the basis)", case, out["single"], ref["model"],
                        "QuantLib prices (1 + tau K) puts of strike 1 / (1 + tau K) on the model's bond whatever the index curve is")
                rec.add("HW dual-curve IndexCap vs AnalyticCapFloorEngine (QuantLib ignores the basis)", case, out["index"], ref["model"],
                        "the dual-curve caplet has the strike rho / (1 + tau K)")
            else:
                rec.add("HW IndexCap without a basis vs AnalyticCapFloorEngine", case, out["index"], ref["model"],
                        "forecast curve = discount curve: both are the single-curve Hull-White cap")

        # calibration vs QuantLib
        cal, cref = sout["calibration"], sref["cal"]
        sty = cal["quantlib_style"]
        note = (f"{tag}; six ATM normal-vol swaptions; QuantLib: HullWhite(0.1, 0.01) + LevenbergMarquardt(1e-14) + Jamshidian (basis-ignoring model "
                f"value against the dual-curve market price): a = {cref['a']:.6g}, sigma = {cref['sigma']:.6g}, RMS relative price error {cref['rmse']:.4%}")
        # the objective is the same function: its value at QuantLib's optimum
        rec.add("HW calibration, least-squares objective of QuantLib's set-up at QuantLib's parameters", f"{label}: RMS relative price error",
                sty["rmse_at_quantlib"], cref["rmse"], note)
        if sin["forecast"]:
            # with the basis the objective has a long flat valley (RMS 10.9% to 12.7%): the two optimisers stop at different points of it
            rec.add("HW calibration, InFine's optimum of QuantLib's objective is no worse than QuantLib's", f"{label}",
                    "no worse" if sty["rmse"] <= cref["rmse"] * (1 + 1e-9) else "worse", "no worse",
                    note + f"; InFine: a = {sty['a']:.6g}, sigma = {sty['sigma']:.6g}, RMS {sty['rmse']:.4%} (QuantLib's LevenbergMarquardt stops "
                    "on the plateau a -> 0: the basis-ignoring model cannot fit the dual-curve prices)")
        else:
            rec.add("HW calibration to a normal-vol swaption grid (QuantLib's set-up)", f"{label}: mean reversion a", sty["a"], cref["a"], note)
            rec.add("HW calibration to a normal-vol swaption grid (QuantLib's set-up)", f"{label}: sigma", sty["sigma"], cref["sigma"], note)

    # ---- independent mpmath integration of the dual-curve prices
    mpd, mpf = _MpCurve(ZD), _MpCurve(ZF)
    hw = _MpHw(A, SIGMA, mpd, mpf)
    dual_in, dual_out = sets_in[0], inf["sets"][0]
    index_of = {(sw["ey"], sw["ty"], round(sw["K"], 12)): (sw, out) for sw, out in zip(dual_in["swaptions"], dual_out["swaptions"])}
    # sanity of the reference itself: E[exp(-int r) P(T_e, S; x)] = D(S)
    sanity = hw.risk_neutral(2.0, lambda x: hw.P(2.0, 7.0, x))
    rec.add("HW independent integrator: E[exp(-int r) P(T, S)] = D(S)", "T=2, S=7", float(sanity), float(mpd.df(7)), "validation of the mpmath reference")
    for ey, ty, koff in MP_SWAPTIONS:
        sw, out = next((sw, out) for sw, out in zip(dual_in["swaptions"], dual_out["swaptions"]) if (sw["ey"], sw["ty"], sw["koff"]) == (ey, ty, koff))
        for sign, key in [(1, "payer"), (-1, "receiver")]:
            ref = hw.swaption(sign, sw["expiry"], sw["pay"], sw["acc"], sw["K"], sw["starts"], sw["ends"])
            rec.add("HW dual-curve IndexSwaption vs independent numerical integration (mpmath, risk-neutral)",
                    f"{ey}Yx{ty}Y K={sw['K']:.5%} {key}", out[key], float(ref),
                    "floating leg: rho_i P(T_e, S_i) - P(T_e, E_i); fixed leg; Gaussian (x, int x) integration; Euribor-like curve 30-36 bp above the discount curve")
    for sw, out in zip(lag_cases, inf["sets"][2]["swaptions"]):
        for sign, key in [(1, "payer"), (-1, "receiver")]:
            ref = hw.swaption(sign, sw["expiry"], sw["pay"], sw["acc"], sw["K"], sw["starts"], sw["ends"])
            rec.add("HW dual-curve IndexSwaption with a spot lag vs independent numerical integration (mpmath, risk-neutral)",
                    f"{sw['ey']}Yx{sw['ty']}Y, floating leg starting {sw['lag']} days after the expiry, K={sw['K']:.5%} {key}", out[key], float(ref),
                    "the swap starts after the exercise: the bond portfolio has its first time after the expiry (numeraire P(T_e, S_0))")
    for cp, out in zip(dual_in["caps"], dual_out["caps"]):
        if cp["length"] not in MP_CAPS:
            continue
        cap_ref = sum(hw.caplet(1, s, e, tau, cp["K"]) for s, e, tau in zip(cp["starts"], cp["ends"], cp["acc"]))
        floor_ref = sum(hw.caplet(-1, s, e, tau, cp["K"]) for s, e, tau in zip(cp["starts"], cp["ends"], cp["acc"]))
        rec.add("HW dual-curve IndexCap vs independent numerical integration (mpmath, risk-neutral)", f"{cp['length']}Y semi-annual K={cp['K']:.5%} cap",
                out["index"], float(cap_ref), "Euribor coupon from its definition tau L = rho / P(S, E; x) - 1, paid at E")
        rec.add("HW dual-curve IndexFloor vs independent numerical integration (mpmath, risk-neutral)", f"{cp['length']}Y semi-annual K={cp['K']:.5%} floor",
                out["floor"], float(floor_ref), "same, floorlets")

    # ---- the dual-curve (exact) calibration: repricing of the grid by the independent integrator at InFine's parameters
    cal = dual_out["calibration"]["exact"]
    a_hat, s_hat = cal["a"], cal["sigma"]
    hw_hat = _MpHw(a_hat, s_hat, mpd, mpf)
    market = refs[0]["cal"]["market"]
    errors = []
    for tg, price, mkt in zip(dual_in["cal"]["targets"], cal["prices"], market):
        ref = float(hw_hat.swaption(1, tg["expiry"], tg["pay"], tg["acc"], tg["K"], tg["starts"], tg["ends"]))
        rec.add("HW dual-curve calibration: model price at the calibrated parameters vs independent integration",
                f"{tg['expiry']:.3f}y x {len(tg['pay'])}y ATM payer", price, ref, f"a = {a_hat:.6f}, sigma = {s_hat:.6f}")
        errors.append(ref / mkt - 1.0)
    rms = math.sqrt(sum(e * e for e in errors) / len(errors))
    rec.add("HW dual-curve calibration: RMS relative price error (independent integration, QuantLib helper market values)",
            "dual set, six ATM normal-vol swaptions", cal["rmse"], rms,
            f"QuantLib's basis-ignoring calibration leaves {refs[0]['cal']['rmse']:.2%} on the same grid: a = {refs[0]['cal']['a']:.6f}, "
            f"sigma = {refs[0]['cal']['sigma']:.6f}; the dual-curve model a = {a_hat:.6f}, sigma = {s_hat:.6f} at {cal['rmse']:.2%}")
