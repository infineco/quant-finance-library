"""Lot 3 market inputs and independent FinancePy valuations."""
import numpy as np
from scipy.optimize import brentq, root

from financepy.market.curves.cds_curve import CDSCurve
from financepy.market.curves.flat_discount_curve import FlatDiscountCurve
from financepy.market.curves.inflation_index_curve import InflationIndexCurve
from financepy.models.black_scholes import BlackScholes
from financepy.models.hw_tree import HWTree
from financepy.products.credit.cds import CDS
from financepy.products.equity.equity_quanto_forward import EquityQuantoForward
from financepy.products.equity.equity_quanto_vanilla_option import EquityQuantoVanillaOption
from financepy.products.fx.fx_forward import FXForward, fx_forward_rate
from financepy.products.fx.fx_vanilla_option import FXVanillaOption
from financepy.products.rates.inflation_swap import InflationSwap, InflationSwapTypes
from financepy.utils.date import Date
from financepy.utils.fx_conventions import fx_spot_date
from financepy.utils.global_types import CDSModelTypes, ExerciseTypes, OptionTypes, SwapTypes
from financepy.utils.global_vars import G_DAYS_IN_YEAR

SIDES = {"Call": OptionTypes.EUROPEAN_CALL, "Put": OptionTypes.EUROPEAN_PUT}


def iso(dt):
    return dt.datetime().date().isoformat()


def fx(add):
    today, expiry = Date(15, 1, 2025), Date(16, 7, 2025)
    pair, spot, atm = "EURUSD", 1.10, .12
    rd, rf, strikes = .045, .025, [1., 1.12, 1.20]
    dom, foreign = FlatDiscountCurve(today, rd), FlatDiscountCurve(today, rf)
    spot_dt, delivery = fx_spot_date(pair, today), fx_spot_date(pair, expiry)
    args = today, spot, dom, foreign
    fwd = fx_forward_rate(today, delivery, spot, pair, dom, foreign)
    add("fx/forward", fwd, 1e-12)
    trade = FXForward(delivery, strikes[1], pair, 1., "EUR", "EUR")
    add("fx/pv", trade.value(*args)["USD"], 1e-12)

    def option(side, k):
        return FXVanillaOption(expiry, float(k), pair, SIDES[side], 1., "EUR")

    # FinancePy quotes spot deltas at spot settlement. QFL prices them today.
    scale = dom.df(spot_dt)
    for i, k in enumerate(strikes):
        for side in SIDES:
            key = f"fx/{i}/{side}"
            instrument = option(side, k)
            model = BlackScholes(atm)
            add(key + "/price", instrument.value(*args, model)["v"], 2e-7)
            d = instrument.delta(*args, model)
            add(key + "/Spot", scale * d["pips_spot_delta"], 1e-7)
            add(key + "/Forward", d["pips_fwd_delta"], 1e-7)
            add(key + "/PremiumAdjustedSpot", scale * d["pct_spot_delta_prem_adj"], 1e-7)
            add(key + "/PremiumAdjustedForward", d["pct_fwd_delta_prem_adj"], 1e-7)

    wings = [dict(Delta=.25, RiskReversal=-.01, MarketStrangle=.008),
             dict(Delta=.10, RiskReversal=-.015, MarketStrangle=.02)]

    def delta(side, k, vol):
        return scale * option(side, k).delta(*args, BlackScholes(float(vol)))["pips_spot_delta"]

    def strike(side, target, vol):
        return brentq(lambda k: delta(side, k, vol) - target, .5 * fwd, 2 * fwd)

    def strangle(legs):
        return sum(option(side, k).value(*args, BlackScholes(float(vol)))["v"]
                   for side, (k, vol) in zip(SIDES, legs))

    # Calibrate with FinancePy premiums and signed deltas, independently of
    # the QFL Newton solver. Market strangles are repriced at fixed strikes.
    neutral = brentq(lambda k: sum(delta(side, k, atm) for side in SIDES), .5 * fwd, 2 * fwd)
    markets = []
    for wing in wings:
        vol, d = atm + wing["MarketStrangle"], wing["Delta"]
        legs = [(strike("Call", d, vol), vol), (strike("Put", -d, vol), vol)]
        markets.append(([k for k, _ in legs], strangle(legs)))

    def nodes(centers):
        points = [(neutral, atm)]
        for center, wing in zip(centers, wings):
            for side, sign in (("Call", 1), ("Put", -1)):
                vol = center + sign * wing["RiskReversal"] / 2
                points.append((strike(side, sign * wing["Delta"], vol), vol))
        return sorted(points)

    def residual(centers):
        ks, vols = zip(*nodes(centers))
        return [strangle([(k, np.interp(np.log(k), np.log(ks), vols)) for k in strikes_ms]) - pv
                for strikes_ms, pv in markets]

    fit = root(residual, [atm + w["MarketStrangle"] for w in wings])
    if not fit.success or np.max(np.abs(fit.fun)) > 1e-10:
        raise ValueError(f"FX smile did not converge: {fit.message}")
    for i, (k, vol) in enumerate(nodes(fit.x)):
        add(f"fx/smile/{i}/strike", k, 5e-7)
        add(f"fx/smile/{i}/vol", vol, 5e-7)
    return dict(Date=iso(today), SpotDate=iso(spot_dt), Expiry=iso(expiry), Delivery=iso(delivery),
                Spot=spot, Domestic=rd, Foreign=rf, Atm=atm, Strikes=strikes, Wings=wings)


