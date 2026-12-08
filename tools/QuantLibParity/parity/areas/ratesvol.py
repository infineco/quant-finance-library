"""Rates volatility quotes vs QuantLib 1.44: Bachelier (normal) prices, Greeks and implied volatilities, shifted (displaced)
Black-76, and the quote type (lognormal / shifted lognormal / normal) of the Hull-White calibration targets.

Stage 1: the cases are generated here, deterministically (seeded), and the QuantLib prices that an implied volatility has to
invert are computed first; the swap and cap schedules of the Hull-White targets come from QuantLib's own helpers / schedules.
Stage 2: the C# harness (harness/Areas/RatesVolArea.cs) computes the InFine values.
Stage 3: QuantLib reference values and comparison.

QuantLib references: ``bachelierBlackFormula`` and ``bachelierBlackFormulaImpliedVol`` (Jaeckel's normal implied volatility),
``blackFormula(..., displacement)`` and ``blackFormulaImpliedStdDev`` (Newton, accuracy 1e-15), ``SwaptionHelper`` / ``CapHelper``
with ``ql.Normal`` / ``ql.ShiftedLognormal``, ``JamshidianSwaptionEngine`` with ``LevenbergMarquardt``. mpmath (60 digits) is the
arbiter of the Bachelier price: QuantLib evaluates ``(F - K) Phi(d) + v phi(d)`` directly and loses digits in the far wing.
"""
import math
import random

import mpmath as mp
import QuantLib as ql

NAME = "ratesvol"
SEED = 20260208
mp.mp.dps = 60

TODAY = ql.Date(15, 1, 2026)
DC = ql.Actual365Fixed()
CAL = ql.NullCalendar()
RPE = ql.BlackCalibrationHelper.RelativePriceError
SHIFT = 0.02  # displacement of the shifted-lognormal Hull-White quotes


def _otype(s):
    return ql.Option.Call if s > 0 else ql.Option.Put


def _mp_bachelier(s, F, K, v):
    F, K, v = mp.mpf(F), mp.mpf(K), mp.mpf(v)
    d = (F - K) / v
    return s * (F - K) * mp.ncdf(s * d) + v * mp.npdf(d)


def _bachelier_cases():
    """Seeded cases: moneyness (F - K) / v in {-5.5 ... 4}, forwards of both signs, expiries 3 months to 30 years."""
    rng = random.Random(SEED)
    cases = []
    for i in range(120):
        s = 1 if i % 2 == 0 else -1
        F = rng.choice([0.03, 0.0, -0.005, 0.0125, -0.0125, 0.045])
        T = rng.choice([0.25, 1.0, 2.5, 10.0, 30.0])
        sigma = rng.choice([0.002, 0.005, 0.0085, 0.015, 0.03])
        v = sigma * math.sqrt(T)
        x = rng.choice([-5.5, -3.0, -1.2, -0.4, 0.0, 0.0, 0.35, 1.0, 2.0, 4.0])
        K = float(f"{F + x * v:.10g}")
        df = math.exp(-rng.choice([-0.005, 0.0, 0.02, 0.04]) * T)
        cases.append(dict(s=s, F=F, K=K, df=df, T=T, sigma=sigma, x=x))
    return cases


def _shifted_cases():
    rng = random.Random(SEED + 1)
    cases = []
    for i in range(80):
        s = 1 if i % 2 == 0 else -1
        shift = rng.choice([0.0, 0.01, 0.02, 0.03, 0.05])
        F = rng.choice([0.03, 0.005, -0.003, 0.0, -0.008, 0.0425])
        if F + shift <= 0:
            shift = 0.02
        T = rng.choice([0.25, 1.0, 2.5, 10.0, 30.0])
        sigma = rng.choice([0.1, 0.2, 0.35, 0.6, 1.2])
        v = sigma * math.sqrt(T)
        x = rng.choice([-3.0, -1.5, -0.5, 0.0, 0.0, 0.4, 1.0, 2.5])
        log_moneyness = max(-2.5, min(2.5, -x * v))  # keeps the strikes of long, high-vol cases in a sane range (|ln| <= 2.5)
        K = float(f"{(F + shift) * math.exp(log_moneyness) - shift:.12g}")
        if K + shift <= 0:
            K = -shift + 1e-4
        df = math.exp(-rng.choice([-0.005, 0.0, 0.02, 0.04]) * T)
        cases.append(dict(s=s, F=F, K=K, df=df, T=T, sigma=sigma, shift=shift, x=x))
    return cases


