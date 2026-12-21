"""Build the common input deck and price it with the pinned FinancePy checkout."""
import math

import numpy as np
from financepy.market.curves.flat_discount_curve import FlatDiscountCurve
from financepy.market.curves.ibor_dual_curve import IborDualCurve
from financepy.market.curves.ibor_single_curve import IborSingleCurve
from financepy.models.black_scholes_hedging_sim import _simulate_single_path_kernel
from financepy.models.bs_asian_option_mc import asian_value_mc_numba
from financepy.models.bs_digital_option import bs_digital_option_value
from financepy.models.merton_jump_diffusion import MertonJumpDiffusion
from financepy.models.sabr import SABR
from financepy.models.sabr_normal import NormalSABR
from financepy.models.sabr_shifted import SABRShifted
from financepy.products.equity.equity_variance_swap import EquityVarianceSwap
from financepy.products.rates.ibor_deposit import IborDeposit
from financepy.products.rates.ibor_swap import IborSwap
from financepy.utils.date import Date
from financepy.utils.day_count import DayCountTypes as DC
from financepy.utils.frequency import FrequencyTypes as Freq
from financepy.utils.global_types import DigitalOptionTypes, OptionTypes, SwapTypes
from scipy.optimize import least_squares

from lot3 import lot3

SIDES = {1: OptionTypes.EUROPEAN_CALL, -1: OptionTypes.EUROPEAN_PUT}


def rates(add):
    today = Date(15, 1, 2024)
    notional = 1_000_000.0
    deposits = [(6, .018), (12, .020), (36, .023)]
    swaps = [(12, .026), (24, .029), (36, .031)]
    trades = [(24, .027), (30, .032)]

    def swap(months, rate):
        return IborSwap(today, today.add_months(months), SwapTypes.PAY, rate,
                        Freq.ANNUAL, DC.THIRTY_360_BOND, notional,
                        float_freq_type=Freq.SEMI_ANNUAL, float_dc_type=DC.ACT_360)

    def curves(bucket=None, bump=0):
        def quote(curve, months, rate):
            return rate + bump if bucket in ("simultaneous", f"{curve}/{months}M") else rate

        instruments = [IborDeposit(today, today.add_months(m), quote("discount", m, r), DC.ACT_360)
                       for m, r in deposits]
        discount = IborSingleCurve(today, instruments, [], [], check_refit_flag=True)
        par = [swap(m, quote("projection", m, r)) for m, r in swaps]
        forecast = IborDualCurve(today, discount, [], [], par, check_refit_flag=True)
        return discount, forecast

    base = curves()
    for months, rate in trades:
        npv, report = swap(months, rate).value(today, *base, pv_only=False)
        prefix = f"swap/{months}M"
        add(f"{prefix}/npv", npv, 1e-6, 1e-10)
        for row in report.itertuples():
            leg = {"FIXED": "Fixed", "FLOAT": "Floating"}[row.leg]
            key = f"{prefix}/{leg}/{row.payment_date.datetime():%Y-%m-%d}"
            add(f"{key}/accrual", row.year_frac, 1e-13)
            add(f"{key}/rate", row.rate, 1e-10)
            add(f"{key}/payment", row.payment, 1e-6, 1e-10)
            add(f"{key}/df", row.payment_df, 1e-11)
            add(f"{key}/pv", row.payment_pv, 1e-6, 1e-10)

    buckets = [f"discount/{m}M" for m, _ in deposits] + [f"projection/{m}M" for m, _ in swaps]
    for key in buckets + ["simultaneous"]:
        up, down = curves(key, 1e-4), curves(key, -1e-4)
        for months, rate in trades:
            trade = swap(months, rate)
            dv01 = (trade.value(today, *up) - trade.value(today, *down)) / 2
            add(f"dv01/{months}M/{key}", dv01, 1e-4)

    def points(rows):
        return [dict(Months=m, Rate=r) for m, r in rows]

    return dict(Date=today.datetime().date().isoformat(), Notional=notional,
                Deposits=points(deposits), Swaps=points(swaps), Trades=points(trades))


def equity(add):
    cases = []
    for label, t, r, q, vol, intensity, mu, jump_vol in [
        ("short", .125, -.01, .02, .25, 0., 0., 0.),
        ("down", .75, .03, .01, .16, 1.7, -.14, .28),
        ("up", 2., .02, 0., .20, 2.5, .08, .15),
    ]:
        model = MertonJumpDiffusion(vol, intensity, mu, jump_vol, poisson_tolerance=1e-14)
        for k in (75., 100., 125.):
            for sign, side in SIDES.items():
                key = f"{label}/{k:g}/{sign}"
                cases.append(dict(Id=key, Sign=sign, S=100, K=k, T=t, R=r, Q=q, Vol=vol,
                                  Payout=10, Intensity=intensity, JumpMean=mu, JumpVol=jump_vol))
                for kind, name, scale in [(DigitalOptionTypes.CASH_OR_NOTHING, "cash", 10),
                                          (DigitalOptionTypes.ASSET_OR_NOTHING, "asset", 1)]:
                    v = bs_digital_option_value(100., t, k, r, q, vol, side.value, kind.value)
                    add(f"digital/{key}/{name}", scale * v, 8e-7 if name == "cash" else 8e-6)
                add(f"merton/{key}", model.value(100., t, k, r, q, side), 2e-5)
    return cases


