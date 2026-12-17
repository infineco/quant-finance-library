"""Multi-curve vs QuantLib 1.44: a 6M Euribor forecast curve bootstrapped on an exogenous EUR OIS (EUR EStr) discount curve.

QuantLib side: ``DepositRateHelper`` / ``FraRateHelper`` / ``SwapRateHelper(..., discountingCurve=estr)`` into
``PiecewiseLogLinearDiscount`` / ``PiecewiseLinearZero``, with ``ql.Euribor6M()``. InFine side:
``PiecewiseYieldCurveBuilder.WithDiscountCurve``. The €STR curve is bootstrapped by each library from the same quotes (it is the
single-curve OIS case already compared in the ``ois`` area; its discount factors are compared again here because the forecast
curve depends on them). Then dual-curve swaps (spot- and forward-starting, off the pillars) are priced with
``DiscountingSwapEngine(estr)`` on a ``Euribor6M(forecast)`` vs ``VanillaSwap.ParRate/Npv(estr, forecast)``.

Three trade dates exercise the Euribor end-of-month rule (QuantLib's Euribor index rolls month- and year-based tenors end-of-month):
a mid-month one, one whose spot date is the last business day of June and one whose spot is the last business day of February.
"""
import QuantLib as ql

from ..core import CLOSE, GAP, IDENTICAL
from .ois import qd, ds, _ql_index

NAME = "multicurve"

TRADES = ["2025-09-17", "2025-06-26", "2026-02-26"]
INTERPS = ["LogLinearDiscount", "LinearZero"]

ESTR = [("deposit", "1D", 0.01920), ("ois", "1W", 0.01925), ("ois", "2W", 0.01928), ("ois", "1M", 0.01935),
        ("ois", "2M", 0.01942), ("ois", "3M", 0.01950), ("ois", "6M", 0.01968), ("ois", "9M", 0.01985),
        ("ois", "1Y", 0.02005), ("ois", "18M", 0.02040), ("ois", "2Y", 0.02075), ("ois", "3Y", 0.02150),
        ("ois", "4Y", 0.02215), ("ois", "5Y", 0.02275), ("ois", "7Y", 0.02380), ("ois", "10Y", 0.02510),
        ("ois", "12Y", 0.02575), ("ois", "15Y", 0.02630), ("ois", "20Y", 0.02655), ("ois", "25Y", 0.02620),
        ("ois", "30Y", 0.02560), ("ois", "40Y", 0.02400), ("ois", "50Y", 0.02250)]

# 6M Euribor: deposit, FRAs 6x12 and 12x18, swaps 2Y-50Y (about 20-40 bp over the OIS curve, a plausible 6M basis)
EURIBOR = [("deposit", "6M", 0.02105), ("fra", "6M", 0.02148), ("fra", "12M", 0.02215),
           ("swap", "2Y", 0.02390), ("swap", "3Y", 0.02455), ("swap", "4Y", 0.02515), ("swap", "5Y", 0.02575),
           ("swap", "6Y", 0.02635), ("swap", "7Y", 0.02690), ("swap", "8Y", 0.02745), ("swap", "9Y", 0.02790),
           ("swap", "10Y", 0.02830), ("swap", "12Y", 0.02890), ("swap", "15Y", 0.02930), ("swap", "20Y", 0.02945),
           ("swap", "25Y", 0.02905), ("swap", "30Y", 0.02845), ("swap", "40Y", 0.02680), ("swap", "50Y", 0.02510)]

# 3M Euribor: 3M deposit, then 3M-versus-6M basis swaps (spread on the 3M leg)
BASIS = [("deposit", "3M", 0.02050), ("basis", "1Y", 0.00095), ("basis", "2Y", 0.00090), ("basis", "3Y", 0.00085),
         ("basis", "4Y", 0.00080), ("basis", "5Y", 0.00075), ("basis", "7Y", 0.00070), ("basis", "10Y", 0.00060),
         ("basis", "12Y", 0.00055), ("basis", "15Y", 0.00050), ("basis", "20Y", 0.00045), ("basis", "30Y", 0.00040),
         ("basis", "40Y", 0.00035), ("basis", "50Y", 0.00030)]
OFF_BASIS = ["18M", "42M", "6Y", "8Y", "13M", "25Y", "35Y"]