def quanto(add):
    today, expiry = Date(15, 1, 2025), Date(15, 1, 2026)
    rd, rf, q, spot, k = .04, .025, .01, 100., 105.
    vol, fx_vol, conversion, correlations = .23, .14, 1.12, [-.5, 0., .45]
    dom, foreign, dividend = [FlatDiscountCurve(today, r) for r in (rd, rf, q)]
    forward = EquityQuantoForward(expiry, k, conversion)
    for i, rho in enumerate(correlations):
        key = f"quanto/{i}"
        add(key + "/forward", forward.forward(today, spot, foreign, dividend, vol, fx_vol, rho), 1e-11)
        add(key + "/pv", forward.value(today, spot, dom, foreign, dividend, vol, fx_vol, rho), 1e-11)
        args = today, spot, dom, foreign, dividend, BlackScholes(vol), fx_vol, rho
        for side, kind in SIDES.items():
            opt = EquityQuantoVanillaOption(expiry, k, kind, quanto_fx_rate=conversion)
            prefix = f"{key}/{side}"
            add(prefix + "/price", opt.value(*args), 2e-5)
            add(prefix + "/delta", opt.delta(*args), 1e-7)
            add(prefix + "/fxVega", opt.fx_vega(*args), 2e-6)
            add(prefix + "/correlation", opt.correlation_delta(*args), 5e-7)
    return dict(Date=iso(today), Expiry=iso(expiry), Domestic=rd, Foreign=rf, Dividend=q, Spot=spot,
                Strike=k, Vol=vol, FxVol=fx_vol, Conversion=conversion, Correlations=correlations)


def trees(add):
    a, sigma, grids = .1, .01, [160, 320]
    swap_rate, fixed, bond_rate, coupon = .03, .03, .04, .05

    def tree(years, steps, rate):
        model = HWTree(sigma=sigma, a=a, num_time_steps=years * steps)
        times = np.arange(years + 2, dtype=float)
        model.build_tree(float(years), times, np.exp(-rate * times))
        return model

    for steps in grids:
        model = tree(5, steps, swap_rate)
        payer, receiver = model.bermudan_swaption(
            1., 5., 1., 1., np.arange(1., 6.), np.array([0.] + [fixed] * 4), ExerciseTypes.BERMUDAN)
        add(f"bermudan/{steps}/payer", payer, 5e-6)
        add(f"bermudan/{steps}/receiver", receiver, 5e-6)

        model = tree(3, steps, bond_rate)
        for name, calls, puts in [("call", [2.], []), ("put", [], [2.]), ("multi", [1., 2.], [])]:
            price, _ = model.callable_puttable_bond_tree(
                np.arange(1., 4.), np.full(3, coupon), np.array(calls), np.full(len(calls), 100.),
                np.array(puts), np.full(len(puts), 100.), 100.)
            add(f"bond/{steps}/{name}", price, 5e-4)
    return dict(A=a, Sigma=sigma, Grids=grids, SwapRate=swap_rate, Fixed=fixed,
                BondRate=bond_rate, Coupon=coupon)


