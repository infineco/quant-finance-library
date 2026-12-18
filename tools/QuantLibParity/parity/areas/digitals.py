"""European digital prices against QuantLib's analytic European engine."""
import QuantLib as ql

NAME = "digitals"


def run(h, rec):
    today = ql.Date(15, 1, 2025)
    ql.Settings.instance().evaluationDate = today
    dc = ql.Actual365Fixed()

    def flat(rate):
        return ql.YieldTermStructureHandle(ql.FlatForward(today, rate, dc))

    for row in h.run(NAME):
        side = ql.Option.Call if row["side"] == "Call" else ql.Option.Put
        spot = ql.QuoteHandle(ql.SimpleQuote(row["spot"]))
        vol = ql.BlackVolTermStructureHandle(ql.BlackConstantVol(today, ql.NullCalendar(), row["vol"], dc))
        process = ql.BlackScholesMertonProcess(spot, flat(row["yieldRate"]), flat(row["rate"]), vol)
        exercise = ql.EuropeanExercise(today + row["days"])
        case = ("{side} S={spot} K={strike} T={days}/365 r={rate} q={yieldRate} vol={vol}").format(**row)
        for key, payoff in (
            ("cash", ql.CashOrNothingPayoff(side, row["strike"], row["payout"])),
            ("asset", ql.AssetOrNothingPayoff(side, row["strike"])),
        ):
            option = ql.VanillaOption(payoff, exercise)
            option.setPricingEngine(ql.AnalyticEuropeanEngine(process))
            label = case + f" payout={row['payout']}" if key == "cash" else case
            rec.add(f"European {key}-or-nothing", label, row[key], option.NPV(),
                    "AnalyticEuropeanEngine, Actual/365 Fixed, continuous rates and dividends")
