"""Compounded overnight coupons vs QuantLib 1.44 ``OvernightIndexedCoupon`` (through ``ql.OvernightLeg``), for EUR (``ql.Estr``)
and SOFR (``ql.Sofr``): lookback, lockout, observation shift, spread, past and forecast fixings, accrual dates on and off the
business-day grid. Inputs are generated here from a fixed seed (nothing is committed).

Conventions of the comparison: nominal 1e6, Actual/360, spread added to the compounded rate (``compoundSpreadDaily`` False),
forecast curve ``ql.DiscountCurve`` (log-linear on discount factors, Actual365Fixed) = ``InterpolatedDiscountCurve`` with
``CurveInterpolation.LogLinearDiscount``; fixing history: every business day of the index calendar from 30 business days before
the start up to the day before the valuation date (and the valuation date itself for every second case).
``lookbackDays`` is always passed to QuantLib explicitly (0 when there is none), except in the "lookback unset" rows: with
the argument left to its default (null), observation shift on accrual dates that are not business days gives a different,
overstated rate (see allowlist.json).
"""
import math
import random

import QuantLib as ql

from ..core import GAP, IDENTICAL

NAME = "overnight"
SEED = 20261208
N_RANDOM = 120
PILLAR_DAYS = [7, 30, 91, 182, 365, 730, 1095, 1826, 2557, 3652, 5000]


def iso(d):
    return f"{d.year():04d}-{d.month():02d}-{d.dayOfMonth():02d}"


def parse(s):
    return ql.Date(int(s[8:]), int(s[5:7]), int(s[:4]))


def fixing_value(d):
    return 0.04 + 0.0002 * ((d.serialNumber() % 11) - 5)


def make_case(cid, v, name, start, end, lookback, lockout, shift, spread, with_today):
    discount_factors = [math.exp(-(0.025 + 0.01 * (1 - math.exp(-o / 365 / 2)) + 0.002 * math.sin(o / 300)) * o / 365)
                        for o in PILLAR_DAYS]
    cal = ql.Sofr().fixingCalendar() if name == "SOFR" else ql.Estr().fixingCalendar()
    fixings = {}
    d = cal.advance(start, -30, ql.Days)
    while d <= v:
        if cal.isBusinessDay(d) and (d < v or with_today):
            fixings[iso(d)] = fixing_value(d)
        d += 1
    return dict(id=cid, valuation=iso(v), index=name, start=iso(start), end=iso(end), lookback=lookback, lockout=lockout,
                shift=shift, spread=spread, pillar_days=PILLAR_DAYS, discount_factors=discount_factors, fixings=fixings)


def ql_coupon(c, lookback_unset=False):
    """QuantLib (rate, amount, number of fixing days) of a case; None when QuantLib itself rejects the coupon."""
    ql.IndexManager.instance().clearHistories()
    v = parse(c["valuation"])
    ql.Settings.instance().evaluationDate = v
    curve = ql.DiscountCurve([v] + [v + o for o in c["pillar_days"]], [1.0] + c["discount_factors"], ql.Actual365Fixed())
    curve.enableExtrapolation()
    handle = ql.YieldTermStructureHandle(curve)
    idx = ql.Sofr(handle) if c["index"] == "SOFR" else ql.Estr(handle)
    for k, r in c["fixings"].items():
        idx.addFixing(parse(k), r)
    kw = {}
    if not lookback_unset or c["lookback"]:
        kw["lookbackDays"] = c["lookback"]
    if c["lockout"]:
        kw["lockoutDays"] = c["lockout"]
    if c["shift"]:
        kw["applyObservationShift"] = True
    try:
        leg = ql.OvernightLeg([1e6], ql.Schedule([parse(c["start"]), parse(c["end"])]), idx, ql.Actual360(), ql.Following,
                              [1.0], [c["spread"]], **kw)
    except RuntimeError:
        return None
    cpn = ql.as_overnight_indexed_coupon(leg[0])
    return cpn.rate(), cpn.amount(), len(cpn.fixingDates())


def label(c):
    return (f"{c['index']} {c['start']}..{c['end']} v={c['valuation']} lookback={c['lookback']} lockout={c['lockout']} "
            f"shift={c['shift']} spread={c['spread']}")


def generate():
    rng = random.Random(SEED)
    cases = []
    for i in range(N_RANDOM):
        v = ql.Date(1, 1, 2024) + rng.randint(0, 700)
        name = rng.choice(["SOFR", "ESTR"])
        start = v + rng.randint(-120, 200)
        end = start + rng.randint(3, 400)
        lookback = rng.choice([0, 0, 1, 2, 5])
        lockout = rng.choice([0, 0, 0, 1, 2])
        shift = rng.random() < 0.5
        spread = rng.choice([0.0, 0.0025])
        cases.append(make_case(f"random-{i}", v, name, start, end, lookback, lockout, shift, spread, i % 2 == 0))
    return cases


def generate_unset_lookback():
    """Observation shift without lookback, accrual dates off the grid (Saturday to Saturday), with lockout and spread."""
    v = ql.Date(15, 3, 2024)
    return [make_case("unset-0", v, "SOFR", ql.Date(18, 5, 2024), ql.Date(1, 6, 2024), 0, 0, True, 0.0, False),
            make_case("unset-1", v, "ESTR", ql.Date(18, 5, 2024), ql.Date(1, 6, 2024), 0, 2, True, 0.0025, False)]


def run(h, rec):
    random_cases, unset_cases = generate(), generate_unset_lookback()
    cases = random_cases + unset_cases
    inf = h.run(NAME, {"cases": cases})["results"]
    n = len(random_cases)
    rejected, wrongly_accepted = 0, []
    for c, r in zip(random_cases, inf[:n]):
        q = ql_coupon(c)
        if q is None:  # QuantLib: lockout not below the number of fixing days
            rejected += 1
            if "error" not in r:
                wrongly_accepted.append(label(c))
            continue
        if "error" in r:
            rec.add("Overnight coupon rate", label(c), r["error"], q[0], "QuantLib accepts the coupon, InFine throws", status=GAP)
            continue
        rec.add("Overnight coupon rate", label(c), r["rate"], q[0],
                "OvernightLeg on a one-period schedule, nominal 1e6, Actual/360, spread added to the compounded rate")
        rec.add("Overnight coupon amount", label(c), r["amount"], q[1], "nominal 1e6")
        rec.add("Overnight coupon fixing days", label(c), r["fixing_days"], q[2], "length of fixingDates()")
    rec.add("Overnight coupon with a lockout QuantLib rejects", f"{rejected} random cases",
            rejected - len(wrongly_accepted), rejected,
            "InFine also throws ArgumentException" + (f" | accepted: {wrongly_accepted[:3]}" if wrongly_accepted else ""),
            status=GAP if wrongly_accepted else IDENTICAL)
    for c, r in zip(unset_cases, inf[n:]):
        q = ql_coupon(c)
        rec.add("Overnight coupon rate (explicit lookbackDays=0, shift, off-grid)", label(c), r["rate"], q[0],
                "same coupons with lookbackDays=0 passed to QuantLib")
        q = ql_coupon(c, lookback_unset=True)
        rec.add("Overnight coupon rate (lookback unset, shift, off-grid)", label(c), r["rate"], q[0],
                "lookbackDays left to its default (null) in QuantLib; InFine = QuantLib with an explicit lookbackDays=0")
