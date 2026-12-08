"""OIS vs QuantLib 1.44: swap dates (MakeOIS), par rate / NPV / PV01 / par spread on a given curve (OvernightIndexedSwap with a
DiscountingSwapEngine), and the single-curve OIS bootstrap (OISRateHelper, DepositRateHelper, PiecewiseLogLinearDiscount /
PiecewiseLinearZero / PiecewiseMonotonicParabolicCubicZero). The cases are generated here, deterministically; nothing is committed.

Conventions under test (README of the lot: docs in OisConventions): EUR = TARGET, spot 2, payment lag 1, ModifiedFollowing, annual
both legs, Act/360; USD SOFR = SOFR calendar, spot 2, payment lag 2. QuantLib is given settlementDays and paymentLag explicitly
(its OISRateHelper default payment lag is 0) and its default end-of-month rule (EOM when the start is the last business day).
"""
import math
import random

import QuantLib as ql

from ..core import CLOSE, GAP, IDENTICAL

NAME = "ois"
SEED = 20261208

SETTLEMENT_DAYS = 2
PAYMENT_LAG = {"ESTR": 1, "SOFR": 2}
CURVE_DAYS = [7, 30, 91, 182, 365, 730, 1095, 1826, 2557, 3652, 5479, 7305, 10958, 14610, 18262, 20089, 22000]


def qd(s):
    y, m, d = map(int, s.split("-"))
    return ql.Date(d, m, y)


def ds(d):
    return f"{d.year():04d}-{d.month():02d}-{d.dayOfMonth():02d}"


def _zero(t):
    return 0.030 + 0.012 * (1 - math.exp(-t / 2.5)) + 0.0015 * math.sin(1.3 * t)


def _ql_index(name, hdl=None):
    cls = ql.Estr if name == "ESTR" else ql.Sofr
    return cls(hdl) if hdl is not None else cls()