OFF = [("0D", "42M"), ("0D", "8Y"), ("0D", "13M"), ("0D", "25Y"), ("0D", "35Y"), ("1Y", "4Y"), ("6M", "2Y"), ("5Y", "10Y"),
       ("10Y", "15Y")]


PILLAR_INSTRUMENTS = ([("deposit", "6M"), ("fra", "6M"), ("fra", "12M")] + [("swap", t) for t in ("1Y", "2Y", "5Y", "10Y", "30Y", "50Y")] +
                      [("basis", t) for t in ("1Y", "5Y", "30Y")] + [("swap", "5Y", "1Y"), ("swap", "10Y", "5Y"), ("swap", "2Y", "6M")])


def trade_dates():
    """Every TARGET business day of 2025-2026 (QuantLib adjusts a non-business evaluation date, InFine takes the trade date as given)."""
    cal = ql.TARGET()
    d, out = ql.Date(2, 1, 2025), []
    while d <= ql.Date(31, 12, 2026):
        if cal.isBusinessDay(d):
            out.append(ds(d))
        d += 1
    return out


def make_inputs():
    boots = []
    for trade in TRADES:
        for interp in INTERPS:
            boots.append(dict(trade=trade, interp=interp,
                              estr=[dict(kind=k, tenor=t, rate=r) for k, t, r in ESTR],
                              euribor=[dict(kind=k, tenor=t, rate=r) for k, t, r in EURIBOR],
                              offSwaps=[dict(forward=f, tenor=t) for f, t in OFF],
                              basis=[dict(kind=k, tenor=t, rate=r) for k, t, r in BASIS], offBasis=OFF_BASIS))
    pillars = [dict(trade=t, instruments=[dict(kind=i[0], tenor=i[1], rate=0.0, **({"forward": i[2]} if len(i) > 2 else {})) for i in PILLAR_INSTRUMENTS]) for t in trade_dates()]
    return {"bootstraps": boots, "pillars": pillars}


def _tol(v, ident, close):
    return IDENTICAL if v <= ident else (CLOSE if v <= close else GAP)


def _pillar_rows(inputs, data, rec, inst):
    """QuantLib's helper pillar (LastRelevantDate) against ICurveInstrument.MaturityDate, on every business day of 2025-2026."""
    TARGET = ql.TARGET()
    flat = ql.YieldTermStructureHandle(ql.FlatForward(ql.Date(2, 1, 2025), 0.02, ql.Actual365Fixed()))
    e6, e3 = ql.Euribor6M(), ql.Euribor3M()
    bad, total, examples = {}, {}, {}
    for c, r in zip(inputs["pillars"], data["pillars"]):
        trade = qd(c["trade"])
        inst.evaluationDate = trade
        for q, got in zip(c["instruments"], r["dates"]):
            kind, tenor = q["kind"], q["tenor"]
            qh = ql.QuoteHandle(ql.SimpleQuote(0.02))
            if kind == "deposit":
                helper = ql.DepositRateHelper(qh, e6)
            elif kind == "fra":
                helper = ql.FraRateHelper(qh, ql.Period(tenor), e6)
            elif kind == "swap":
                helper = ql.SwapRateHelper(qh, ql.Period(tenor), TARGET, ql.Annual, ql.ModifiedFollowing,
                                           ql.Thirty360(ql.Thirty360.BondBasis), e6, ql.QuoteHandle(), ql.Period(q.get("forward", "0D")), flat)
            else:
                helper = ql.IborIborBasisSwapRateHelper(qh, ql.Period(tenor), 2, TARGET, ql.ModifiedFollowing, False, e3, e6, flat, True)
            key = f"{kind} {q['forward']}x{tenor}" if "forward" in q else f"{kind} {tenor}"
            total[key] = total.get(key, 0) + 1
            if ds(helper.pillarDate()) != got:
                bad[key] = bad.get(key, 0) + 1
                examples.setdefault(key, []).append(f"{c['trade']}: InFine {got} QuantLib {ds(helper.pillarDate())}")
    for key in total:
        n, nb = total[key], bad.get(key, 0)
        rec.add("Multi-curve pillars", f"{key}: pillar date on {n} business days (2025-2026)", f"{n - nb}/{n} OK", f"{n}/{n} OK",
                "QuantLib helper pillarDate() (Pillar::LastRelevantDate) vs MaturityDate; Euribor 6M / 3M conventions, spot- and forward-starting. "
                + "; ".join(examples.get(key, [])[:3]), status=GAP if nb else IDENTICAL)


