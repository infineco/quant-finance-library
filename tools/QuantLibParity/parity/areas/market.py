"""Market vs QuantLib: calendars, business days, day counters, schedules, rate compounding, flat curve and instruments on it,
bonds, bootstrap and interpolators. Aggregate rows ("N/M OK") are forced to identical / gap; numeric rows are classified by
tolerance. Documented conventions are declared in allowlist.json, not here."""
import collections

import QuantLib as ql

from ..core import GAP, IDENTICAL, CLOSE

NAME = "market"


def qd(s):
    y, m, d = map(int, s.split("-"))
    return ql.Date(d, m, y)


def ds(d):
    return f"{d.year():04d}-{d.month():02d}-{d.dayOfMonth():02d}"


def run(h, rec):
    data = h.run(NAME)

    TARGET = ql.TARGET()
    NYSE = ql.UnitedStates(ql.UnitedStates.NYSE)
    UK_SET = ql.UnitedKingdom(ql.UnitedKingdom.Settlement)
    CAL = {"TARGET": TARGET, "NYSE": NYSE, "London": UK_SET, "WeekendsOnly": ql.WeekendsOnly(),
           "US GovernmentBond": ql.UnitedStates(ql.UnitedStates.GovernmentBond),
           "US SOFR": ql.UnitedStates(ql.UnitedStates.SOFR),
           "TARGET+London": ql.JointCalendar(TARGET, UK_SET), "TARGET+NYSE": ql.JointCalendar(TARGET, NYSE)}
    CONV = {"Unadjusted": ql.Unadjusted, "Following": ql.Following, "ModifiedFollowing": ql.ModifiedFollowing,
            "Preceding": ql.Preceding, "ModifiedPreceding": ql.ModifiedPreceding}

    def ql_holidays(cal, a, b):
        out = []
        d = qd(a)
        end = qd(b)
        while d <= end:
            if d.weekday() not in (ql.Saturday, ql.Sunday) and cal.isHoliday(d):
                out.append(ds(d))
            d += 1
        return out

    def summarize(dates, maxn=12):
        if len(dates) <= maxn:
            return ", ".join(dates)
        return ", ".join(dates[:maxn]) + f", ... (+{len(dates) - maxn})"

    def ok_status(bad):
        return GAP if bad else IDENTICAL

    # ------------------------------------------------------------------ calendars
    cal_notes = {
        "TARGET": "",
        "NYSE": "",
        "London": "QuantLib UnitedKingdom(Settlement)",
        "WeekendsOnly": "",
        "US GovernmentBond": "QuantLib UnitedStates(GovernmentBond)",
        "US SOFR": "QuantLib UnitedStates(SOFR): every Good Friday closed (GovernmentBond keeps the first-Friday-of-April ones open)",
        "TARGET+London": "QuantLib JointCalendar(TARGET, UK Settlement, JoinHolidays)",
        "TARGET+NYSE": "QuantLib JointCalendar(TARGET, UnitedStates.NYSE)",
    }
    for name, inf in data["holidays"].items():
        for lo, hi, label in (("1990-01-01", "1999-12-31", "1990-1999"), ("2000-01-01", "2060-12-31", "2000-2060")):
            a = [d for d in inf if lo <= d <= hi]
            b = ql_holidays(CAL[name], lo, hi)
            only_inf = sorted(set(a) - set(b))
            only_ql = sorted(set(b) - set(a))
            note = cal_notes[name]
            if only_inf or only_ql:
                note += f" | only InFine: {summarize(only_inf)} | only QuantLib: {summarize(only_ql)}"
            rec.add("Calendar", f"{name} weekday holidays {label}", len(a), len(b), note.strip(" |"),
                    status=ok_status(only_inf or only_ql))

    # ------------------------------------------------------------------ adjust / advance / business days between
    def mismatches(rows, fn, keyfmt):
        bad = []
        for r in rows:
            q = fn(r)
            if q != r["res"]:
                bad.append((keyfmt(r), r["res"], q))
        return bad

    def by_cal_of(rows, key="cal"):
        out = collections.defaultdict(list)
        for r in rows:
            out[r[key]].append(r)
        return out

    for cal, rows in by_cal_of(data["adjust"]).items():
        bad = mismatches(rows, lambda r: ds(CAL[cal].adjust(qd(r["date"]), CONV[r["conv"]])),
                         lambda r: f"{r['date']} {r['conv']}")
        rec.add("Business days", f"Adjust (5 conventions) {cal}", f"{len(rows) - len(bad)}/{len(rows)} OK", f"{len(rows)}/{len(rows)}",
                "dates 2019-12..2027-01" + (f" | e.g. {bad[:4]}" if bad else ""), status=ok_status(bad))

    for cal, rows in by_cal_of(data["advance"]).items():
        bad = mismatches(rows, lambda r: ds(CAL[cal].advance(qd(r["date"]), r["n"], ql.Days)),
                         lambda r: f"{r['date']} {r['n']}bd")
        rec.add("Business days", f"Advance n business days (n=-10..22) {cal}", f"{len(rows) - len(bad)}/{len(rows)} OK",
                f"{len(rows)}/{len(rows)}", "" if not bad else f"e.g. {bad[:4]}", status=ok_status(bad))

    for cal, rows in by_cal_of(data["bdb"]).items():
        bad = mismatches(rows, lambda r: CAL[cal].businessDaysBetween(qd(r["from"]), qd(r["to"]), True, False),
                         lambda r: f"{r['from']}->{r['to']}")
        rec.add("Business days", f"BusinessDaysBetween {cal}", f"{len(rows) - len(bad)}/{len(rows)} OK", f"{len(rows)}/{len(rows)}",
                "interval [from, to) of 400 days" + (f" | e.g. {bad[:3]}" if bad else ""), status=ok_status(bad))

    # Period advance, split by scope
    scopes = (("M/W/Y without EOM", lambda r: not r["tenor"].endswith("D") and not r["eom"]),
              ("M/Y with EOM", lambda r: not r["tenor"].endswith("D") and r["eom"]),
              ("day tenors (1D,10D)", lambda r: r["tenor"].endswith("D")))
    for cal in ("TARGET", "NYSE", "London"):
        rows = [r for r in data["periodAdvance"] if r["cal"] == cal]
        for scope, filt in scopes:
            sub = [r for r in rows if filt(r)]
            bad = []
            for r in sub:
                q = ds(CAL[cal].advance(qd(r["date"]), ql.Period(r["tenor"]), CONV[r["conv"]], r["eom"]))
                if q != r["res"]:
                    bad.append(f"{r['date']}+{r['tenor']} {r['conv']}: InFine {r['res']} / QuantLib {q}")
            rec.add("Business days", f"Period advance {scope} {cal}", f"{len(sub) - len(bad)}/{len(sub)} OK",
                    f"{len(sub)}/{len(sub)}", f"e.g. {bad[:2]}" if bad else "", status=ok_status(bad))

    # IMM
    bad = []
    for r in data["imm"]:
        d = qd(r["date"])
        n = ds(ql.IMM.nextDate(d, True))
        i = ql.IMM.isIMMdate(d, True)
        if n != r["next"] or i != r["isImm"]:
            bad.append((r["date"], r["next"], n, r["isImm"], i))
    rec.add("Dates", "IMM next date / isIMM (2020-2030, every day)", f"{len(data['imm']) - len(bad)}/{len(data['imm'])} OK",
            f"{len(data['imm'])}/{len(data['imm'])}", f"e.g. {bad[:3]}" if bad else "", status=ok_status(bad))

    # ------------------------------------------------------------------ day counters
    DC = {
        "Actual360": ql.Actual360(), "Actual365Fixed": ql.Actual365Fixed(), "Actual36525": ql.Actual36525(),
        "Thirty360BondBasis": ql.Thirty360(ql.Thirty360.BondBasis), "Thirty360E": ql.Thirty360(ql.Thirty360.European),
        "Thirty360EIsda": ql.Thirty360(ql.Thirty360.ISDA), "ActualActualIsda": ql.ActualActual(ql.ActualActual.ISDA),
        "ActualActualAfb": ql.ActualActual(ql.ActualActual.AFB),
        "Business252_TARGET": ql.Business252(TARGET), "Business252_NYSE": ql.Business252(NYSE),
    }
    for name, rows in by_cal_of(data["daycount"], "dc").items():
        maxd, nbad, ex, daysbad = 0.0, 0, [], 0
        for r in rows:
            d1, d2 = qd(r["d1"]), qd(r["d2"])
            if name == "Thirty360EIsda_term":
                q = ql.Thirty360(ql.Thirty360.ISDA, d2).yearFraction(d1, d2)
            else:
                q = DC[name].yearFraction(d1, d2)
                if DC[name].dayCount(d1, d2) != r["days"]:
                    daysbad += 1
            diff = abs(q - r["yf"])
            if diff > 1e-14:
                nbad += 1
                if len(ex) < 4:
                    ex.append(f"{r['d1']}->{r['d2']}: InFine {r['yf']:.12f} / QuantLib {q:.12f}")
            maxd = max(maxd, diff)
        note = f"{len(rows)} pairs (month ends / February / leap years + random 1995-2067)"
        if nbad:
            note += f"; {nbad} pairs differ (max |dyf| = {maxd:.3e}); e.g. {ex[:3]}"
        if daysbad:
            note += f"; dayCount differs on {daysbad} pairs"
        rec.add("Day counter", name, f"max|d|={maxd:.2e}", f"{len(rows) - nbad}/{len(rows)} identical", note,
                status=ok_status(nbad or daysbad))

    # ICMA with reference periods
    kinds = {0: "inside the reference period", 1: "long front stub (start < refStart)", 2: "long back stub (end > refEnd)"}
    icma = ql.ActualActual(ql.ActualActual.ISMA)
    for k, rows in sorted(by_cal_of(data["icma"], "kind").items()):
        maxd, nbad, ex = 0.0, 0, []
        for r in rows:
            q = icma.yearFraction(qd(r["d1"]), qd(r["d2"]), qd(r["rs"]), qd(r["re"]))
            diff = abs(q - r["yf"])
            if diff > 1e-14:
                nbad += 1
                if len(ex) < 4:
                    ex.append(f"{r['freq']} {r['d1']}->{r['d2']} ref {r['rs']}..{r['re']}: InFine {r['yf']:.10f} / QuantLib {q:.10f}")
            maxd = max(maxd, diff)
        rec.add("Day counter", f"ActualActual ICMA {kinds[int(k)]}", f"max|d|={maxd:.2e}", f"{len(rows) - nbad}/{len(rows)} identical",
                f"{len(rows)} cases, 4 frequencies, explicit reference period" + (f"; {nbad} differ; e.g. {ex[:2]}" if nbad else ""),
                status=ok_status(nbad))

    # ------------------------------------------------------------------ schedules
    RULE = {"Backward": ql.DateGeneration.Backward, "Forward": ql.DateGeneration.Forward, "Zero": ql.DateGeneration.Zero,
            "ThirdWednesday": ql.DateGeneration.ThirdWednesday}
    for c in data["schedules"]:
        res = c["res"]
        if c["stub"] == "Long":
            rec.add("Schedule", c["id"], " ".join(res["adjusted"]), "n/a",
                    "QuantLib has no 'long stub' rule (no LongFront/LongBack): not directly comparable "
                    "(QuantLib equivalent = pass firstDate/nextToLastDate)", status=GAP)
            continue
        try:
            s = ql.Schedule(qd(c["eff"]), qd(c["term"]), ql.Period(c["tenor"]), CAL[c["cal"]], CONV[c["conv"]],
                            CONV[c["termConv"]], RULE[c["rule"]], c["eom"],
                            qd(c["first"]) if c["first"] else ql.Date(), qd(c["ntl"]) if c["ntl"] else ql.Date())
            qdates = [ds(d) for d in s.dates()]
            qreg = [s.isRegular(i) for i in range(1, len(qdates))] if c["rule"] != "Zero" else None
        except Exception as e:  # QuantLib rejects some inputs: record, do not abort
            qdates, qreg = [f"error: {e}"], None
        inf = res.get("adjusted", [res.get("error")])
        same = inf == qdates
        regsame = qreg is None or qreg == res.get("regular")
        note = ""
        if not same:
            diffs = [(i, a, b) for i, (a, b) in enumerate(zip(inf, qdates)) if a != b]
            note = f"InFine {len(inf)} dates / QuantLib {len(qdates)}; differences (idx, InFine, QuantLib): {diffs[:5]}"
            if len(inf) != len(qdates):
                note += f" | InFine={inf} | QuantLib={qdates}"
        if same and not regsame:
            note = f"identical dates but isRegular differs: InFine {res.get('regular')} / QuantLib {qreg}"
        rec.add("Schedule", c["id"], f"{len(inf)} dates", f"{len(qdates)} dates", note,
                status=IDENTICAL if same and regsame else GAP)

    # ------------------------------------------------------------------ compounding
    QC = {"Continuous": (ql.Continuous, ql.Annual), "Annual": (ql.Compounded, ql.Annual), "Simple": (ql.Simple, ql.Annual)}
    maxd = collections.defaultdict(float)
    for r in data["compounding"]:
        comp, freq = QC[r["comp"]]
        ir = ql.InterestRate(r["r"], ql.Actual365Fixed(), comp, freq)
        df = ir.discountFactor(r["t"])
        imp = ql.InterestRate.impliedRate(1.0 / r["dfBumped"], ql.Actual365Fixed(), comp, freq, r["t"]).rate()
        maxd[r["comp"] + " DF"] = max(maxd[r["comp"] + " DF"], abs(df - r["df"]) / df)
        maxd[r["comp"] + " implied"] = max(maxd[r["comp"] + " implied"], abs(imp - r["implied"]))

    def tol_status(v, ident=1e-13, close=1e-9):
        return IDENTICAL if v < ident else (CLOSE if v < close else GAP)

    for k, v in maxd.items():
        rec.add("Rate compounding", k, f"max d={v:.2e}", "ql.InterestRate", "16 cases (r from -0.5% to 12%, t from 0.25 to 30)",
                status=tol_status(v))

    # ------------------------------------------------------------------ flat curve + instruments
    EVAL = ql.Date(17, 3, 2025)
    ql.Settings.instance().evaluationDate = EVAL
    A365 = ql.Actual365Fixed()
    flat = ql.FlatForward(EVAL, 0.03, A365, ql.Continuous)
    flatA = ql.FlatForward(EVAL, 0.03, A365, ql.Compounded, ql.Annual)
    fh = ql.YieldTermStructureHandle(flat)
    ins = data["instruments"]

    mx = collections.defaultdict(float)
    for r in ins["flat_df"]:
        d = qd(r["date"])
        mx["DF (continuous)"] = max(mx["DF (continuous)"], abs(flat.discount(d) - r["df"]) / r["df"])
        mx["DF (annual compounded rate)"] = max(mx["DF (annual compounded rate)"], abs(flatA.discount(d) - r["dfA"]) / r["dfA"])
        mx["annual zero rate"] = max(mx["annual zero rate"], abs(flat.zeroRate(d, A365, ql.Compounded, ql.Annual).rate() - r["zAnnual"]))
        mx["simple zero rate"] = max(mx["simple zero rate"], abs(flat.zeroRate(d, A365, ql.Simple, ql.Annual).rate() - r["zSimple"]))
        mx["6M simple forward Act/360"] = max(
            mx["6M simple forward Act/360"],
            abs(flat.forwardRate(d, d + ql.Period(6, ql.Months), ql.Actual360(), ql.Simple).rate() - r["fwd6m"]))
    for k, v in mx.items():
        rec.add("FlatForward curve", k, f"max d={v:.2e}", "ql.FlatForward", "40 dates up to 30 years, Act/365F", status=tol_status(v))

    def ibor(tenor, fixing_days, hdl=None):
        return ql.IborIndex(f"X{tenor}", ql.Period(tenor), fixing_days, ql.EURCurrency(), TARGET, ql.ModifiedFollowing, False,
                            ql.Actual360(), hdl if hdl is not None else ql.YieldTermStructureHandle())

    INSTR = "Instruments (flat 3% curve)"
    i3 = ibor("3M", 2, fh)
    dep = ins["deposit3M"]
    rec.add(INSTR, "3M deposit: implied rate", dep["rate"], i3.fixing(EVAL),
            f"spot {dep['start']} -> {dep['end']}; QuantLib IborIndex(3M, 2d, TARGET, MF).fixing "
            f"(QuantLib: {ds(i3.valueDate(EVAL))} -> {ds(i3.maturityDate(i3.valueDate(EVAL)))})")
    i6 = ibor("6M", 2, fh)
    fra = ins["fra6x12"]
    fix = TARGET.advance(qd(fra["start"]), -2, ql.Days)
    rec.add(INSTR, "6x12 FRA: implied rate", fra["rate"], i6.fixing(fix),
            f"{fra['start']} -> {fra['end']}; QuantLib maturity {ds(i6.maturityDate(qd(fra['start'])))}")

    T360 = ql.Thirty360(ql.Thirty360.BondBasis)

    def make_swap(tenor, idx, hdl, rate=0.03):
        return ql.MakeVanillaSwap(ql.Period(tenor), idx, rate, ql.Period(0, ql.Days), nominal=1_000_000,
                                  fixedLegTenor=ql.Period(1, ql.Years), fixedLegDayCount=T360,
                                  fixedLegConvention=ql.ModifiedFollowing,
                                  fixedLegTerminationDateConvention=ql.ModifiedFollowing,
                                  floatingLegDayCount=ql.Actual360(), swapType=ql.Swap.Payer,
                                  pricingEngine=ql.DiscountingSwapEngine(hdl))

    for s in ins["swaps_flat"]:
        sw = make_swap(s["tenor"], i6, fh)
        rec.add(INSTR, f"EUR {s['tenor']} payer swap 3%: NPV (notional 1M)", s["npv"], sw.NPV(),
                "annual fixed 30/360 BB, 6M floating Act/360, TARGET MF")
        rec.add(INSTR, f"EUR {s['tenor']} swap: par rate", s["par"], sw.fairRate())
        rec.add(INSTR, f"EUR {s['tenor']} swap: fixed annuity", s["annuity"], abs(sw.fixedLegBPS()) / 1e-4 / 1_000_000)
        rec.add(INSTR, f"EUR {s['tenor']} swap: par spread", s["parSpread"], sw.fairSpread())

    DCB = {"ActActICMA": lambda: ql.ActualActual(ql.ActualActual.ISMA), "30360BB": lambda: T360,
           "Act365F": lambda: ql.Actual365Fixed()}
    FREQ = {"Annual": ql.Annual, "Semiannual": ql.Semiannual, "Quarterly": ql.Quarterly}
    BOND = "Fixed-rate bond"
    for b in ins["bonds"]:
        freq = FREQ[b["freq"]]
        sch = ql.Schedule(qd(b["issue"]), qd(b["mat"]), ql.Period(freq), TARGET, ql.Unadjusted, ql.Unadjusted,
                          ql.DateGeneration.Backward, False)
        dc = DCB[b["dc"]]()
        bond = ql.FixedRateBond(2, 100.0, sch, [b["cpn"]], dc, CONV[b["payConv"]], 100.0, qd(b["issue"]))
        bond.setPricingEngine(ql.DiscountingBondEngine(fh))
        st = qd(b["settle"])
        y = b["y"]
        tag = f"{b['id']}"

        def add(item, inf, q, note=""):
            rec.add(BOND, f"{tag}: {item}", inf, q, note)

        qflows = [(ds(cf.date()), cf.amount()) for cf in bond.cashflows()]
        iflows = [(f["date"], f["amount"]) for f in b["flows"]]
        same_dates = [a[0] for a in qflows] == [a[0] for a in iflows]
        maxamt = max(abs(a[1] - c[1]) for a, c in zip(qflows, iflows)) if len(qflows) == len(iflows) else float("nan")
        rec.add(BOND, f"{tag}: cash flows (dates + amounts)", f"{len(iflows)} flows", f"{len(qflows)} flows",
                f"identical dates={same_dates}, max |d amount|={maxamt:.2e}",
                status=IDENTICAL if same_dates and maxamt < 1e-12 else GAP)
        add("clean price on curve", b["cleanCurve"], bond.cleanPrice())
        add("dirty price on curve", b["dirtyCurve"], bond.dirtyPrice())
        add("NPV on curve", b["npv"], bond.NPV())
        add("accrued interest (curve settlement)", b["accruedCurve"], bond.accruedAmount())
        add("accrued interest (given date)", b["accrued"], bond.accruedAmount(st))
        add("clean price from yield (compounded at coupon frequency)", b["clean"], bond.cleanPrice(y, dc, ql.Compounded, freq, st))
        add("clean price from yield (annual)", b["cleanAnnual"], bond.cleanPrice(y, dc, ql.Compounded, ql.Annual, st))
        add("clean price from yield (continuous)", b["cleanCont"], bond.cleanPrice(y, dc, ql.Continuous, ql.Annual, st))
        qy = bond.bondYield(ql.BondPrice(b["clean"] - 1.0, ql.BondPrice.Clean), dc, ql.Compounded, freq, st, 1e-14, 1000)
        add("yield from clean price", b["yieldFromCleanMinus1"], qy)
        ir = ql.InterestRate(y, dc, ql.Compounded, freq)
        add("modified duration", b["modDur"], ql.BondFunctions.duration(bond, ir, ql.Duration.Modified, st))
        add("Macaulay duration", b["macDur"], ql.BondFunctions.duration(bond, ir, ql.Duration.Macaulay, st))
        add("convexity", b["convexity"], ql.BondFunctions.convexity(bond, ir, st))
        irc = ql.InterestRate(y, dc, ql.Continuous, freq)
        add("modified duration (continuous)", b["modDurCont"], ql.BondFunctions.duration(bond, irc, ql.Duration.Modified, st))
        try:
            zs = ql.BondFunctions.zSpread(bond, ql.BondPrice(b["cleanCurve"] - 2.0, ql.BondPrice.Clean), flat, A365,
                                          ql.Continuous, ql.Annual, ql.Date(), 1e-14, 1000)
        except Exception:  # older bindings take a plain price
            zs = ql.BondFunctions.zSpread(bond, b["cleanCurve"] - 2.0, flat, A365, ql.Continuous, ql.Annual, ql.Date(), 1e-14, 1000)
        add("z-spread (curve clean price - 2)", b["zspread"], zs)

    z = ins["zcb"]
    zcb = ql.ZeroCouponBond(2, TARGET, 100.0, ql.Date(15, 8, 2032), ql.Following, 100.0, ql.Date(15, 8, 2022))
    zcb.setPricingEngine(ql.DiscountingBondEngine(fh))
    zst = qd(z["settle"])
    AAI = ql.ActualActual(ql.ActualActual.ISDA)
    ZC = "Zero-coupon bond"
    rec.add(ZC, "price on curve", z["price"], zcb.cleanPrice())
    rec.add(ZC, "price from 3% annual yield", z["pyA"], zcb.cleanPrice(0.03, AAI, ql.Compounded, ql.Annual, zst))
    rec.add(ZC, "price from 3% continuous yield", z["pyC"], zcb.cleanPrice(0.03, AAI, ql.Continuous, ql.Annual, zst))
    rec.add(ZC, "price from 3% semi-annual yield", z["pyP"], zcb.cleanPrice(0.03, AAI, ql.Compounded, ql.Semiannual, zst))
    rec.add(ZC, "yield from price 80", z["yfp"],
            zcb.bondYield(ql.BondPrice(80.0, ql.BondPrice.Clean), AAI, ql.Compounded, ql.Annual, zst, 1e-14, 1000))

    f = ins["frn"]
    i3_0 = ibor("3M", 0, fh)
    frn_sch = ql.Schedule(ql.Date(20, 11, 2024), ql.Date(20, 11, 2029), ql.Period(ql.Quarterly), TARGET, ql.ModifiedFollowing,
                          ql.ModifiedFollowing, ql.DateGeneration.Backward, False)
    for d in (ql.Date(20, 11, 2024), frn_sch.dates()[1]):
        i3_0.addFixing(d, 0.025, True)
    frn = ql.FloatingRateBond(2, 100.0, frn_sch, i3_0, ql.Actual360(), ql.ModifiedFollowing, 0, [1.0], [0.001], [], [], False,
                              100.0, ql.Date(20, 11, 2024))
    frn.setPricingEngine(ql.DiscountingBondEngine(fh))
    rec.add("FRN", "dirty price", f["dirty"], frn.dirtyPrice(), "3M Act/360 index, current fixing 2.5% + 10bp, fixingDays=0 on the QuantLib side")
    rec.add("FRN", "clean price", f["clean"], frn.cleanPrice())
    rec.add("FRN", "accrued interest", f["accrued"], frn.accruedAmount(qd(f["settle"])))
    qc = [cf for cf in frn.cashflows() if ql.as_floating_rate_coupon(cf) is not None]
    maxr = max(abs(ql.as_floating_rate_coupon(c).rate() - ic["rate"]) for c, ic in zip(qc, f["coupons"]))
    rec.add("FRN", "projected coupon rates (20 coupons)", f"max d={maxr:.2e}", f"{len(qc)} coupons", "",
            status=tol_status(maxr, 1e-12, 1e-9))

    # ------------------------------------------------------------------ bootstrap
    quotes = {"D1M": 0.0255, "D3M": 0.0262, "D6M": 0.0270, "F6x12": 0.0268, "F12x18": 0.0261,
              "S2Y": 0.0259, "S3Y": 0.0262, "S5Y": 0.0270, "S7Y": 0.0280, "S10Y": 0.0292, "S15Y": 0.0305, "S20Y": 0.0309,
              "S30Y": 0.0300}
    i6_boot = ibor("6M", 2)
    helpers = []
    for k, q in quotes.items():
        qh = ql.QuoteHandle(ql.SimpleQuote(q))
        if k[0] == "D":
            helpers.append(ql.DepositRateHelper(qh, ql.Period(k[1:]), 2, TARGET, ql.ModifiedFollowing, False, ql.Actual360()))
        elif k[0] == "F":
            a, b2 = map(int, k[1:].split("x"))
            helpers.append(ql.FraRateHelper(qh, a, b2, 2, TARGET, ql.ModifiedFollowing, False, ql.Actual360()))
        else:
            helpers.append(ql.SwapRateHelper(qh, ql.Period(k[1:]), TARGET, ql.Annual, ql.ModifiedFollowing, T360, i6_boot))
    CURVES = {"LogLinearDiscount": ql.PiecewiseLogLinearDiscount, "LinearZero": ql.PiecewiseLinearZero,
              "MonotoneCubicZero": ql.PiecewiseMonotonicParabolicCubicZero}
    BOOT = "Curve bootstrap"
    for name, ctor in CURVES.items():
        inf = data["bootstrap"][name]
        c = ctor(EVAL, helpers, A365)
        c.enableExtrapolation()
        hdl = ql.YieldTermStructureHandle(c)
        qpill = [ds(d) for d in c.dates()[1:]]
        same = inf["pillars"] == qpill
        rec.add(BOOT, f"{name}: pillar dates", f"{len(qpill)} pillars" if same else " ".join(inf["pillars"]),
                f"{len(qpill)} pillars" if same else " ".join(qpill), "", status=ok_status(not same))
        md = max(abs(c.discount(qd(d)) - v) / v for d, v in zip(inf["pillars"], inf["pillarDf"]))

        def stat(v, ident=1e-10, close=1e-7):
            return IDENTICAL if v <= ident else (CLOSE if v <= close else GAP)

        rec.add(BOOT, f"{name}: DF at pillars", f"max rel d={md:.2e}", "", "", status=stat(md))
        mz = max(abs(c.zeroRate(qd(g["date"]), A365, ql.Continuous).rate() - g["z"]) for g in inf["grid"])
        mdf = max(abs(c.discount(qd(g["date"])) - g["df"]) / g["df"] for g in inf["grid"])
        mf = 0.0
        last = qd(inf["pillars"][-1])
        for g in inf["grid"]:
            d = qd(g["date"])
            e = d + ql.Period(6, ql.Months)
            if e > last:
                e = d + 1
            mf = max(mf, abs(c.forwardRate(d, e, ql.Actual360(), ql.Simple).rate() - g["fwd6m"]))
        rec.add(BOOT, f"{name}: DF on monthly grid", f"max rel d={mdf:.2e}", "", f"{len(inf['grid'])} dates", status=stat(mdf))
        rec.add(BOOT, f"{name}: continuous zero rate on grid", f"max d={mz:.2e}", "", "", status=stat(mz))
        rec.add(BOOT, f"{name}: 6M forward on grid", f"max d={mf:.2e}", "", "", status=stat(mf, 1e-10, 1e-7))
        i6c = ibor("6M", 2, hdl)
        for s in inf["offSwaps"]:
            sw = make_swap(s["tenor"], i6c, hdl)
            rec.add(BOOT, f"{name}: {s['tenor']} swap off pillars, par rate", s["par"], sw.fairRate())
            rec.add(BOOT, f"{name}: {s['tenor']} payer swap 3%, NPV", s["npv"], sw.NPV())

    # ------------------------------------------------------------------ interpolators
    for name, d in data["interp"].items():
        xs, ys = d["xs"], d["ys"]
        lin = ql.LinearInterpolation(xs, ys)
        cub = ql.MonotonicParabolic(ql.Array(xs), ql.Array(ys))
        ml = max(abs(lin(x, True) - v) for x, v in zip(d["probe"], d["linear"]))
        mc = max(abs(cub(x, True) - v) for x, v in zip(d["probe"], d["cubic"]))
        mcd = max(abs(cub.derivative(x, True) - v) for x, v in zip(d["probe"], d["cubicD"])) if hasattr(cub, "derivative") else 0.0
        rec.add("Interpolation", f"Linear ({name})", f"max d={ml:.2e}", "ql.LinearInterpolation", "",
                status=IDENTICAL if ml < 1e-15 else GAP)
        rec.add("Interpolation", f"Monotone cubic Bessel+Hyman ({name})", f"max d={mc:.2e} (derivative {mcd:.2e})",
                "ql.MonotonicParabolic", "", status=IDENTICAL if mc < 1e-14 and mcd < 1e-12 else GAP)

    # ------------------------------------------------------------------ ICMA coupons on irregular schedules
    # Per-coupon amounts of a 4% Act/Act ICMA bond on schedules with an interior stub or an ambiguous first period.
    for c in data["icmaBonds"]:
        s = ql.Schedule(qd(c["eff"]), qd(c["term"]), ql.Period(c["months"], ql.Months),
                        CAL[c["cal"]], ql.Unadjusted, ql.Unadjusted, RULE[c["rule"]], False,
                        qd(c["first"]) if c["first"] else ql.Date(), qd(c["ntl"]) if c["ntl"] else ql.Date())
        b = ql.FixedRateBond(0, 100.0, s, [0.04], ql.ActualActual(ql.ActualActual.ISMA), ql.Unadjusted)
        qcp = [ql.as_fixed_rate_coupon(cf) for cf in b.cashflows() if ql.as_fixed_rate_coupon(cf) is not None]
        icp = c["coupons"]
        label = f"Act/Act ICMA coupons, {c['id']}"
        if len(qcp) != len(icp):
            rec.add("Fixed-rate bond", label, f"{len(icp)} coupons", f"{len(qcp)} coupons", "", status=GAP)
            continue
        worst = max(range(len(icp)), key=lambda i: abs(icp[i]["amount"] - qcp[i].amount()))
        note = (f"worst of {len(icp)} coupons: {icp[worst]['start']} -> {icp[worst]['end']}; InFine year fraction "
                f"{icp[worst]['yf']:.6f}, QuantLib {qcp[worst].accrualPeriod():.6f} "
                f"(reference period {ds(qcp[worst].referencePeriodStart())}..{ds(qcp[worst].referencePeriodEnd())})")
        rec.add("Fixed-rate bond", label, icp[worst]["amount"], qcp[worst].amount(), note)