def _history(index_name, upto, include_upto, first=ql.Date(2, 1, 2023)):
    """Deterministic fixing history: every business day of the index calendar from ``first`` up to ``upto`` (excluded unless asked)."""
    cal = _ql_index(index_name).fixingCalendar()
    out = []
    d = first
    while d < upto or (include_upto and d == upto):
        if cal.isBusinessDay(d):
            out.append([ds(d), 0.025 + 0.0003 * ((d.serialNumber() % 7) - 3) + 0.00001 * ((d.serialNumber() // 7) % 5)])
        d += 1
    return out


def make_inputs():
    inp = {}
    dfs = [math.exp(-_zero(d / 365.0) * d / 365.0) for d in CURVE_DAYS]
    inp["curve"] = {"days": CURVE_DAYS, "dfs": dfs}

    # ---- dates: every third day of 2025-01..2026-06 (weekends and holidays included, QuantLib counts the spot lag from the
    # evaluation date itself), short tenors on all of them, long ones and forward starts on a subset
    dates = []
    d0 = ql.Date(1, 1, 2025)
    days = [d0 + 3 * i for i in range((ql.Date(30, 6, 2026) - d0) // 3 + 1)]
    short = ["1D", "1W", "2W", "3W", "1M", "2M", "3M", "4M", "6M", "9M", "1Y", "15M", "18M", "2Y", "3Y", "5Y", "10Y"]
    long_ = ["15Y", "20Y", "30Y", "50Y"]
    fwd = [("1M", "3M"), ("6M", "2Y"), ("1Y", "5Y"), ("2W", "1Y")]
    for idx in ("ESTR", "SOFR"):
        for i, d in enumerate(days):
            for t in short:
                dates.append(dict(index=idx, trade=ds(d), tenor=t, forward="0D"))
            if i % 10 == 0:
                for t in long_:
                    dates.append(dict(index=idx, trade=ds(d), tenor=t, forward="0D"))
            if i % 5 == 0:
                for f, t in fwd:
                    dates.append(dict(index=idx, trade=ds(d), tenor=t, forward=f))
    inp["dates"] = dates

    # ---- generic schedules: effective and termination dates around month ends, so that the end-of-month rule, the snapping of the
    # interior dates and the skipping of dates that roll onto the same business day are all exercised
    rng = random.Random(SEED)
    schedules = []
    for _ in range(6000):
        y, m = rng.choice([2024, 2025, 2026]), rng.randint(1, 12)
        eff = ql.Date(1, m, y) + rng.randint(24, 33)
        eff = ql.Date(min(eff.dayOfMonth(), ql.Date.endOfMonth(ql.Date(1, m, y)).dayOfMonth()), m, y) if rng.random() < 0.3 else eff
        term = eff + rng.choice([20, 45, 95, 190, 380, 400, 730, 1096, 1830]) + rng.randint(-3, 3)
        schedules.append(dict(effective=ds(eff), termination=ds(term), calendar=rng.choice(["TARGET", "SOFR", "London"]),
                              convention=rng.choice(["ModifiedFollowing", "Following", "Preceding", "ModifiedPreceding"]),
                              frequency=rng.choice(["Annual", "Semiannual", "Quarterly", "Bimonthly", "Monthly"]),
                              forward=rng.random() < 0.4, eom=rng.random() < 0.7))
    inp["schedules"] = schedules

    # ---- pricing
    pricing = []

    def add(idx, valuation, kind, tenor="", forward="0D", start="", end="", fixed=0.03, spread=0.0005, notional=1e7, payer=True,
            lookback=0, shift=False, history_mode=0):
        label = (f"{idx} {valuation} " + (f"{start}->{end}" if kind == "seasoned" else f"{forward}x{tenor}")
                 + (f" lb{lookback}{'s' if shift else ''}" if lookback else "") + ("" if payer else " rcv"))
        hist = _history(idx, qd(valuation), history_mode == 2) if kind == "seasoned" or lookback else []
        pricing.append(dict(id=label, index=idx, valuation=valuation, kind=kind, tenor=tenor, forward=forward, start=start, end=end,
                            fixed=fixed, spread=spread, notional=notional, payer=payer, lookback=lookback, shift=shift,
                            history=hist, historyMode=history_mode))

    for idx, val in (("ESTR", "2025-03-14"), ("ESTR", "2025-09-17"), ("SOFR", "2025-03-14"), ("SOFR", "2025-09-17")):
        for t in ["1W", "2W", "1M", "3M", "6M", "1Y", "2Y", "5Y", "10Y", "20Y", "30Y", "50Y"]:
            add(idx, val, "spot", t, payer=(t != "5Y"))
    for idx in ("ESTR", "SOFR"):
        for t in ["1M", "2M", "3M", "6M", "1Y", "2Y", "5Y"]:  # spot = 2025-06-30, last business day of the month: EOM rule
            add(idx, "2025-06-26", "spot", t)
        for f, t in [("1M", "3M"), ("6M", "2Y"), ("1Y", "5Y"), ("5Y", "10Y"), ("10Y", "20Y"), ("2M", "1Y")]:
            add(idx, "2025-09-17", "forward", t, f)
        for start, end in [("2024-03-20", "2029-03-20"), ("2024-10-02", "2026-10-02"), ("2025-06-30", "2026-06-30"),
                           ("2025-09-10", "2025-12-10"), ("2024-09-19", "2025-09-19"), ("2025-08-29", "2027-08-29")]:
            for mode in (1, 2):
                add(idx, "2025-09-17", "seasoned", start=start, end=end, history_mode=mode, fixed=0.031)
    # ISDA 2021 variants: lookback (with and without observation shift) on a fresh and on a seasoned swap
    for idx, lb, sh in (("SOFR", 2, True), ("SOFR", 5, False), ("ESTR", 5, True), ("ESTR", 3, False)):
        add(idx, "2025-09-17", "spot", "2Y", lookback=lb, shift=sh)
        add(idx, "2025-09-17", "seasoned", start="2025-03-20", end="2027-03-20", lookback=lb, shift=sh, history_mode=1)
    inp["pricing"] = pricing

    # ---- bootstrap
    estr = [("deposit", "1D", 0.01920), ("ois", "1W", 0.01925), ("ois", "2W", 0.01928), ("ois", "1M", 0.01935),
            ("ois", "2M", 0.01942), ("ois", "3M", 0.01950), ("ois", "6M", 0.01968), ("ois", "9M", 0.01985),
            ("ois", "1Y", 0.02005), ("ois", "18M", 0.02040), ("ois", "2Y", 0.02075), ("ois", "3Y", 0.02150),
            ("ois", "4Y", 0.02215), ("ois", "5Y", 0.02275), ("ois", "7Y", 0.02380), ("ois", "10Y", 0.02510),
            ("ois", "12Y", 0.02575), ("ois", "15Y", 0.02630), ("ois", "20Y", 0.02655), ("ois", "25Y", 0.02620),
            ("ois", "30Y", 0.02560), ("ois", "40Y", 0.02400), ("ois", "50Y", 0.02250)]
    sofr = [("deposit", "1D", 0.04310), ("ois", "1W", 0.04305), ("ois", "2W", 0.04290), ("ois", "1M", 0.04250),
            ("ois", "2M", 0.04180), ("ois", "3M", 0.04110), ("ois", "6M", 0.03950), ("ois", "9M", 0.03820),
            ("ois", "1Y", 0.03720), ("ois", "18M", 0.03580), ("ois", "2Y", 0.03490), ("ois", "3Y", 0.03420),
            ("ois", "4Y", 0.03430), ("ois", "5Y", 0.03470), ("ois", "7Y", 0.03580), ("ois", "10Y", 0.03740),
            ("ois", "12Y", 0.03810), ("ois", "15Y", 0.03850), ("ois", "20Y", 0.03810), ("ois", "25Y", 0.03720),
            ("ois", "30Y", 0.03640), ("ois", "40Y", 0.03420), ("ois", "50Y", 0.03230)]
    off = [("0D", "4Y"), ("0D", "8Y"), ("0D", "13M"), ("0D", "25Y"), ("1Y", "4Y"), ("6M", "2Y"), ("5Y", "10Y")]
    boots = []
    for idx, quotes in (("ESTR", estr), ("SOFR", sofr)):
        # The monotone cubic is not repeated here: its differences with QuantLib are the documented ones of the market area
        # (allowlist "cubic-bootstrap-extended-hyman": t=0 node and extended Hyman filter), independent of the instruments.
        for interp in ("LogLinearDiscount", "LinearZero"):
            boots.append(dict(index=idx, trade="2025-09-17", interp=interp, offSwaps=[dict(forward=f, tenor=t) for f, t in off],
                              quotes=[dict(kind=k, tenor=t, rate=r) for k, t, r in quotes]))
    inp["bootstrap"] = boots
    return inp


def _make_ois(c, hdl, spread=None, notional=None, fixed=None, payer=None):
    name = c["index"]
    kw = dict(paymentLag=PAYMENT_LAG[name], nominal=c["notional"] if notional is None else notional,
              overnightLegSpread=c["spread"] if spread is None else spread,
              receiveFixed=not (c["payer"] if payer is None else payer))
    if c["lookback"]:
        kw["lookbackDays"] = c["lookback"]
    if c["shift"]:
        kw["applyObservationShift"] = True
    idx = _ql_index(name, hdl)
    rate = c["fixed"] if fixed is None else fixed
    if c["kind"] == "seasoned":
        kw.update(effectiveDate=qd(c["start"]), terminationDate=qd(c["end"]))
        return ql.MakeOIS(ql.Period(1, ql.Years), idx, rate, ql.Period(0, ql.Days), **kw)
    kw["settlementDays"] = SETTLEMENT_DAYS
    return ql.MakeOIS(ql.Period(c["tenor"]), idx, rate, ql.Period(c["forward"]), **kw)


def _tol(v, ident, close):
    return IDENTICAL if v <= ident else (CLOSE if v <= close else GAP)


def run(h, rec):
    inputs = make_inputs()
    data = h.run(NAME, inputs)
    inst = ql.Settings.instance()
    A365 = ql.Actual365Fixed()

    # ------------------------------------------------------------------ dates
    ITEM = "OIS schedule"
    bad = {}
    total = {}
    yf_max = {}
    examples = {}
    n_errors = {}
    for c, r in zip(inputs["dates"], data["dates"]):
        inst.evaluationDate = qd(c["trade"])
        key = c["index"]
        total[key] = total.get(key, 0) + 1
        try:
            s = ql.MakeOIS(ql.Period(c["tenor"]), _ql_index(c["index"]), 0.03, ql.Period(c["forward"]),
                           settlementDays=SETTLEMENT_DAYS, paymentLag=PAYMENT_LAG[c["index"]])
            q_error = False
        except RuntimeError:
            q_error = True
        if q_error or r["error"]:
            n_errors[key] = n_errors.get(key, 0) + (1 if q_error and r["error"] else 0)
            if q_error != r["error"]:
                bad[key] = bad.get(key, 0) + 1
                examples.setdefault(key, []).append(f"{c['trade']} {c['forward']}x{c['tenor']}: rejected by "
                                                    f"{'QuantLib only' if q_error else 'InFine only'}")
            continue
        fx = [ql.as_fixed_rate_coupon(cf) for cf in s.fixedLeg()]
        on = [ql.as_overnight_indexed_coupon(cf) for cf in s.overnightLeg()]
        q = dict(start=ds(s.startDate()), end=ds(s.maturityDate()),
                 fixedPeriods=[[ds(x.accrualStartDate()), ds(x.accrualEndDate())] for x in fx],
                 fixedPay=[ds(x.date()) for x in fx],
                 onPeriods=[[ds(x.accrualStartDate()), ds(x.accrualEndDate())] for x in on],
                 onPay=[ds(x.date()) for x in on])
        q["maturity"] = max([q["end"]] + q["fixedPay"] + q["onPay"])
        yf = abs(sum(x.accrualPeriod() for x in fx) - r["fixedYf"])
        yf_max[key] = max(yf_max.get(key, 0.0), yf)
        diffs = [k for k in q if q[k] != r[k]]
        if diffs:
            bad[key] = bad.get(key, 0) + 1
            examples.setdefault(key, []).append(f"{c['trade']} {c['forward']}x{c['tenor']}: {','.join(diffs)}")
    for key in total:
        n, nb = total[key], bad.get(key, 0)
        note = ("start, accrual end, maturity (last payment date), both legs' accrual periods and payment dates; "
                f"QuantLib MakeOIS(settlementDays=2, paymentLag={PAYMENT_LAG[key]}), default end-of-month rule; "
                f"{n_errors.get(key, 0)} degenerate swaps rejected by both. "
                + ("; ".join(examples.get(key, [])[:3])))
        rec.add(ITEM, f"{key}: dates of {n} swaps (tenors 1D-50Y, forward starts, weekend trade dates)",
                f"{n - nb}/{n} OK", f"{n}/{n} OK", note, status=GAP if nb else IDENTICAL)
        rec.add(ITEM, f"{key}: fixed-leg accrual year fractions", f"max d={yf_max[key]:.2e}", "ql FixedRateCoupon.accrualPeriod", "",
                status=_tol(yf_max[key], 1e-15, 1e-12))

    # ------------------------------------------------------------------ generic schedules
    CAL = {"TARGET": ql.TARGET(), "SOFR": ql.UnitedStates(ql.UnitedStates.SOFR), "London": ql.UnitedKingdom(ql.UnitedKingdom.Settlement)}
    CONV = {"ModifiedFollowing": ql.ModifiedFollowing, "Following": ql.Following, "Preceding": ql.Preceding,
            "ModifiedPreceding": ql.ModifiedPreceding}
    FREQ = {"Annual": ql.Annual, "Semiannual": ql.Semiannual, "Quarterly": ql.Quarterly, "Bimonthly": ql.Bimonthly, "Monthly": ql.Monthly}
    n_bad = n_both_error = 0
    bad_examples = []
    for c, r in zip(inputs["schedules"], data["schedules"]):
        try:
            sch = ql.Schedule(qd(c["effective"]), qd(c["termination"]), ql.Period(FREQ[c["frequency"]]), CAL[c["calendar"]],
                              CONV[c["convention"]], CONV[c["convention"]],
                              ql.DateGeneration.Forward if c["forward"] else ql.DateGeneration.Backward, c["eom"])
            q = [ds(d) for d in sch.dates()]
            q_error = False
        except RuntimeError:
            q, q_error = [], True
        if q_error and r["error"]:
            n_both_error += 1
        elif q_error != r["error"] or q != r["dates"]:
            n_bad += 1
            bad_examples.append(f"{c['effective']}..{c['termination']} {c['frequency']} {c['calendar']} {c['convention']} "
                                f"{'fwd' if c['forward'] else 'bwd'} eom={c['eom']}: InFine {r['dates']} QuantLib {q}")
    n = len(inputs["schedules"])
    rec.add("OIS schedule", f"generic schedules around month ends ({n} random, TARGET/SOFR/London, 4 conventions, 5 frequencies, Backward/Forward, EOM)",
            f"{n - n_bad}/{n} OK", f"{n}/{n} OK",
            f"adjusted dates equal, or both reject ({n_both_error} cases); ql.Schedule(effective, termination, tenor, calendar, convention, "
            f"convention, rule, endOfMonth). " + "; ".join(bad_examples[:2]), status=GAP if n_bad else IDENTICAL)

    # ------------------------------------------------------------------ pricing on a given curve
    PRICE = "OIS pricing"
    agg = {}
    for c, r in zip(inputs["pricing"], data["pricing"]):
        val = qd(c["valuation"])
        inst.evaluationDate = val
        ql.IndexManager.instance().clearHistories()
        curve = ql.DiscountCurve([val + d for d in [0] + inputs["curve"]["days"]], [1.0] + inputs["curve"]["dfs"], A365)
        curve.enableExtrapolation()
        hdl = ql.YieldTermStructureHandle(curve)
        idx = _ql_index(c["index"], hdl)
        for dstr, rate in c["history"]:
            idx.addFixing(qd(dstr), rate)
        s = _make_ois(c, hdl)
        # same swap, spread-free, for the overnight-leg value of the par rate
        res = dict(parRate=(r["parRate"], s.fairRate()), npv=(r["npv"], s.NPV()), pv01=(r["pv01"], abs(s.fixedLegBPS())),
                   parSpread=(r["parSpread"], s.fairSpread()), overnightPv=(r["overnightPv"], abs(s.overnightLegNPV())),
                   fixedAnnuity=(r["fixedAnnuity"], abs(s.fixedLegBPS()) / 1e-4 / c["notional"]))
        kind = c["kind"] + (" lookback" if c["lookback"] else "")
        for k, (a, b) in res.items():
            rel = abs(a - b) / max(abs(b), 1e-300)
            ab = abs(a - b)
            key = (kind, k)
            m = agg.setdefault(key, [0.0, 0.0, 0, ""])
            m[0] = max(m[0], ab)
            m[1] = max(m[1], rel)
            m[2] += 1
            if ab >= m[0]:
                m[3] = c["id"]
    names = dict(parRate="par rate", npv="NPV (notional 1e7, fixed 3%, spread 5 bp)", pv01="fixed-leg PV01",
                 parSpread="par overnight spread", overnightPv="overnight-leg PV", fixedAnnuity="fixed-leg annuity")
    for (kind, k), (ab, rel, n, worst) in sorted(agg.items()):
        # rates/spreads: absolute 1e-12 (2e-14 observed floor of one daily forward, see OvernightIndexedCoupon); values: 1e-11 relative
        if k in ("parRate", "parSpread"):
            st = _tol(ab, 1e-12, 1e-9)
        else:
            st = _tol(rel, 1e-11, 1e-9)
        rec.add(PRICE, f"{kind}, {names[k]}: {n} swaps", f"max abs d={ab:.2e}, max rel d={rel:.2e}", f"ql OvernightIndexedSwap, DiscountingSwapEngine",
                f"worst case: {worst}. Curve: ql.DiscountCurve (log-linear on discount factors, Actual365Fixed) through "
                f"{len(CURVE_DAYS)} pillars to 60Y, evaluation date = curve reference date.", status=st)

    # ------------------------------------------------------------------ bootstrap
    BOOT = "OIS bootstrap"
    CURVES = {"LogLinearDiscount": ql.PiecewiseLogLinearDiscount, "LinearZero": ql.PiecewiseLinearZero}
    for c, r in zip(inputs["bootstrap"], data["bootstrap"]):
        trade = qd(c["trade"])
        inst.evaluationDate = trade
        name, interp = c["index"], c["interp"]
        cal = _ql_index(name).fixingCalendar()
        helpers = []
        for q in c["quotes"]:
            qh = ql.QuoteHandle(ql.SimpleQuote(q["rate"]))
            if q["kind"] == "deposit":
                helpers.append(ql.DepositRateHelper(qh, ql.Period(q["tenor"]), 0, cal, ql.Following, False, ql.Actual360()))
            else:
                helpers.append(ql.OISRateHelper(SETTLEMENT_DAYS, ql.Period(q["tenor"]), qh, _ql_index(name),
                                                ql.YieldTermStructureHandle(), False, PAYMENT_LAG[name]))
        curve = CURVES[interp](trade, helpers, A365)
        curve.enableExtrapolation()
        hdl = ql.YieldTermStructureHandle(curve)
        label = f"{name} {interp}, {len(c['quotes'])} quotes"
        qpill = [ds(d) for d in curve.dates()[1:]]
        same = r["pillars"] == qpill
        rec.add(BOOT, f"{label}: pillar dates", f"{len(r['pillars'])} pillars" if same else " ".join(r["pillars"]),
                f"{len(qpill)} pillars" if same else " ".join(qpill),
                "QuantLib pillar = Pillar::LastRelevantDate (last payment date); InFine pillar = OisSwap.MaturityDate", status=GAP if not same else IDENTICAL)
        md = max(abs(curve.discount(qd(d)) - v) / v for d, v in zip(r["pillars"], r["pillarDf"]))
        rec.add(BOOT, f"{label}: DF at pillars", f"max rel d={md:.2e}", "", "", status=_tol(md, 1e-11, 1e-9))
        mdf = max(abs(curve.discount(qd(g["date"])) - g["df"]) / g["df"] for g in r["grid"])
        mz = max(abs(curve.zeroRate(qd(g["date"]), A365, ql.Continuous).rate() - g["z"]) for g in r["grid"])
        rec.add(BOOT, f"{label}: DF between pillars (monthly grid)", f"max rel d={mdf:.2e}", "", f"{len(r['grid'])} dates", status=_tol(mdf, 1e-11, 1e-9))
        rec.add(BOOT, f"{label}: continuous zero rate on the grid", f"max d={mz:.2e}", "", "", status=_tol(mz, 1e-12, 1e-9))
        qerr = max(abs(hh.quoteError()) for hh in helpers)
        rec.add(BOOT, f"{label}: repricing error (max |implied - quote|)", f"InFine {r['maxErr']:.2e}", f"QuantLib {qerr:.2e}",
                "bound 1e-12 for InFine (Brent tolerance 1e-14); 1e-11 for QuantLib, whose default bootstrap accuracy is 1e-12 on the pillar "
                "value", status=IDENTICAL if r["maxErr"] <= 1e-12 and qerr <= 1e-11 else GAP)
        # swaps priced on each library's own curve
        idx = _ql_index(name, hdl)
        worst_par = worst_npv = worst_pv01 = 0.0
        for o, offc in zip(r["off"], c["offSwaps"]):
            pc = dict(index=name, kind="forward", tenor=offc["tenor"], forward=offc["forward"], notional=1e6, spread=0.0, fixed=0.03,
                      payer=True, lookback=0, shift=False)
            s = _make_ois(pc, hdl)
            worst_par = max(worst_par, abs(s.fairRate() - o["par"]))
            worst_npv = max(worst_npv, abs(s.NPV() - o["npv"]) / 1e6)
            worst_pv01 = max(worst_pv01, abs(abs(s.fixedLegBPS()) - o["pv01"]) / 1e6)
        rec.add(BOOT, f"{label}: par rate of {len(r['off'])} off-pillar / forward-starting OIS on the curve", f"max d={worst_par:.2e}", "", "",
                status=_tol(worst_par, 1e-11, 1e-9))
        rec.add(BOOT, f"{label}: NPV per unit notional of the same swaps (3% fixed)", f"max d={worst_npv:.2e}", "", "",
                status=_tol(worst_npv, 1e-11, 1e-9))
        rec.add(BOOT, f"{label}: PV01 per unit notional of the same swaps", f"max d={worst_pv01:.2e}", "", "",
                status=_tol(worst_pv01, 1e-14, 1e-11))