def run(h, rec):
    inputs = make_inputs()
    data = h.run(NAME, inputs)
    inst = ql.Settings.instance()
    A365 = ql.Actual365Fixed()
    CURVES = {"LogLinearDiscount": ql.PiecewiseLogLinearDiscount, "LinearZero": ql.PiecewiseLinearZero}
    BOOT = "Multi-curve bootstrap"
    PRICE = "Multi-curve swap pricing"
    TARGET = ql.TARGET()
    _pillar_rows(inputs, data, rec, inst)
    for c, r in zip(inputs["bootstraps"], data["bootstraps"]):
        trade = qd(c["trade"])
        inst.evaluationDate = trade
        interp = c["interp"]
        label = f"{c['trade']} {interp}, {len(c['euribor'])} Euribor 6M quotes on a {len(c['estr'])}-quote EStr curve"

        # ---- exogenous discount curve
        quotes = []
        eh = []
        for q in c["estr"]:
            quotes.append(ql.SimpleQuote(q["rate"]))
            qh = ql.QuoteHandle(quotes[-1])
            if q["kind"] == "deposit":
                eh.append(ql.DepositRateHelper(qh, ql.Period(q["tenor"]), 0, TARGET, ql.Following, False, ql.Actual360()))
            else:
                eh.append(ql.OISRateHelper(2, ql.Period(q["tenor"]), qh, ql.Estr(), ql.YieldTermStructureHandle(), False, 1))
        estr = CURVES[interp](trade, eh, A365)
        estr.enableExtrapolation()
        estr_hdl = ql.YieldTermStructureHandle(estr)
        md = max(abs(estr.discount(qd(g["date"])) - g["df"]) / g["df"] for g in r["estrGrid"])
        rec.add(BOOT, f"{label}: EStr discount curve DF (monthly grid)", f"max rel d={md:.2e}", "",
                "single-curve OIS bootstrap, the baseline the forecast curve is discounted on", status=_tol(md, 1e-11, 1e-9))

        # ---- Euribor 6M forecast curve
        euribor = ql.Euribor6M()
        helpers = []
        for q in c["euribor"]:
            quotes.append(ql.SimpleQuote(q["rate"]))
            qh = ql.QuoteHandle(quotes[-1])
            if q["kind"] == "deposit":
                helpers.append(ql.DepositRateHelper(qh, euribor))
            elif q["kind"] == "fra":
                helpers.append(ql.FraRateHelper(qh, ql.Period(q["tenor"]), euribor))
            else:
                helpers.append(ql.SwapRateHelper(qh, ql.Period(q["tenor"]), TARGET, ql.Annual, ql.ModifiedFollowing,
                                                 ql.Thirty360(ql.Thirty360.BondBasis), euribor, ql.QuoteHandle(), ql.Period(0, ql.Days),
                                                 estr_hdl))
        curve = CURVES[interp](trade, helpers, A365)
        curve.enableExtrapolation()
        hdl = ql.YieldTermStructureHandle(curve)
        qpill = [ds(d) for d in curve.dates()[1:]]
        same = r["pillars"] == qpill
        rec.add(BOOT, f"{label}: pillar dates", f"{len(r['pillars'])} pillars" if same else " ".join(r["pillars"]),
                f"{len(qpill)} pillars" if same else " ".join(qpill),
                "QuantLib pillar = Pillar::LastRelevantDate (deposit/FRA: index maturity; swap: last accrual end, no payment lag); "
                "InFine pillar = ICurveInstrument.MaturityDate", status=GAP if not same else IDENTICAL)
        md = max(abs(curve.discount(qd(d)) - v) / v for d, v in zip(r["pillars"], r["pillarDf"]))
        rec.add(BOOT, f"{label}: forecast DF at pillars", f"max rel d={md:.2e}", "", "", status=_tol(md, 1e-11, 1e-9))
        mdf = max(abs(curve.discount(qd(g["date"])) - g["df"]) / g["df"] for g in r["grid"])
        mz = max(abs(curve.zeroRate(qd(g["date"]), A365, ql.Continuous).rate() - g["z"]) for g in r["grid"])
        rec.add(BOOT, f"{label}: forecast DF between pillars (monthly grid)", f"max rel d={mdf:.2e}", "", f"{len(r['grid'])} dates",
                status=_tol(mdf, 1e-11, 1e-9))
        rec.add(BOOT, f"{label}: forecast continuous zero rate on the grid", f"max d={mz:.2e}", "", "", status=_tol(mz, 1e-12, 1e-9))
        mf = max(abs(curve.forwardRate(qd(g["start"]), qd(g["end"]), ql.Actual360(), ql.Simple).rate() - g["f"]) for g in r["forwards"])
        rec.add(BOOT, f"{label}: simple Act/360 6M forward Euribor on the grid", f"max d={mf:.2e}", "",
                f"{len(r['forwards'])} forward periods starting on the monthly grid; a forward is a ratio of two discount factors divided by "
                f"tau = 0.5, so the 1e-11 relative discount-factor tolerance becomes a 5e-12 absolute one", status=_tol(mf, 5e-12, 1e-9))
        qerr = max(abs(hh.quoteError()) for hh in helpers)
        rec.add(BOOT, f"{label}: repricing error (max |implied - quote|)", f"InFine {r['maxErr']:.2e}", f"QuantLib {qerr:.2e}",
                "bound 1e-12 for InFine (Brent tolerance 1e-14); 1e-11 for QuantLib, whose default bootstrap accuracy is 1e-12 on the pillar "
                "value", status=IDENTICAL if r["maxErr"] <= 1e-12 and qerr <= 1e-11 else GAP)

        # ---- dual-curve swaps on the two curves (off the pillars and forward starting)
        idx = ql.Euribor6M(hdl)
        engine = ql.DiscountingSwapEngine(estr_hdl)
        wp = wn = wf = wa = 0.0
        n_bad_dates = 0
        bad_examples = []
        swaps = []
        for o, offc in zip(r["off"], c["offSwaps"]):
            fwd = ql.Period(offc["forward"])
            s = ql.MakeVanillaSwap(ql.Period(offc["tenor"]), idx, 0.03, fwd, nominal=1e6, pricingEngine=engine,
                                   fixedLegTenor=ql.Period(1, ql.Years), fixedLegDayCount=ql.Thirty360(ql.Thirty360.BondBasis),
                                   fixedLegCalendar=TARGET, floatingLegCalendar=TARGET,
                                   fixedLegConvention=ql.ModifiedFollowing, floatingLegConvention=ql.ModifiedFollowing,
                                   fixedLegTerminationDateConvention=ql.ModifiedFollowing,
                                   floatingLegTerminationDateConvention=ql.ModifiedFollowing,
                                   fixedLegEndOfMonth=False, floatingLegEndOfMonth=False)
            swaps.append(s)
            qd_ = dict(start=ds(s.startDate()), end=ds(s.maturityDate()),
                       fixedPeriods=[[ds(x.accrualStartDate()), ds(x.accrualEndDate())] for x in map(ql.as_fixed_rate_coupon, s.fixedLeg())],
                       floatingPeriods=[[ds(x.accrualStartDate()), ds(x.accrualEndDate())] for x in map(ql.as_floating_rate_coupon, s.floatingLeg())])
            bad = [k for k in qd_ if qd_[k] != o[k]]
            if bad:
                n_bad_dates += 1
                bad_examples.append(f"{offc['forward']}x{offc['tenor']}: {','.join(bad)}")
            wp = max(wp, abs(s.fairRate() - o["par"]))
            wn = max(wn, abs(s.NPV() - o["npv"]) / 1e6)
            wf = max(wf, abs(abs(s.floatingLegNPV()) - o["floatingPv"]) / 1e6)
            wa = max(wa, abs(abs(s.fixedLegBPS()) / 1e-4 / 1e6 - o["annuity"]) / o["annuity"])
        n = len(r["off"])
        eng = "ql.MakeVanillaSwap + ql.Euribor6M(forecast curve), DiscountingSwapEngine(EStr curve)"
        rec.add(PRICE, f"{label}: accrual periods of the {n} swaps (both legs)", f"{n - n_bad_dates}/{n} OK", f"{n}/{n} OK",
                eng + ". " + "; ".join(bad_examples[:3]), status=GAP if n_bad_dates else IDENTICAL)
        rec.add(PRICE, f"{label}: dual-curve par rate of {n} off-pillar / forward-starting swaps", f"max d={wp:.2e}", "", eng,
                status=_tol(wp, 1e-11, 1e-9))
        rec.add(PRICE, f"{label}: NPV per unit notional of the same swaps (3% fixed)", f"max d={wn:.2e}", "", eng, status=_tol(wn, 1e-11, 1e-9))
        rec.add(PRICE, f"{label}: floating-leg PV per unit notional of the same swaps", f"max d={wf:.2e}", "", eng,
                status=_tol(wf, 1e-11, 1e-9))
        rec.add(PRICE, f"{label}: fixed-leg annuity (discounted on EStr) of the same swaps", f"max rel d={wa:.2e}", "", eng,
                status=_tol(wa, 1e-11, 1e-9))

        # Each SimpleQuote notifies its helpers, invalidating the affected QuantLib curves.
        assert len(r["quoteDv01"]) == len(quotes)
        worst = 0.0
        for quote, row in zip(quotes, r["quoteDv01"]):
            assert len(row) == len(swaps)
            rate = quote.value()
            quote.setValue(rate + 1e-4)
            up = [s.NPV() for s in swaps]
            quote.setValue(rate - 1e-4)
            down = [s.NPV() for s in swaps]
            quote.setValue(rate)
            worst = max(worst, max(abs(value - (u - d) / 2) for value, u, d in zip(row, up, down)))
        rec.add("Market quote DV01", f"{label}: {len(quotes)} buckets on {len(swaps)} swaps",
                f"max EUR/bp d={worst:.2e}", "", "Central +/-1 bp. Absolute 1e-4 EUR/bp on EUR 1m allows for bootstrap "
                "roundoff in two NPVs, including buckets near zero.", status=_tol(worst, 1e-8, 1e-4))

        # ---- Euribor 3M curve from 3M-versus-6M basis swaps (IborIborBasisSwapRateHelper, spread on the bootstrapped 3M index)
        b = r["basis"]
        euribor3 = ql.Euribor3M()
        bh = []
        for q in c["basis"]:
            qh = ql.QuoteHandle(ql.SimpleQuote(q["rate"]))
            if q["kind"] == "deposit":
                bh.append(ql.DepositRateHelper(qh, euribor3))
            else:
                bh.append(ql.IborIborBasisSwapRateHelper(qh, ql.Period(q["tenor"]), 2, TARGET, ql.ModifiedFollowing, False, euribor3,
                                                         ql.Euribor6M(hdl), estr_hdl, True))
        curve3 = CURVES[interp](trade, bh, A365)
        curve3.enableExtrapolation()
        curve3.discount(1.0)
        blabel = f"{c['trade']} {interp}, 3M curve from {len(c['basis'])} quotes (3M deposit, 3M/6M basis swaps) on the EStr and 6M curves"
        qpill = [ds(d) for d in curve3.dates()[1:]]
        same = b["pillars"] == qpill
        rec.add(BOOT, f"{blabel}: pillar dates", f"{len(b['pillars'])} pillars" if same else " ".join(b["pillars"]),
                f"{len(qpill)} pillars" if same else " ".join(qpill),
                "QuantLib pillar = Pillar::LastRelevantDate of IborIborBasisSwapRateHelper; InFine pillar = TenorBasisSwap.MaturityDate",
                status=GAP if not same else IDENTICAL)
        md = max(abs(curve3.discount(qd(d)) - v) / v for d, v in zip(b["pillars"], b["pillarDf"]))
        rec.add(BOOT, f"{blabel}: 3M DF at pillars", f"max rel d={md:.2e}", "", "", status=_tol(md, 1e-11, 1e-9))
        mdf = max(abs(curve3.discount(qd(g["date"])) - g["df"]) / g["df"] for g in b["grid"])
        rec.add(BOOT, f"{blabel}: 3M DF between pillars (monthly grid)", f"max rel d={mdf:.2e}", "", f"{len(b['grid'])} dates",
                status=_tol(mdf, 1e-11, 1e-9))
        mf = max(abs(curve3.forwardRate(qd(g["start"]), qd(g["end"]), ql.Actual360(), ql.Simple).rate() - g["f"]) for g in b["forwards"])
        rec.add(BOOT, f"{blabel}: simple Act/360 3M forward Euribor on the grid", f"max d={mf:.2e}", "",
                f"{len(b['forwards'])} forward periods; absolute 5e-12 as for the 6M forwards (tau = 0.25 here)", status=_tol(mf, 5e-12, 1e-9))
        qerr = max(abs(hh.quoteError()) for hh in bh)
        rec.add(BOOT, f"{blabel}: repricing error (max |implied - quote|)", f"InFine {b['maxErr']:.2e}", f"QuantLib {qerr:.2e}",
                "bound 1e-12 for InFine, 1e-11 for QuantLib (see the 6M curve)", status=IDENTICAL if b["maxErr"] <= 1e-12 and qerr <= 1e-11 else GAP)

        # off-pillar basis swaps priced on both libraries' curves, legs built independently with ql.IborLeg
        i3 = ql.Euribor3M(ql.YieldTermStructureHandle(curve3))
        spot = TARGET.advance(trade, 2, ql.Days)
        wp = wl3 = wl6 = wa = 0.0
        n_bad_dates = 0
        bad_examples = []
        for o, tenor in zip(b["off"], c["offBasis"]):
            end = spot + ql.Period(tenor)

            def leg(index, months):
                sch = ql.Schedule(spot, end, ql.Period(months, ql.Months), TARGET, ql.ModifiedFollowing, ql.ModifiedFollowing,
                                  ql.DateGeneration.Backward, False)
                return sch, ql.IborLeg([1e6], sch, index, ql.Actual360(), ql.ModifiedFollowing)
            s3, l3 = leg(i3, 3)
            s6, l6 = leg(ql.Euribor6M(hdl), 6)
            qdates = dict(spreadPeriods=[[ds(s3[k]), ds(s3[k + 1])] for k in range(len(s3) - 1)],
                          referencePeriods=[[ds(s6[k]), ds(s6[k + 1])] for k in range(len(s6) - 1)])
            bad = [k for k in qdates if qdates[k] != o[k]]
            if bad:
                n_bad_dates += 1
                bad_examples.append(f"{tenor}: {','.join(bad)}")
            pv3 = ql.CashFlows.npv(l3, estr, False)
            pv6 = ql.CashFlows.npv(l6, estr, False)
            annuity = abs(ql.CashFlows.bps(l3, estr, False)) / 1e-4 / 1e6
            wl3 = max(wl3, abs(pv3 - o["spreadLegPv"]) / 1e6)
            wl6 = max(wl6, abs(pv6 - o["referenceLegPv"]) / 1e6)
            wa = max(wa, abs(annuity - o["annuity"]) / annuity)
            wp = max(wp, abs((pv6 - pv3) / 1e6 / annuity - o["par"]))
        n = len(b["off"])
        eng = "ql.IborLeg of Euribor3M(3M curve) and Euribor6M(6M curve), ql.CashFlows.npv on the EStr curve"
        rec.add(PRICE, f"{blabel}: accrual periods of {n} basis swaps (both legs)", f"{n - n_bad_dates}/{n} OK", f"{n}/{n} OK",
                eng + ". " + "; ".join(bad_examples[:3]), status=GAP if n_bad_dates else IDENTICAL)
        rec.add(PRICE, f"{blabel}: par basis spread of {n} off-pillar swaps", f"max d={wp:.2e}", "", eng, status=_tol(wp, 1e-11, 1e-9))
        rec.add(PRICE, f"{blabel}: 3M-leg PV (no spread) per unit notional", f"max d={wl3:.2e}", "", eng, status=_tol(wl3, 1e-11, 1e-9))
        rec.add(PRICE, f"{blabel}: 6M-leg PV per unit notional", f"max d={wl6:.2e}", "", eng, status=_tol(wl6, 1e-11, 1e-9))
        rec.add(PRICE, f"{blabel}: 3M-leg annuity", f"max rel d={wa:.2e}", "", eng, status=_tol(wa, 1e-11, 1e-9))
