"""ClosedForm equity formulas vs QuantLib: Black-Scholes, Black-76, implied vols, barriers, Asians, lookbacks, Margrabe,
Stulz, normal distributions (with an mpmath 40-digit arbiter for the distribution functions)."""
import math

import mpmath as mp
import QuantLib as ql

NAME = "closedform"
mp.mp.dps = 40


def run(h, rec):
    rows = h.run(NAME)
    today = ql.Date(15, 1, 2025)
    ql.Settings.instance().evaluationDate = today
    dc = ql.Actual365Fixed()
    dc360 = ql.Actual360()
    cal = ql.NullCalendar()

    def OT(s):
        return ql.Option.Call if s > 0 else ql.Option.Put

    def lbl(s):
        return "call" if s > 0 else "put"

    def flat(r, d=dc):
        return ql.YieldTermStructureHandle(ql.FlatForward(today, ql.QuoteHandle(ql.SimpleQuote(r)), d))

    def volts(v, d=dc):
        return ql.BlackVolTermStructureHandle(ql.BlackConstantVol(today, cal, ql.QuoteHandle(ql.SimpleQuote(v)), d))

    def proc(S, r, q, v, d=dc):
        sq = ql.SimpleQuote(S)
        return ql.BlackScholesMertonProcess(ql.QuoteHandle(sq), flat(q, d), flat(r, d), volts(v, d)), sq

    def proc360(S, r, q, v):
        return proc(S, r, q, v, d=dc360)

    def date_T(T):
        # T in years: Actual/360 so that T*360 is an integer number of days
        d = round(T * 360)
        assert abs(d / 360 - T) < 1e-14, T
        return today + d

    def bs_option(s, S, K, days, r, q, v):
        p, sq = proc(S, r, q, v)
        opt = ql.VanillaOption(ql.PlainVanillaPayoff(OT(s), K), ql.EuropeanExercise(today + days))
        opt.setPricingEngine(ql.AnalyticEuropeanEngine(p))
        return opt, p, sq

    def richardson(f, step):
        return (4 * f(step / 2) - f(step)) / 3

    for row in rows:
        k, p, v = row["kind"], row["p"], row["v"]
        if k == "merton":
            # The wheel lacks JumpDiffusionEngine. Sum unscaled risk-neutral weights from
            # zero in mpmath and evaluate each conditional option with QuantLib.
            s, K, T = p["s"], p["K"], p["T"]
            mean, mu, delta = p["Intensity"] * T, p["LogMean"], p["LogVolatility"]
            a = mu + delta**2 / 2
            mass = mp.exp(-mean)
            price = mp.mpf(0)
            # Fixed ceilings for this grid, well over 15 std deviations above both modes.
            for n in range(1601 if mean > 10 else 61):
                forward = 100 * math.exp(0.02 * T - mean * math.expm1(a) + n * a)
                sd = math.sqrt(0.04 * T + n * delta**2)
                price += mass * ql.blackFormula(OT(s), K, forward, sd, math.exp(-0.03 * T))
                mass = mass * mean / (n + 1)
            rec.add("Merton jump diffusion", f"{lbl(s)} K={K} T={T} intensity={p['Intensity']}",
                    v["Price"], float(price), "QuantLib blackFormula per count, 40-digit Poisson weights from zero")
        elif k == "bs":
            s, S, K, days, r, q, vol = p["s"], p["S"], p["K"], p["days"], p["r"], p["q"], p["vol"]
            case = f"{lbl(s)} S={S} K={K} T={days}/365 r={r} q={q} vol={vol}"
            opt, pr, sq = bs_option(s, S, K, days, r, q, vol)
            rec.add("BS price", case, v["Price"], opt.NPV())
            rec.add("BS delta", case, v["Delta"], opt.delta())
            rec.add("BS gamma", case, v["Gamma"], opt.gamma())
            rec.add("BS vega", case, v["Vega"], opt.vega(), "QuantLib vega = raw dV/dsigma (same unit)")
            rec.add("BS theta", case, v["Theta"], opt.theta(), "QuantLib theta = dV/dt per year (same convention)")
            rec.add("BS rho", case, v["Rho"], opt.rho())
            rec.add("BS dividend rho", case, v["DividendRho"], opt.dividendRho())
            rec.add("BS dual delta (dV/dK)", case, v["DualDelta"], opt.strikeSensitivity())

            # vanna / volga: no QuantLib analytic value -> central finite differences of the QuantLib analytic vega
            def d_spot(step):
                sq.setValue(S + step)
                vu = opt.vega()
                sq.setValue(S - step)
                vd = opt.vega()
                sq.setValue(S)
                return (vu - vd) / (2 * step)

            def d_vol(step):
                o2, _, _ = bs_option(s, S, K, days, r, q, vol + step)
                o3, _, _ = bs_option(s, S, K, days, r, q, vol - step)
                return (o2.vega() - o3.vega()) / (2 * step)

            rec.add("BS vanna", case, v["Vanna"], richardson(d_spot, 1e-3 * S),
                    "QuantLib has no analytic vanna: centred finite difference + Richardson on the QuantLib analytic vega")
            rec.add("BS volga", case, v["Volga"], richardson(d_vol, 1e-3),
                    "QuantLib has no analytic volga: centred finite difference + Richardson on the QuantLib analytic vega")
        elif k == "bs_iv":
            s, S, K, days, r, q, vol = p["s"], p["S"], p["K"], p["days"], p["r"], p["q"], p["vol"]
            case = f"{lbl(s)} S={S} K={K} T={days}/365 true vol={vol} price={v['price']:.6g}"
            opt, pr, sq = bs_option(s, S, K, days, r, q, vol)
            ivq = opt.impliedVolatility(v["price"], pr, 1e-14, 10000, 1e-4, 4.0)
            rec.add("BS implied vol", case, v["iv"], ivq,
                    f"QuantLib impliedVolatility(accuracy=1e-14, Brent). Error vs true vol: InFine {abs(v['iv'] - vol):.1e}, "
                    f"QuantLib {abs(ivq - vol):.1e}")
        elif k == "b76":
            s, F, K, days, r, vol = p["s"], p["F"], p["K"], p["days"], p["r"], p["vol"]
            T = days / 365
            D = math.exp(-r * T)
            sd = vol * math.sqrt(T)
            case = f"{lbl(s)} F={F} K={K} T={days}/365 r={r} vol={vol}"
            bc = ql.BlackCalculator(ql.PlainVanillaPayoff(OT(s), K), F, sd, D)
            price = bc.value()
            rec.add("Black76 price", case, v["Price"], price)
            rec.add("Black76 price (blackFormula)", case, v["Price"], ql.blackFormula(OT(s), K, F, sd, D))
            rec.add("Black76 delta (dV/dF)", case, v["Delta"], bc.deltaForward())
            rec.add("Black76 gamma (d2V/dF2)", case, v["Gamma"], bc.gammaForward())
            vega = bc.vega(T)
            rec.add("Black76 vega", case, v["Vega"], vega)
            rec.add("Black76 theta (F fixed)", case, v["Theta"], r * price - vega * vol / (2 * T),
                    "QuantLib BlackCalculator.theta assumes a spot underlying; reference = rV - vega*sigma/(2T) "
                    "from the QuantLib value() and vega()")
            rec.add("Black76 rho (F fixed)", case, v["Rho"], -T * price,
                    "InFine convention: rho at fixed forward = -T*V (derived from the QuantLib value())")
            rec.add("Black76 dual delta", case, v["DualDelta"], bc.strikeSensitivity())
            pay = ql.PlainVanillaPayoff(OT(s), K)

            def d_fwd(step):
                up = ql.BlackCalculator(pay, F + step, sd, D).vega(T)
                dn = ql.BlackCalculator(pay, F - step, sd, D).vega(T)
                return (up - dn) / (2 * step)

            def d_vol76(step):
                up = ql.BlackCalculator(pay, F, (vol + step) * math.sqrt(T), D).vega(T)
                dn = ql.BlackCalculator(pay, F, (vol - step) * math.sqrt(T), D).vega(T)
                return (up - dn) / (2 * step)

            rec.add("Black76 vanna", case, v["Vanna"], richardson(d_fwd, 1e-3 * F),
                    "finite difference + Richardson on the QuantLib vega")
            rec.add("Black76 volga", case, v["Volga"], richardson(d_vol76, 1e-3),
                    "finite difference + Richardson on the QuantLib vega")
        elif k == "b76_iv":
            s, F, K, days, r, vol = p["s"], p["F"], p["K"], p["days"], p["r"], p["vol"]
            T = days / 365
            D = math.exp(-r * T)
            case = f"{lbl(s)} F={F} K={K} T={days}/365 true vol={vol}"
            sd = ql.blackFormulaImpliedStdDev(OT(s), K, F, v["price"], D, 0.0, ql.nullDouble(), 1e-14, 1000)
            ivq = sd / math.sqrt(T)
            rec.add("Black76 implied vol", case, v["iv"], ivq,
                    f"QuantLib blackFormulaImpliedStdDev(acc=1e-14). Error vs true: InFine {abs(v['iv'] - vol):.1e}, "
                    f"QuantLib {abs(ivq - vol):.1e}")
        elif k == "barrier":
            s, up, is_in, S, K, H, R, T, r, q, vol = (p[x] for x in ("s", "up", "isIn", "S", "K", "H", "rebate", "T", "r", "q", "vol"))
            bt = {(False, True): ql.Barrier.DownIn, (False, False): ql.Barrier.DownOut,
                  (True, True): ql.Barrier.UpIn, (True, False): ql.Barrier.UpOut}[(up, is_in)]
            name = ("up" if up else "down") + "-" + ("in" if is_in else "out") + " " + lbl(s)
            case = f"{name} K={K} H={H} rebate={R} T={T} r={r} q={q} vol={vol}"
            pr, _ = proc360(S, r, q, vol)
            opt = ql.BarrierOption(bt, H, R, ql.PlainVanillaPayoff(OT(s), K), ql.EuropeanExercise(date_T(T)))
            opt.setPricingEngine(ql.AnalyticBarrierEngine(pr))
            rec.add("Barrier (Reiner-Rubinstein)", case, v["price"], opt.NPV())
        elif k == "asian_cont_geo":
            s, S, K, T, r, q, vol = (p[x] for x in ("s", "S", "K", "T", "r", "q", "vol"))
            pr, _ = proc360(S, r, q, vol)
            opt = ql.ContinuousAveragingAsianOption(ql.Average.Geometric, ql.PlainVanillaPayoff(OT(s), K),
                                                    ql.EuropeanExercise(date_T(T)))
            opt.setPricingEngine(ql.AnalyticContinuousGeometricAveragePriceAsianEngine(pr))
            rec.add("Geometric Asian, continuous (average price)", f"{lbl(s)} S={S} K={K} T={T} r={r} q={q} vol={vol}",
                    v["price"], opt.NPV())
        elif k in ("asian_disc_geo", "asian_disc_geo_strike"):
            s, S, r, q, vol = p["s"], p["S"], p["r"], p["q"], p["vol"]
            dates = [today + d for d in p["fixDays"]]
            pr, _ = proc(S, r, q, vol)
            ex = ql.EuropeanExercise(today + p["payDays"])
            if k == "asian_disc_geo":
                K = p["K"]
                opt = ql.DiscreteAveragingAsianOption(ql.Average.Geometric, 1.0, 0, dates,
                                                      ql.PlainVanillaPayoff(OT(s), K), ex)
                opt.setPricingEngine(ql.AnalyticDiscreteGeometricAveragePriceAsianEngine(pr))
                case = f"{lbl(s)} S={S} K={K} 12 monthly fixings (30d) r={r} q={q} vol={vol}"
                npv = opt.NPV()
                rec.add("Geometric Asian, discrete (average price)", case, v["price"], npv)
                rec.add("Geometric Asian, discrete equally spaced (Kemna-Vorst)", case, v["priceEq"], npv)
            else:
                opt = ql.DiscreteAveragingAsianOption(ql.Average.Geometric, 1.0, 0, dates,
                                                      ql.PlainVanillaPayoff(OT(s), 0.0), ex)
                opt.setPricingEngine(ql.AnalyticDiscreteGeometricAverageStrikeAsianEngine(pr))
                if p["fixDays"][0] == 0:
                    case = f"{lbl(s)} S={S} 13 fixings, first fixing = today (D0..D360) r={r} q={q} vol={vol}"
                    rec.add("Geometric Asian, discrete (average strike)", case, v["price"], opt.NPV(),
                            "aligned conventions (first fixing on the valuation date)")
                else:
                    case = f"{lbl(s)} S={S} 12 monthly fixings, first fixing at D+30 r={r} q={q} vol={vol}"
                    rec.add("Geometric Asian, discrete (average strike)", case, v["price"], opt.NPV(),
                            "QuantLib (AnalyticDiscreteGeometricAverageStrikeAsianEngine) measures times from the first "
                            "fixing: it assumes first fixing = valuation date. The InFine formula with times shifted by t1 "
                            "reproduces QuantLib to 5e-15; exact MC (2M paths): call 7.2995+-0.0087, put 5.2639+-0.0050, so "
                            "InFine is correct and QuantLib ignores the period before the first fixing")
        elif k in ("lb_float", "lb_fixed"):
            s, S, ext, K, T, r, q, vol = (p[x] for x in ("s", "S", "ext", "K", "T", "r", "q", "vol"))
            pr, _ = proc360(S, r, q, vol)
            ex = ql.EuropeanExercise(date_T(T))
            if k == "lb_float":
                opt = ql.ContinuousFloatingLookbackOption(ext, ql.FloatingTypePayoff(OT(s)), ex)
                opt.setPricingEngine(ql.AnalyticContinuousFloatingLookbackEngine(pr))
                item = "Floating-strike lookback"
                case = f"{lbl(s)} S={S} observed extremum={ext} T={T} r={r} q={q} vol={vol}"
            else:
                opt = ql.ContinuousFixedLookbackOption(ext, ql.PlainVanillaPayoff(OT(s), K), ex)
                opt.setPricingEngine(ql.AnalyticContinuousFixedLookbackEngine(pr))
                item = "Fixed-strike lookback"
                case = f"{lbl(s)} S={S} K={K} observed extremum={ext} T={T} r={r} q={q} vol={vol}"
            qv = opt.NPV()
            note = ""
            if math.isnan(qv):
                # QuantLib divides by b = r - q: NaN at b = 0. Reference = limit b -> 0 of QuantLib (symmetric means + Richardson).
                engine = (ql.AnalyticContinuousFloatingLookbackEngine if k == "lb_float"
                          else ql.AnalyticContinuousFixedLookbackEngine)

                def sym(step):
                    vals = []
                    for dq in (-step, step):
                        pr2, _ = proc360(S, r, q + dq, vol)
                        opt.setPricingEngine(engine(pr2))
                        vals.append(opt.NPV())
                    return sum(vals) / 2

                qv = richardson(sym, 1e-3)
                note = ("QuantLib returns NaN for r = q (division by b = 0, case not handled by QuantLib); reference = limit "
                        "b->0 of QuantLib (symmetric means at b=+-1e-3, +-5e-4 + Richardson). InFine handles b->0 explicitly")
            rec.add(item, case, v["price"], qv, note)
        elif k == "margrabe":
            p1, _ = proc360(p["S1"], p["r"], p["q1"], p["v1"])
            p2, _ = proc360(p["S2"], p["r"], p["q2"], p["v2"])
            opt = ql.MargrabeOption(1, 1, ql.EuropeanExercise(date_T(p["T"])))
            opt.setPricingEngine(ql.AnalyticEuropeanMargrabeEngine(p1, p2, p["rho"]))
            rec.add("Margrabe (exchange)", f"S1=100 S2=95 T=1 q1=2% q2=3% s1=25% s2=20% rho={p['rho']}", v["price"], opt.NPV())
        elif k == "stulz":
            p1, _ = proc360(p["S1"], p["r"], p["q1"], p["v1"])
            p2, _ = proc360(p["S2"], p["r"], p["q2"], p["v2"])
            pay = (ql.MaxBasketPayoff if p["max"] else ql.MinBasketPayoff)(ql.PlainVanillaPayoff(OT(p["s"]), p["K"]))
            opt = ql.BasketOption(pay, ql.EuropeanExercise(date_T(p["T"])))
            opt.setPricingEngine(ql.StulzEngine(p1, p2, p["rho"]))
            rec.add("Stulz " + ("max" if p["max"] else "min") + " 2 assets",
                    f"{lbl(p['s'])} K={p['K']} S1=100 S2=105 T=1 r=5% vol=20%/30% rho=0.4", v["price"], opt.NPV())
        elif k == "ncdf":
            x = p["x"]
            truth = float(mp.ncdf(x))
            qv = ql.CumulativeNormalDistribution()(x)
            rec.add("Normal CDF", f"x={x}", v["cdf"], qv,
                    f"rel. error vs mpmath: InFine {abs(v['cdf'] - truth) / truth:.1e}, QuantLib {abs(qv - truth) / truth:.1e}")
            tp = float(mp.npdf(x))
            qp = ql.CumulativeNormalDistribution().derivative(x)
            rec.add("Normal PDF", f"x={x}", v["pdf"], qp,
                    f"rel. error vs mpmath: InFine {abs(v['pdf'] - tp) / tp:.1e}, QuantLib {abs(qp - tp) / tp:.1e}")
        elif k == "ninv":
            pp = p["p"]
            truth = float(mp.findroot(lambda x: mp.ncdf(x) - mp.mpf(pp), v["inv"])) if pp != 0.5 else 0.0
            qv = ql.InverseCumulativeNormal()(pp)
            rec.add("Normal inverse CDF", f"p={pp}", v["inv"], qv,
                    "QuantLib InverseCumulativeNormal = Acklam without refinement (accuracy ~1e-9 by design). "
                    f"abs. error vs mpmath: InFine {abs(v['inv'] - truth):.1e}, QuantLib {abs(qv - truth):.1e}")
        elif k == "bvn":
            a, b, rho = p["a"], p["b"], p["rho"]
            qv = ql.BivariateCumulativeNormalDistributionWe04DP(rho)(a, b)
            qd = ql.BivariateCumulativeNormalDistributionDr78(rho)(a, b)
            # truth: P(X<=a, Y<=b) = integral over x<=a of phi(x) Phi((b - rho x)/sqrt(1-rho^2))
            sr = mp.sqrt(1 - mp.mpf(rho) ** 2)
            truth = float(mp.quad(lambda x: mp.npdf(x) * mp.ncdf((b - rho * x) / sr),
                                  [-mp.inf, min(a, 0), a] if a > 0 else [-mp.inf, a]))
            rec.add("Bivariate normal", f"a={a} b={b} rho={rho}", v["cdf"], qv,
                    f"QuantLib We04DP (Genz). abs. error vs mpmath: InFine {abs(v['cdf'] - truth):.1e}, "
                    f"QuantLib We04DP {abs(qv - truth):.1e}, QuantLib Dr78 {abs(qd - truth):.1e}")
