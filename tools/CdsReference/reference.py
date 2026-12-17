"""Independent standard-library CDS fixture: exact exponential segment integrals.
Run: python3 tools/CdsReference/reference.py
No library calls, daily quadrature, or FinancePy dependency. See docs/single-name-cds.md.
"""
from datetime import date, timedelta
import json
from math import exp

REF = date(2024, 2, 27)
STEP = date(2024, 2, 28)
SETTLE = date(2024, 3, 4)
MATURITIES = [date(2025, 3, 20), date(2027, 6, 20), date(2030, 12, 20)]
SPREADS = [0.01, 0.013, 0.016]
RATE = 0.035


def time(d):
    return (d - REF).days / 365


def periods(maturity):
    ends = [maturity]
    while ends[-1] > STEP:
        d = ends[-1]
        month = d.month - 3
        ends.append(date(d.year if month > 0 else d.year - 1, month if month > 0 else month + 12, 20))
    ends.reverse()
    return list(zip(ends[:-1], ends[1:]))


def value(maturity, knots, hazards, basis=360, aod=True, coupon=0.01):
    def survival(t):
        previous, integral = 0, 0
        for i, h in enumerate(hazards):
            end = min(t, time(knots[i])) if i < len(hazards) - 1 else t
            integral += h * (end - previous)
            if end >= t:
                break
            previous = end
        return exp(-integral)

    scheduled = default = accrued_default = 0
    for start, end in periods(maturity):
        pay = end
        while pay.weekday() > 4:
            pay += timedelta(days=1)
        scheduled += (end - start).days / basis * exp(-RATE * time(pay)) * survival(time(end))
        cuts = sorted(set([max(start, STEP), end] + [k for k in knots if max(start, STEP) < k < end]))
        for left, right in zip(cuts[:-1], cuts[1:]):
            idx = next((i for i, k in enumerate(knots) if left < k), len(hazards) - 1)
            h = hazards[idx]
            k = RATE + h
            dt = time(right) - time(left)
            i0 = (1 - exp(-k * dt)) / k
            i1 = (1 - (1 + k * dt) * exp(-k * dt)) / k**2
            factor = h * exp(-RATE * time(left)) * survival(time(left))
            default += factor * i0
            accrued_default += factor * ((left - start).days / basis * i0 + 365 / basis * i1)
    if not aod:
        accrued_default = 0
    rebate = (STEP - periods(maturity)[0][0]).days / basis * exp(-RATE * time(SETTLE))
    annuity = scheduled + accrued_default - rebate
    protection = 0.6 * default
    return dict(par=protection / annuity, premium=-coupon * (scheduled + accrued_default),
                protection=protection, rebate=coupon * rebate, aod=-coupon * accrued_default,
                npv=protection-coupon*annuity)


def bootstrap(spreads):
    hazards = []
    for i, spread in enumerate(spreads):
        lo, hi = 0, 0.5
        for _ in range(60):
            mid = (lo + hi) / 2
            result = value(MATURITIES[i], MATURITIES[:i+1], hazards + [mid],
                           basis=365 if i == 1 else 360, aod=i != 2)
            if result['par'] > spread:
                hi = mid
            else:
                lo = mid
        hazards.append((lo + hi) / 2)
    return hazards


def trade(spreads):
    return value(date(2029, 9, 20), MATURITIES, bootstrap(spreads))


if __name__ == '__main__':
    result = dict(hazards=bootstrap(SPREADS), trade=trade(SPREADS))
    result['parallel_cs01'] = (trade([s+0.0001 for s in SPREADS])['npv'] - trade([s-0.0001 for s in SPREADS])['npv']) * 500000
    result['bucket_cs01'] = []
    for i in range(3):
        up, down = SPREADS.copy(), SPREADS.copy()
        up[i] += 0.0001
        down[i] -= 0.0001
        result['bucket_cs01'].append((trade(up)['npv'] - trade(down)['npv']) * 500000)
    print(json.dumps(result, indent=2))