def _t(d):
    return (d - TODAY) / 365.0


def _five_point(f, x, h):
    return (-f(x + 2 * h) + 8 * f(x + h) - 8 * f(x - h) + f(x - 2 * h)) / (12 * h)


def _five_point2(f, x, h):
    return (-f(x + 2 * h) + 16 * f(x + h) - 30 * f(x) + 16 * f(x - h) - f(x - 2 * h)) / (12 * h * h)


def run(h, rec):
    ql.Settings.instance().evaluationDate = TODAY

    # ------------------------------------------------------------ stage 1: inputs
    bach = _bachelier_cases()
    for c in bach:
        v = c["sigma"] * math.sqrt(c["T"])
        c["qlprice"] = ql.bachelierBlackFormula(_otype(c["s"]), c["K"], c["F"], v, c["df"])
        c["mpprice"] = float(c["df"] * _mp_bachelier(c["s"], c["F"], c["K"], v))
    shifted = _shifted_cases()
    for c in shifted:
        c["qlprice"] = ql.blackFormula(_otype(c["s"]), c["K"], c["F"], c["sigma"] * math.sqrt(c["T"]), c["df"], c["shift"])

    def make_curve(r):
        ts = ql.YieldTermStructureHandle(ql.FlatForward(TODAY, r, DC, ql.Continuous))
        index = ql.IborIndex("TEST6M", ql.Period(6, ql.Months), 0, ql.EURCurrency(), CAL, ql.Unadjusted, False, DC, ts)
        return ts, index

    kinds = {"normal": (ql.Normal, 0.0), "shifted": (ql.ShiftedLognormal, SHIFT), "lognormal": (ql.ShiftedLognormal, 0.0)}

    def swpn_helper(ts, index, ey, ty, vol, kind, strike=None):
        vt, shift = kinds[kind]
        return ql.SwaptionHelper(ql.Period(ey, ql.Years), ql.Period(ty, ql.Years), ql.QuoteHandle(ql.SimpleQuote(vol)), index,
                                 ql.Period(1, ql.Years), DC, DC, ts, RPE, ql.nullDouble() if strike is None else strike, 1.0,
                                 vt, shift)

    def cap_helper(ts, index, length, vol, kind):
        vt, shift = kinds[kind]
        return ql.CapHelper(ql.Period(length, ql.Years), ql.QuoteHandle(ql.SimpleQuote(vol)), index, ql.Semiannual, DC, False, ts,
                            RPE, vt, shift)

    vols = {"normal": 0.0085, "shifted": 0.35, "lognormal": 0.30}
    neg_vols = {"normal": 0.0060, "shifted": 0.40}
    hw_curves = [("flat 3%", 0.03, vols), ("flat -0.5%", -0.005, neg_vols)]
    hw_in = {"shift": SHIFT, "curves": []}
    qlref = []  # (curve label, kind, case label, QuantLib market value) in the order of the harness output
    for label, r, kv in hw_curves:
        ts, index = make_curve(r)
        sw, caps = [], []
        for (ey, ty, koff) in [(1, 5, 0.0), (2, 5, 0.005), (5, 5, -0.01), (1, 10, 0.0), (5, 10, 0.01), (10, 10, 0.0), (3, 7, 0.002)]:
            atm = swpn_helper(ts, index, ey, ty, 0.01, "normal").swaptionStrike()
            K = atm + koff
            base = swpn_helper(ts, index, ey, ty, 0.01, "normal", K)
            fixed = [ql.as_fixed_rate_coupon(c) for c in base.underlying().fixedLeg()]
            sw.append(dict(ey=ey, ty=ty, K=K, expiry=_t(base.swaptionExpiryDate()), pay=[_t(c.date()) for c in fixed],
                           acc=[c.accrualPeriod() for c in fixed],
                           ref={k: swpn_helper(ts, index, ey, ty, v, k, K).marketValue() for k, v in kv.items()}))
        for length in [2, 3, 5, 7, 10]:
            start, end = TODAY + ql.Period(6, ql.Months), TODAY + ql.Period(length, ql.Years)
            fsch = ql.Schedule(start, end, ql.Period(6, ql.Months), CAL, ql.Unadjusted, ql.Unadjusted,
                               ql.DateGeneration.Forward, False)
            swap = ql.VanillaSwap(ql.VanillaSwap.Receiver, 1.0, fsch, 0.04, DC, fsch, index, 0.0, DC)
            swap.setPricingEngine(ql.DiscountingSwapEngine(ts, False))
            dates = list(fsch)
            caps.append(dict(length=length, K=swap.fairRate(), starts=[_t(d) for d in dates[:-1]], ends=[_t(d) for d in dates[1:]],
                             acc=[(b - a) / 365.0 for a, b in zip(dates[:-1], dates[1:])],
                             ref={k: cap_helper(ts, index, length, v, k).marketValue() for k, v in kv.items()}))
        hw_in["curves"].append(dict(label=label, rate=r, vols=kv, swaptions=sw, caps=caps))

    # calibration: six ATM swaptions quoted in normal vol on the 3% curve
    ts, index = make_curve(0.03)
    grid = [(1, 5, 0.0095), (2, 5, 0.0092), (5, 5, 0.0085), (10, 5, 0.0075), (1, 10, 0.0090), (5, 10, 0.0070)]
    cal_helpers, cal = [], []
    for ey, ty, vol in grid:
        hp = swpn_helper(ts, index, ey, ty, vol, "normal")
        cal_helpers.append(hp)
        fixed = [ql.as_fixed_rate_coupon(c) for c in hp.underlying().fixedLeg()]
        cal.append(dict(ey=ey, ty=ty, vol=vol, K=hp.swaptionStrike(), expiry=_t(hp.swaptionExpiryDate()),
                        pay=[_t(c.date()) for c in fixed], acc=[c.accrualPeriod() for c in fixed], market=hp.marketValue()))
    hw_in["cal"] = dict(rate=0.03, a0=0.03, sigma0=0.005, targets=cal)

    # ------------------------------------------------------------ stage 2: InFine
    inf = h.run(NAME, dict(bachelier=bach, shifted=shifted, hw=hw_in))

    # ------------------------------------------------------------ stage 3: compare
    # Bachelier
    for c, out in zip(bach, inf["bachelier"]):
        s, F, K, df, T, sigma = c["s"], c["F"], c["K"], c["df"], c["T"], c["sigma"]
        v = sigma * math.sqrt(T)
        lbl = "call" if s > 0 else "put"
        case = f"{lbl} F={F:g} K={K:g} T={T:g} sigma={sigma:g} df={df:.6f} (x={c['x']:+g})"
        wing = c["x"] <= -5.0
        note = ""
        if wing:
            note = (f"far out of the money: QuantLib's (F-K)Phi+v phi loses digits; rel error to mpmath: QuantLib "
                    f"{abs(c['qlprice'] / c['mpprice'] - 1):.1e}, InFine {abs(out['price'] / c['mpprice'] - 1):.1e}")
        rec.add("Bachelier price vs bachelierBlackFormula", case, out["price"], c["qlprice"], note)
        rec.add("Bachelier price vs mpmath (60 digits)", case, out["price"], c["mpprice"])
        # Greeks: QuantLib has the asset ITM probability (delta); the others are central finite differences of QuantLib's price
        itm = ql.bachelierBlackFormulaAssetItmProbability(_otype(s), K, F, v)
        rec.add("Bachelier delta vs AssetItmProbability", case, out["delta"], df * s * itm)

        def price_sd(sd, F_=F):
            return ql.bachelierBlackFormula(_otype(s), K, F_, sd, df)

        if not wing:
            vega_ql = _five_point(price_sd, v, 1e-3 * v) * math.sqrt(T)
            rec.add("Bachelier vega vs finite difference of QuantLib price", case, out["vega"], vega_ql,
                    "five-point central difference in the total standard deviation (step v/1000), times sqrt(T)")
            gamma_ql = _five_point2(lambda f: price_sd(v, f), F, 1e-2 * v)
            rec.add("Bachelier gamma vs finite difference of QuantLib price", case, out["gamma"], gamma_ql,
                    "five-point second difference in the forward (step v/100)")
        # implied volatility of the QuantLib price
        if c["qlprice"] > 0:
            qliv = ql.bachelierBlackFormulaImpliedVol(_otype(s), K, F, T, c["qlprice"], df)
            note = "QuantLib's input price is itself inexact (see the price row), which bounds the volatility" if wing else ""
            rec.add("Bachelier implied vol vs bachelierBlackFormulaImpliedVol", case, out["iv_ql"], qliv, note)
        rec.add("Bachelier implied vol round trip (InFine price -> vol vs generating sigma)", case, out["iv_round"], sigma,
                "price/timeValue conditioning bounds this; the library's own price is accurate in the wings"
                if s * (F - K) > 0 else "")

    # Shifted Black-76
    for c, out in zip(shifted, inf["shifted"]):
        s, F, K, df, T, sigma, shift = c["s"], c["F"], c["K"], c["df"], c["T"], c["sigma"], c["shift"]
        v = sigma * math.sqrt(T)
        lbl = "call" if s > 0 else "put"
        case = f"{lbl} F={F:g} K={K:g} shift={shift:g} T={T:g} sigma={sigma:g} df={df:.6f}"
        rec.add("Shifted Black price vs blackFormula(displacement)", case, out["price"], c["qlprice"])

        def price_f(f, sd=v):
            return ql.blackFormula(_otype(s), K, f, sd, df, shift)

        rec.add("Shifted Black delta vs finite difference of QuantLib price", case, out["delta"],
                _five_point(price_f, F, 1e-3 * (F + shift)), "five-point central difference in the forward (step (F+shift)/1000)")
        rec.add("Shifted Black vega vs finite difference of QuantLib price", case, out["vega"],
                _five_point(lambda sd: price_f(F, sd), v, 1e-3 * v) * math.sqrt(T),
                "five-point central difference in the total standard deviation (step v/1000), times sqrt(T)")
        if c["qlprice"] > 0:
            qliv = ql.blackFormulaImpliedStdDev(_otype(s), K, F, c["qlprice"], df, shift, ql.nullDouble(), 1e-15, 200) / math.sqrt(T)
            rec.add("Shifted Black implied vol vs blackFormulaImpliedStdDev", case, out["iv_ql"], qliv,
                    "QuantLib Newton solver, accuracy 1e-15, 200 iterations")

    # Hull-White targets: market price of the swaption / cap per quote type
    for cin, cout in zip(hw_in["curves"], inf["hw"]["curves"]):
        for sw, outs in zip(cin["swaptions"], cout["swaptions"]):
            for kind, ref in sw["ref"].items():
                rec.add(f"HW swaption target market price ({kind} quote) vs SwaptionHelper.marketValue",
                        f"{cin['label']}, {sw['ey']}Yx{sw['ty']}Y K={sw['K']:.5%}", outs[kind], ref,
                        "QuantLib quotes the out-of-the-money swaption (payer above the forward swap rate, receiver below)")
        for cp, outs in zip(cin["caps"], cout["caps"]):
            for kind, ref in cp["ref"].items():
                rec.add(f"HW cap target market price ({kind} quote) vs CapHelper.marketValue",
                        f"{cin['label']}, {cp['length']}Y semi-annual K={cp['K']:.5%}", outs[kind], ref,
                        "caplets from 6M (includeFirstSwaplet=false) at the helper's ATM strike (fair rate of the semi-annual swap)")

    # Hull-White calibration to the normal-vol grid
    model = ql.HullWhite(ts, 0.1, 0.01)
    engine = ql.JamshidianSwaptionEngine(model, ts)
    for hp in cal_helpers:
        hp.setPricingEngine(engine)
    model.calibrate(cal_helpers, ql.LevenbergMarquardt(1e-14, 1e-14, 1e-14), ql.EndCriteria(2000, 200, 1e-14, 1e-14, 1e-14))
    qla, qls = model.params()
    rms = math.sqrt(sum((hp.modelValue() / hp.marketValue() - 1) ** 2 for hp in cal_helpers) / len(cal_helpers))
    note = (f"6 ATM swaptions, normal vols 70-95 bp; QuantLib: HullWhite(0.1, 0.01) + LevenbergMarquardt(1e-14) + Jamshidian, "
            f"RMS relative price error {rms:.4%} (the grid is not Hull-White generated: both fit the same least-squares minimum); "
            f"InFine RMS {inf['hw']['cal']['rmse']:.4%}")
    rec.add("HW calibration to a normal-vol swaption grid", "mean reversion a", inf["hw"]["cal"]["a"], qla, note)
    rec.add("HW calibration to a normal-vol swaption grid", "sigma", inf["hw"]["cal"]["sigma"], qls, note)