def asians(add):
    # Numba's seeded legacy RNG consumes one normal before each set of fixings,
    # even with zero time to the start of averaging. Replay the same draw order.
    seed, pairs, n = 42, 512, 12
    r, q, sigma = .03, .01, .24
    z = np.random.RandomState(seed).standard_normal((pairs, n + 1))[:, 1:]
    shocks = np.stack((z, -z), axis=1).reshape(2 * pairs, n)
    log_steps = (r - q - sigma**2 / 2) / n + sigma / math.sqrt(n) * shocks
    paths = (100 * np.exp(np.cumsum(np.pad(log_steps, ((0, 0), (1, 0))), axis=1))).tolist()
    cases = []
    for count, avg, strike in [(0, 100., 102.), (6, 95., 100.), (12, 125., 55.)]:
        for sign, side in SIDES.items():
            value, se = asian_value_mc_numba(-count / n, 1., strike, n, side.value,
                                             100., r, q, sigma, pairs, seed, avg)
            add(f"asian/{count}/{sign}/price", value, 1e-10)
            add(f"asian/{count}/{sign}/se", se, 1e-11)
        cases.append(dict(Id=str(count), Paths=paths, Sum=avg * count, Count=count, K=strike, R=r, T=1))
    return cases


def strips(add):
    today, expiry = Date(15, 1, 2025), Date(15, 1, 2026)
    r, q, step = .04, .015, .20
    fwd = 100 * math.exp(r - q)
    puts, calls = 480, 1500
    strikes = fwd + step * np.arange(1 - puts, calls)
    cases = []
    for name, a, b, rho, width in [("flat", .04, 0., 0., 1.), ("skew", .032, .04, -.45, .2)]:
        # Adapter for the strike-volatility interface of EquityVarianceSwap.
        class Smile:
            def volatility(self, strike):
                k = math.log(strike / fwd)
                return math.sqrt(a + b * (rho * k + math.hypot(k, width)))

        value = EquityVarianceSwap(today, expiry, .04).fair_strike(
            today, 100., FlatDiscountCurve(today, q), Smile(), calls, puts, step,
            FlatDiscountCurve(today, r), use_forward=True)
        add(f"variance/{name}", value, 5e-6)
        cases.append(dict(Id=name, Date=today.datetime().date().isoformat(), S=100, R=r, Q=q,
                          A=a, B=b, Rho=rho, Width=width, Strikes=strikes.tolist()))
    return cases


def hedges(add):
    paths = 64
    daily = np.random.default_rng(38).standard_normal((paths, 252))
    cases = []
    for steps, sign, realised, fee in [(12, 1, .2, 0.), (63, -1, .25, .0005), (252, 1, .2, .0005)]:
        draws = daily.reshape(paths, steps, -1).sum(axis=2) / math.sqrt(252 // steps)
        panel = np.empty((steps, paths))
        history = np.empty((steps + 1, 20))
        for i, normals in enumerate(draws):
            pnl, _, _, costs, _ = _simulate_single_path_kernel(
                normals, 1, SIDES[sign].value, 100., 100., .02, 0., .2, realised, 1., .02, fee, True, history)
            panel[:, i] = history[1:, 4]  # Spot column, excluding the initial trade.
            add(f"hedge/{steps}/{i}/pnl", pnl, 1e-4)
            add(f"hedge/{steps}/{i}/fees", costs, 3e-6)
        cases.append(dict(Id=str(steps), Sign=sign, S=100, K=100, T=1, R=.02, Vol=.2,
                          Fee=fee, Paths=paths, Spots=panel.ravel().tolist()))
    return cases


def smiles(add):
    cases = []
    for kind, f, t, shift, alpha, beta, rho, nu in [
        ("Normal", -.005, 2., 0., .009, 0., -.35, .55),
        ("Lognormal", .03, 1., 0., .04, .5, .25, .6),
        ("ShiftedLognormal", -.005, 3., .035, .09, .75, -.4, .4),
    ]:
        strikes = f + .003 * np.arange(-4, 5)

        def evaluate(a, correlation, volvol):
            if kind == "Normal":
                vol = NormalSABR(a, correlation, volvol).normal_vol
            elif shift:
                vol = SABRShifted(a, beta, correlation, volvol, shift).black_vol
            else:
                vol = SABR(a, beta, correlation, volvol).black_vol
            return np.array([vol(f, float(k), t) for k in strikes])

        market = evaluate(alpha, rho, nu)
        guess = (.8 * alpha, 0., .3)
        if kind == "Normal":
            fit = NormalSABR.calibrate(f, strikes, market, t, guess)
            fitted = evaluate(fit.alpha, fit.rho, fit.nu)
        else:
            fit = least_squares(lambda p: evaluate(*p) - market, guess,
                                bounds=([1e-10, -.999, 0], [np.inf, .999, np.inf]), gtol=1e-13)
            if not fit.success:
                raise RuntimeError(f"{kind} reference fit failed")
            fitted = evaluate(*fit.x)
        for j, value in enumerate(market):
            add(f"sabr/{kind}/{j}/direct", value, 1e-11)
            add(f"sabr/{kind}/{j}/refit", fitted[j], 1e-9)
        cases.append(dict(Type=kind, F=f, T=t, Shift=shift, Alpha=alpha, Beta=beta, Rho=rho,
                          Nu=nu, Strikes=strikes.tolist(), Vols=market.tolist()))
    return cases


def generate():
    expected = {}

    def add(key, value, atol, rtol=0.):
        if key in expected or not math.isfinite(value):
            raise ValueError(f"Duplicate or invalid reference: {key}")
        expected[key] = (float(value), atol, rtol)

    data = dict(Rates=rates(add), Equity=equity(add), Asians=asians(add),
                Strips=strips(add), Hedges=hedges(add), Smiles=smiles(add), Lot3=lot3(add))
    return data, expected
