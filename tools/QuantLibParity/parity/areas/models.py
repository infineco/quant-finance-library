"""Models vs QuantLib: Heston (COS pricing, calibration), Hull-White (options, caps/floors, swaptions, calibration),
Monte Carlo payoffs on GBM and Heston, Longstaff-Schwartz.

Stage 1: QuantLib defines every grid / date-derived time and the synthetic calibration quotes (inputs written for the harness).
Stage 2: the C# harness (harness/Areas/ModelsArea.cs) computes the InFine values.
Stage 3: QuantLib reference values and comparison.
"""
import math

import QuantLib as ql

NAME = "models"

TODAY = ql.Date(15, 1, 2026)
DC = ql.Actual365Fixed()
CAL = ql.NullCalendar()


def run(h, rec):
    ql.Settings.instance().evaluationDate = TODAY

    def flat(r):
        return ql.YieldTermStructureHandle(ql.FlatForward(TODAY, r, DC, ql.Continuous, ql.NoFrequency))

    def bsm(s, r, q, vol):
        return ql.BlackScholesMertonProcess(ql.QuoteHandle(ql.SimpleQuote(s)), flat(q), flat(r),
                                            ql.BlackVolTermStructureHandle(ql.BlackConstantVol(TODAY, CAL, vol, DC)))

    def t(d):
        return DC.yearFraction(TODAY, d)

    inp = {}

    # ------------------------------------------------------------ Heston
    S0, R, Q = 100.0, 0.03, 0.01
    heston_sets = {
        "P1 Feller ok": (0.04, 1.5, 0.04, 0.3, -0.7),
        "P2 Feller violated": (0.09, 0.5, 0.06, 1.0, -0.9),
        "P3 rho>0": (0.0225, 3.0, 0.0625, 0.6, 0.3),
    }
    heston_days = [73, 365, 1095, 3650]
    heston_strikes = [70.0, 90.0, 100.0, 110.0, 130.0]
    inp["heston"] = []
    for name, p in heston_sets.items():
        for days in heston_days:
            T = days / 365.0
            for K in heston_strikes:
                inp["heston"].append(dict(set=name, p=p, days=days, T=T, K=K,
                                          F=S0 * math.exp((R - Q) * T), DF=math.exp(-R * T)))

    def heston_model(p):
        v0, kappa, theta, xi, rho = p
        proc = ql.HestonProcess(flat(R), flat(Q), ql.QuoteHandle(ql.SimpleQuote(S0)), v0, kappa, theta, xi, rho)
        return ql.HestonModel(proc)

    def heston_price(p, days, K, otype=ql.Option.Call, engine="analytic"):
        m = heston_model(p)
        opt = ql.VanillaOption(ql.PlainVanillaPayoff(otype, K), ql.EuropeanExercise(TODAY + days))
        if engine == "analytic":
            opt.setPricingEngine(ql.AnalyticHestonEngine(m, 1e-13, 1000000))
        else:
            opt.setPricingEngine(ql.COSHestonEngine(m, 16, 2000))
        return opt.NPV()

    # synthetic calibration quotes: true parameters P1-like, OTM options, 4 maturities x 5 strikes
    cal_true = (0.05, 2.0, 0.06, 0.5, -0.65)
    inp["heston_cal_true"] = cal_true
    inp["heston_cal"] = []
    for days in [73, 146, 365, 730]:
        T = days / 365.0
        F = S0 * math.exp((R - Q) * T)
        for K in [80.0, 90.0, 100.0, 110.0, 120.0]:
            otype = ql.Option.Call if K >= F else ql.Option.Put
            inp["heston_cal"].append(dict(T=T, F=F, DF=math.exp(-R * T), K=K, call=otype == ql.Option.Call,
                                          price=heston_price(cal_true, days, K, otype)))

    # ------------------------------------------------------------ Hull-White
    hw_r = 0.03
    hw_params = [(0.05, 0.01), (0.2, 0.015)]
    ts = flat(hw_r)
    index = ql.IborIndex("TEST6M", ql.Period(6, ql.Months), 0, ql.EURCurrency(), CAL, ql.Unadjusted, False, DC, ts)

    zcb_cases = [(1.0, 2.0), (2.0, 5.0), (5.0, 10.0)]
    inp["hw"] = dict(params=hw_params, rate=hw_r, zcb=[], shortrate=[], caps=[], swaptions=[])
    for (T, S) in zcb_cases:
        fwd = math.exp(-hw_r * (S - T))
        for kmult in [0.98, 1.0, 1.02]:
            inp["hw"]["zcb"].append(dict(T=T, S=S, K=fwd * kmult))
    for (tt, TT, r) in [(1.0, 3.0, 0.02), (2.0, 7.0, 0.05)]:
        inp["hw"]["shortrate"].append(dict(t=tt, T=TT, r=r))

    def ibor_leg(start, end):
        sch = ql.Schedule(start, end, ql.Period(6, ql.Months), CAL, ql.Unadjusted, ql.Unadjusted,
                          ql.DateGeneration.Forward, False)
        return ql.IborLeg([1.0], sch, index, DC)

    cap_defs = [(1, 5, 0.03), (1, 5, 0.04), (2, 10, 0.025)]
    for (sy, ey, K) in cap_defs:
        start, end = TODAY + ql.Period(sy, ql.Years), TODAY + ql.Period(ey, ql.Years)
        leg = ibor_leg(start, end)
        cps = [ql.as_floating_rate_coupon(c) for c in leg]
        inp["hw"]["caps"].append(dict(sy=sy, ey=ey, K=K,
                                      starts=[t(c.accrualStartDate()) for c in cps],
                                      ends=[t(c.accrualEndDate()) for c in cps],
                                      accruals=[c.accrualPeriod() for c in cps]))

    swpn_defs = [(1, 5), (2, 5), (5, 10)]
    swaption_objs = []
    for (ey, ty) in swpn_defs:
        start = TODAY + ql.Period(ey, ql.Years)
        end = start + ql.Period(ty, ql.Years)
        fsch = ql.Schedule(start, end, ql.Period(1, ql.Years), CAL, ql.Unadjusted, ql.Unadjusted,
                           ql.DateGeneration.Forward, False)
        flsch = ql.Schedule(start, end, ql.Period(6, ql.Months), CAL, ql.Unadjusted, ql.Unadjusted,
                            ql.DateGeneration.Forward, False)
        atm_swap = ql.VanillaSwap(ql.VanillaSwap.Payer, 1.0, fsch, 0.03, DC, flsch, index, 0.0, DC)
        atm_swap.setPricingEngine(ql.DiscountingSwapEngine(ts))
        atm = atm_swap.fairRate()
        fixed = [ql.as_fixed_rate_coupon(c) for c in atm_swap.fixedLeg()]
        for kshift in [-0.01, 0.0, 0.01]:
            K = atm + kshift
            inp["hw"]["swaptions"].append(dict(ey=ey, ty=ty, K=K, kshift=kshift, expiry=t(start),
                                               pay=[t(c.date()) for c in fixed], acc=[c.accrualPeriod() for c in fixed]))
            swaption_objs.append((fsch, flsch, start, K))

    def hw_swaption(a, s, fsch, flsch, start, K, payer=True):
        swap = ql.VanillaSwap(ql.VanillaSwap.Payer if payer else ql.VanillaSwap.Receiver, 1.0, fsch, K, DC, flsch,
                              index, 0.0, DC)
        sw = ql.Swaption(swap, ql.EuropeanExercise(start))
        sw.setPricingEngine(ql.JamshidianSwaptionEngine(ql.HullWhite(ts, a, s), ts))
        return sw.NPV()

    # calibration targets: true (a, sigma) = (0.08, 0.012), market = QuantLib Jamshidian prices of the 9 swaptions (payers)
    hw_cal_true = (0.08, 0.012)
    inp["hw_cal_true"] = hw_cal_true
    inp["hw_cal"] = [dict(market=hw_swaption(*hw_cal_true, *o)) for o in swaption_objs]

    # ------------------------------------------------------------ Monte Carlo (single / multi asset, GBM)
    mc = dict(S=100.0, r=0.03, q=0.01, vol=0.25, paths=200000, knownSum=380.0, knownCount=4)
    monthly_days = [round(365 * k / 12) for k in range(1, 13)]
    inp["mc"] = dict(mc, daily=[d / 365.0 for d in range(0, 366)], monthly=[0.0] + [d / 365.0 for d in monthly_days],
                     var_grid=[k / 252.0 for k in range(0, 253)])
    inp["basket"] = dict(S=[100.0, 100.0, 100.0], vol=[0.2, 0.25, 0.3], q=[0.01, 0.0, 0.02], rho=0.5,
                         w=[1 / 3, 1 / 3, 1 / 3], K=100.0, r=0.03, T=1.0, paths=200000)
    inp["rainbow"] = dict(S=[100.0, 105.0], vol=[0.2, 0.3], q=[0.01, 0.02], rho=0.4, K=100.0, r=0.03, T=1.0, paths=200000)
    inp["heston_mc"] = dict(p=heston_sets["P1 Feller ok"], S=100.0, r=0.03, K=100.0, T=1.0, steps=200, paths=100000)
    # Longstaff-Schwartz: Bermudan put, weekly exercise over 52 weeks
    ls_days = [7 * k for k in range(0, 53)]
    inp["ls"] = [dict(S=s, K=40.0, r=0.06, vol=v, dates=[d / 365.0 for d in ls_days], paths=65536)
                 for (s, v) in [(36.0, 0.2), (40.0, 0.2), (44.0, 0.4)]]

    # ------------------------------------------------------------ stage 2: InFine
    inf = h.run(NAME, inp)

    # ------------------------------------------------------------ stage 3: compare
    # Heston prices
    for i, c in enumerate(inp["heston"]):
        ref = heston_price(c["p"], c["days"], c["K"])
        case = f"{c['set']}, T={c['T']:g}, K={c['K']:g}"
        note = "default N = 4096 (was 512: up to 1.2% off on P2)" if c["set"] == "P2 Feller violated" else ""
        rec.add("Heston COS (default N=4096) vs AnalyticHestonEngine", case, inf["heston"][i], ref, note=note)
    for i, c in enumerate(inp["heston"]):
        if c["K"] != 100.0:
            continue
        ref = heston_price(c["p"], c["days"], c["K"], engine="cos")
        rec.add("Heston COS (default N=4096) vs COSHestonEngine (L=16,N=2000)", f"{c['set']}, T={c['T']:g}, K=100",
                inf["heston"][i], ref,
                note=("P2: it is COSHestonEngine (N=2000) that is not converged (up to 5e-5 abs); InFine is within 3.3e-10 "
                      "of AnalyticHestonEngine on these cases") if c["set"] == "P2 Feller violated" else "")
    for i, c in enumerate(inp["heston"]):
        if c["set"] != "P2 Feller violated" or c["T"] < 3:
            continue
        ref = heston_price(c["p"], c["days"], c["K"])
        rec.add("Heston COS (N=4096) vs AnalyticHestonEngine", f"{c['set']}, T={c['T']:g}, K={c['K']:g}",
                inf["heston_n4096"][str(i)], ref)

    # Heston calibration (recovered parameters vs the true parameters used to generate the QuantLib prices)
    for j, n in enumerate(["v0", "kappa", "theta", "xi", "rho"]):
        rec.add("Heston calibration (synthetic QuantLib prices)", f"parameter {n}, recovered vs true",
                inf["heston_cal"]["params"][j], cal_true[j],
                note=f"20 OTM quotes generated by AnalyticHestonEngine; vol RMSE = {inf['heston_cal']['rmse']:.2e}, "
                     f"converged={inf['heston_cal']['converged']}")

    # Hull-White
    for (a, s), blk in zip(hw_params, inf["hw"]):
        hw = ql.HullWhite(ts, a, s)
        lab = f"a={a}, sigma={s}"
        for c, v in zip(inp["hw"]["zcb"], blk["zcb_call"]):
            rec.add("HW zero-coupon bond option (call)", f"{lab}, T={c['T']}, S={c['S']}, K={c['K']:.5f}", v,
                    hw.discountBondOption(ql.Option.Call, c["K"], c["T"], c["S"]))
        for c, v in zip(inp["hw"]["zcb"], blk["zcb_put"]):
            rec.add("HW zero-coupon bond option (put)", f"{lab}, T={c['T']}, S={c['S']}, K={c['K']:.5f}", v,
                    hw.discountBondOption(ql.Option.Put, c["K"], c["T"], c["S"]))
        for c, v in zip(inp["hw"]["shortrate"], blk["zcb_r"]):
            rec.add("HW P(t,T | r_t)", f"{lab}, t={c['t']}, T={c['T']}, r={c['r']}", v, hw.discountBond(c["t"], c["T"], c["r"]))
        for c, vc, vf in zip(cap_defs, blk["cap"], blk["floor"]):
            sy, ey, K = c
            start, end = TODAY + ql.Period(sy, ql.Years), TODAY + ql.Period(ey, ql.Years)
            leg = ibor_leg(start, end)
            for kind, v, ctor in [("cap", vc, ql.Cap), ("floor", vf, ql.Floor)]:
                inst = ctor(leg, [K])
                inst.setPricingEngine(ql.AnalyticCapFloorEngine(hw, ts))
                rec.add(f"HW {kind} (AnalyticCapFloorEngine)", f"{lab}, {sy}Y-{ey}Y semi-annual, K={K}", v, inst.NPV())
        for c, o, vp, vr in zip(inp["hw"]["swaptions"], swaption_objs, blk["payer"], blk["receiver"]):
            case = f"{lab}, {c['ey']}Yx{c['ty']}Y, K=ATM{c['kshift']:+.2%}"
            rec.add("HW payer swaption (Jamshidian)", case, vp, hw_swaption(a, s, *o, payer=True))
            rec.add("HW receiver swaption (Jamshidian)", case, vr, hw_swaption(a, s, *o, payer=False))
    rec.add("HW calibration (9 QuantLib swaptions)", "a recovered vs true", inf["hw_cal"]["a"], hw_cal_true[0],
            note=f"RMS rel. err = {inf['hw_cal']['rmse']:.1e}")
    rec.add("HW calibration (9 QuantLib swaptions)", "sigma recovered vs true", inf["hw_cal"]["sigma"], hw_cal_true[1],
            note=f"RMS rel. err = {inf['hw_cal']['rmse']:.1e}")

    # ---- Monte Carlo
    proc = bsm(mc["S"], mc["r"], mc["q"], mc["vol"])
    mat = TODAY + 365
    eu = ql.EuropeanExercise(mat)

    def mc_row(item, case, key, ref, ref_err=0.0, note=""):
        v, se = inf["mc"][key]
        rec.add(item, case, v, ref, mc_stderr=math.sqrt(se * se + ref_err * ref_err),
                note=(note + f" stderr InFine={se:.2e}" + (f", QuantLib={ref_err:.2e}" if ref_err else "")).strip())

    o = ql.VanillaOption(ql.PlainVanillaPayoff(ql.Option.Call, 100.0), eu)
    o.setPricingEngine(ql.AnalyticEuropeanEngine(proc))
    mc_row("MC European (Philox, exact GBM)", "call S=K=100, vol=25%, T=1", "euro_call", o.NPV())

    fix_dates = [TODAY + d for d in monthly_days]
    geo = ql.DiscreteAveragingAsianOption(ql.Average.Geometric, 1.0, 0, fix_dates,
                                          ql.PlainVanillaPayoff(ql.Option.Call, 100.0), eu)
    geo.setPricingEngine(ql.AnalyticDiscreteGeometricAveragePriceAsianEngine(proc))
    mc_row("MC geometric Asian (12 fixings)", "call K=100 vs AnalyticDiscreteGeometric", "asian_geo", geo.NPV())
    ari = ql.DiscreteAveragingAsianOption(ql.Average.Arithmetic, 0.0, 0, fix_dates,
                                          ql.PlainVanillaPayoff(ql.Option.Call, 100.0), eu)
    ari.setPricingEngine(ql.MCDiscreteArithmeticAPEngine(proc, "pseudorandom", False, True, True, 0, 0.0005, 2000000, 42))
    mc_row("MC arithmetic Asian (12 fixings)", "call K=100 vs MCDiscreteArithmeticAPEngine (control variate)", "asian_ari",
           ari.NPV(), ari.errorEstimate())

    for sign, kind in [(1, ql.Option.Call), (-1, ql.Option.Put)]:
        seasoned = ql.DiscreteAveragingAsianOption(ql.Average.Arithmetic, mc["knownSum"], mc["knownCount"],
                                                   fix_dates, ql.PlainVanillaPayoff(kind, 100.0), eu)
        # Plain arithmetic payoffs on both sides. Use independent seeded paths and combine standard errors.
        seasoned.setPricingEngine(ql.MCDiscreteArithmeticAPEngine(proc, "pseudorandom", requiredSamples=mc["paths"], seed=42))
        mc_row("MC seasoned arithmetic Asian (4 known, 12 future)", f"sign={sign} K=100 sum={mc['knownSum']}",
               f"asian_seasoned_{sign}", seasoned.NPV(), seasoned.errorEstimate())

    for key, btype, K, H, reb, typ in [("bar_doc", ql.Barrier.DownOut, 100.0, 85.0, 0.0, ql.Option.Call),
                                       ("bar_uip", ql.Barrier.UpIn, 100.0, 120.0, 0.0, ql.Option.Put),
                                       ("bar_uoc_reb", ql.Barrier.UpOut, 100.0, 130.0, 2.0, ql.Option.Call)]:
        b = ql.BarrierOption(btype, H, reb, ql.PlainVanillaPayoff(typ, K), eu)
        b.setPricingEngine(ql.AnalyticBarrierEngine(proc))
        mc_row("MC continuous barrier (Brownian bridge, 365 steps)",
               f"{key}: K={K:g}, H={H:g}, rebate={reb:g} vs AnalyticBarrierEngine", key, b.NPV())

    lf = ql.ContinuousFloatingLookbackOption(100.0, ql.FloatingTypePayoff(ql.Option.Call), eu)
    lf.setPricingEngine(ql.AnalyticContinuousFloatingLookbackEngine(proc))
    lx = ql.ContinuousFixedLookbackOption(100.0, ql.PlainVanillaPayoff(ql.Option.Call, 100.0), eu)
    lx.setPricingEngine(ql.AnalyticContinuousFixedLookbackEngine(proc))
    mc_row("MC lookback (365 steps, BGK correction)", "floating call vs AnalyticContinuousFloatingLookback", "lb_float", lf.NPV())
    mc_row("MC lookback (365 steps, BGK correction)", "fixed call K=100 vs AnalyticContinuousFixedLookback", "lb_fixed", lx.NPV())
    v_raw, se_raw = inf["mc"]["lb_float_raw"]
    rec.add("MC lookback (365 steps, no correction)",
            "floating call, daily discrete monitoring vs AnalyticContinuousFloatingLookback (continuous)",
            v_raw, lf.NPV(), mc_stderr=se_raw,
            note="Discrete vs continuous monitoring: expected BGK bias ~ 0.5826*sigma*sqrt(dt); the same simulation with the "
                 f"library's BGK correction is consistent (rows above). stderr={se_raw:.2e}")

    # variance swap: fair variance strike
    vs = ql.VarianceSwap(ql.Position.Long, 0.04, 1.0, TODAY, mat)
    calls = [100.0 + 5 * i for i in range(0, 41)]
    puts = [100.0 - 2.5 * i for i in range(0, 39)]
    vs.setPricingEngine(ql.ReplicatingVarianceSwapEngine(proc, 2.5, calls, puts))
    v_vs, se_vs = inf["mc"]["varswap"]
    rec.add("MC variance swap (252 steps, AF=252)",
            "expected realised variance vs ReplicatingVarianceSwapEngine (q=1%)", v_vs, vs.variance(), mc_stderr=se_vs,
            note="QuantLib side: ReplicatingVarianceSwapEngine does not include the dividend yield in the log contract "
                 "(checked: q=0 -> 0.062505, q=1% -> 0.06200, q=2% -> 0.06170 for sigma^2=0.0625). InFine is consistent with sigma^2.")
    p0 = bsm(mc["S"], mc["r"], 0.0, mc["vol"])
    vs0 = ql.VarianceSwap(ql.Position.Long, 0.04, 1.0, TODAY, mat)
    vs0.setPricingEngine(ql.ReplicatingVarianceSwapEngine(p0, 0.5, [100.0 + 0.5 * i for i in range(1001)],
                                                          [100.0 - 0.5 * i for i in range(199)]))
    mc_row("MC variance swap (252 steps, AF=252)", "expected realised variance vs ReplicatingVarianceSwapEngine (q=0, dk=0.5)",
           "varswap", vs0.variance(),
           note="QuantLib reference without dividend (the only case where the engine is exact); the effect of q on the InFine "
                "E[RV] is mu^2*dt ~ 5e-7, negligible.")
    mc_row("MC variance swap (252 steps, AF=252)", "expected realised variance vs sigma^2 + mu^2*dt exact", "varswap",
           mc["vol"] ** 2 + (mc["r"] - mc["q"] - 0.5 * mc["vol"] ** 2) ** 2 / 252.0)

    # Compare continuous strikes on independently refined grids, away from the dividend convention above.
    step = 0.05
    strip = ql.VarianceSwap(ql.Position.Long, 0.04, 1.0, TODAY, mat)
    strip.setPricingEngine(ql.ReplicatingVarianceSwapEngine(p0, step, [mc["S"] + step * i for i in range(10001)],
                                                            [mc["S"] - step * i for i in range(1981)]))
    rec.add("Variance swap replication", "flat, one year, q=0", inf["variance_strip"], strip.variance(),
            note="Quadrature error: log spacing 0.001 around the forward vs QuantLib strike spacing 0.05 around spot. "
                 f"Exact continuous variance is {mc['vol'] ** 2}.")

    # basket (arithmetic, 3 assets)
    B = inp["basket"]
    procs = [bsm(B["S"][i], B["r"], B["q"][i], B["vol"][i]) for i in range(3)]
    corr = ql.Matrix(3, 3)
    for i in range(3):
        for j in range(3):
            corr[i][j] = 1.0 if i == j else B["rho"]
    bo = ql.BasketOption(ql.AverageBasketPayoff(ql.PlainVanillaPayoff(ql.Option.Call, B["K"]), B["w"]), eu)
    bo.setPricingEngine(ql.MCEuropeanBasketEngine(ql.StochasticProcessArray(procs, corr), "pseudorandom", timeSteps=1,
                                                  brownianBridge=False, antitheticVariate=True,
                                                  requiredSamples=2000000, seed=42))
    mc_row("MC arithmetic basket, 3 assets", "call K=100, rho=0.5 vs MCEuropeanBasketEngine", "basket", bo.NPV(),
           bo.errorEstimate())

    Rb = inp["rainbow"]
    p1 = bsm(Rb["S"][0], Rb["r"], Rb["q"][0], Rb["vol"][0])
    p2 = bsm(Rb["S"][1], Rb["r"], Rb["q"][1], Rb["vol"][1])
    for key, payoff, lab in [("best_call", ql.MaxBasketPayoff(ql.PlainVanillaPayoff(ql.Option.Call, Rb["K"])), "best-of call"),
                             ("worst_call", ql.MinBasketPayoff(ql.PlainVanillaPayoff(ql.Option.Call, Rb["K"])), "worst-of call"),
                             ("best_put", ql.MaxBasketPayoff(ql.PlainVanillaPayoff(ql.Option.Put, Rb["K"])), "best-of put"),
                             ("worst_put", ql.MinBasketPayoff(ql.PlainVanillaPayoff(ql.Option.Put, Rb["K"])), "worst-of put")]:
        bo = ql.BasketOption(payoff, eu)
        bo.setPricingEngine(ql.StulzEngine(p1, p2, Rb["rho"]))
        mc_row("MC rainbow, 2 assets", f"{lab} K=100, rho=0.4 vs StulzEngine", key, bo.NPV())

    H = inp["heston_mc"]
    hp = ql.HestonProcess(flat(H["r"]), flat(0.0), ql.QuoteHandle(ql.SimpleQuote(H["S"])), *H["p"])
    ho = ql.VanillaOption(ql.PlainVanillaPayoff(ql.Option.Call, H["K"]), eu)
    ho.setPricingEngine(ql.AnalyticHestonEngine(ql.HestonModel(hp), 1e-13, 1000000))
    mc_row("MC Heston (Euler full truncation, 200 steps)", "call K=100, P1, T=1 vs AnalyticHestonEngine", "heston_mc",
           ho.NPV(), note="Euler discretisation bias O(dt) possible.")

    # Longstaff-Schwartz vs finite-difference Bermudan (same weekly exercise dates)
    item = "Longstaff-Schwartz Bermudan put (52 dates)"
    for idx, c in enumerate(inp["ls"]):
        p = bsm(c["S"], c["r"], 0.0, c["vol"])
        ex_dates = [TODAY + 7 * k for k in range(1, 53)]
        opt = ql.VanillaOption(ql.PlainVanillaPayoff(ql.Option.Put, c["K"]), ql.BermudanExercise(ex_dates))
        opt.setPricingEngine(ql.FdBlackScholesVanillaEngine(p, 2000, 1000))
        ref = opt.NPV()
        case = f"S={c['S']}, K=40, vol={c['vol']}, r=6% vs FdBlackScholesVanillaEngine Bermudan"
        if "ls" not in inf:
            rec.skip(item, case, f"skipped ({h.skip_ls_reason}): the LSM module depends on Hybridizer.Runtime.CUDAImports types")
            continue
        res = inf["ls"][idx]
        if res is None:
            rec.add(item, case, None, ref, status="gap", note=inf.get("ls_error", "harness error"))
            continue
        v, se = res
        rec.add(item, case, v, ref, mc_stderr=se,
                note=f"stderr={se:.2e}; 65 536 Philox paths, quadratic regression in S. Needs an x64 .NET process "
                     "(Hybridizer.Runtime.CUDAImports does not load on arm64).")