def inflation(add):
    today, expiry = Date(15, 1, 2024), Date(15, 1, 2026)
    rate, fixed, notional = .04, .025, 1e6
    discount = FlatDiscountCurve(today, rate)
    months = [Date(1, m, y) for y in (2023, 2024, 2025) for m in (10, 11)]
    paths = [[200., 201., 206., 208., 214., 215.], [200., 201., 197., 198., 196., 195.]]
    for i, levels in enumerate(paths):
        index = InflationIndexCurve(months, levels, lag_in_months=3)
        for name, kind in [("ZeroCoupon", InflationSwapTypes.ZERO_COUPON),
                           ("YearOnYear", InflationSwapTypes.YEAR_ON_YEAR)]:
            swap = InflationSwap(today, expiry, SwapTypes.PAY, fixed, kind, notional=notional)
            key = f"inflation/{i}/{name}"
            add(key + "/fixed", swap.fixed_leg_value(today, discount), 1e-7)
            add(key + "/floating", swap.inflation_leg_value(today, discount, index), 1e-7)
            add(key + "/pv", swap.value(today, discount, index), 1e-7)
            add(key + "/par", swap.fair_rate(today, discount, index), 1e-12)
    return dict(Date=iso(today), Expiry=iso(expiry), Rate=rate, Fixed=fixed, Notional=notional,
                Months=list(map(iso, months)), Paths=paths)


class AlignedCDS(CDS):
    """Use QFL's [step-in, maturity) interval for protection and premium accrual."""

    def _get_eff_dt(self, value_dt, cds_model=None):
        # The default O'Kane-Turnbull kernel otherwise starts one day earlier.
        if cds_model != CDSModelTypes.OKANE_TURNBULL:
            raise ValueError("The date adapter requires the O'Kane-Turnbull kernel")
        return self._get_step_in_dt(value_dt)

    def _prepare_rpv01(self, value_dt):
        # The OT kernel observes survival one day before each boundary.
        # Shift its observation inputs only. Keep payment dates and ACT/360 fractions.
        *schedule, starts, ends, accruals = super()._prepare_rpv01(value_dt)
        day = 1. / G_DAYS_IN_YEAR
        return (*schedule, starts + day, ends + day, accruals)

    def _generate_adjusted_cds_payment_dts(self):
        super()._generate_adjusted_cds_payment_dts()
        if self.accrual_end_dts[-1] != self.maturity_dt:
            raise ValueError("Unexpected FinancePy maturity accrual convention")
        self.accrual_end_dts[-1] = self.maturity_dt.add_days(-1)
        if (self.accrual_start_dts != [self.step_in_dt, *self.payment_dts[:-1]]
                or any(end.add_days(1) != pay for end, pay in zip(self.accrual_end_dts, self.payment_dts))):
            raise ValueError("CDS comparison requires unrolled, contiguous quarterly periods")


def cds(add):
    today, step, settle = Date(19, 3, 2024), Date(20, 3, 2024), Date(22, 3, 2024)
    maturities = [step.add_months(m) for m in (3, 6, 12)]
    expiry, spreads = step.add_months(9), [.01, .013, .016]
    rate, recovery, coupon = .035, .4, .01
    discount = FlatDiscountCurve(today, rate)
    trade = AlignedCDS(step, expiry, coupon, notional=1.)

    def bootstrap(bucket=None, bump=0.):
        instruments = [AlignedCDS(step, dt, spread + (bump if bucket in (None, i) else 0.),
                                            notional=1.)
                       for i, (dt, spread) in enumerate(zip(maturities, spreads))]
        return CDSCurve(today, instruments, discount, recovery, settle_dt=settle)

    def pv(curve):
        return trade.value(today, curve, recovery, settle)[1]

    curve = bootstrap()
    for i, dt in enumerate(maturities + [expiry]):
        add(f"cds/survival/{i}", curve.survival_prob(dt), 1e-6)
    add("cds/premium", -trade.premium_leg_pv(today, curve, settle), 1e-7)
    add("cds/protection", trade.prot_leg_pv(today, curve, recovery), 1e-7)
    add("cds/pv", pv(curve), 1e-7)
    add("cds/par", trade.par_spread(today, curve, recovery, settle), 1e-7)
    for bucket in [None, *range(len(spreads))]:
        cs01 = (pv(bootstrap(bucket, 1e-4)) - pv(bootstrap(bucket, -1e-4))) / 2
        add(f"cds/cs01/{'all' if bucket is None else bucket}", cs01, 1e-9)
    return dict(Date=iso(today), Step=iso(step), Settle=iso(settle), Maturities=list(map(iso, maturities)),
                Expiry=iso(expiry), Spreads=spreads, Rate=rate, Recovery=recovery, Coupon=coupon)


def lot3(add):
    return dict(Fx=fx(add), Quanto=quanto(add), Trees=trees(add), Inflation=inflation(add), Cds=cds(add))
