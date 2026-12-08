using System;
using System.Collections.Generic;
using InFine.QuantFinance.ClosedForm;
using InFine.QuantFinance.Market;

// Sample 2: a post-LIBOR EUR curve set. An EStr OIS curve discounts; a 6M Euribor forecast curve is bootstrapped on it
// (PiecewiseYieldCurveBuilder.WithDiscountCurve); a swap is priced with both curves; a one-factor Hull-White model whose short
// rate lives on the EStr curve and whose Euribor index sits on the forecast curve is calibrated to a grid of normal-volatility
// swaptions. Dates are real (TARGET, T+2, Actual/360 deposits and floating legs, 30/360 fixed legs, annual EStr OIS).
// The quotes are illustrative, not market data.

var trade = new DateOnly(2026, 3, 16);
IHolidayCalendar target = TargetCalendar.Instance;
SwapConventions eur = SwapConventions.EurSixMonth;
OvernightIndex estrIndex = OvernightIndex.Estr();

Console.WriteLine($"Trade date {trade:yyyy-MM-dd} ({trade.DayOfWeek}), calendar {target.Name}");

// ---- EStr OIS curve: one overnight deposit and OIS swaps, single-curve bootstrap. ----
(string Kind, string Tenor, double Quote)[] estrQuotes =
{
    ("deposit", "1D", 0.01920), ("ois", "1M", 0.01935), ("ois", "3M", 0.01950), ("ois", "6M", 0.01968), ("ois", "1Y", 0.02005),
    ("ois", "2Y", 0.02075), ("ois", "3Y", 0.02150), ("ois", "5Y", 0.02275), ("ois", "7Y", 0.02380), ("ois", "10Y", 0.02510),
    ("ois", "15Y", 0.02630), ("ois", "20Y", 0.02655), ("ois", "30Y", 0.02560),
};
var estrBuilder = new PiecewiseYieldCurveBuilder(trade, DayCounter.Actual365Fixed).WithInterpolation(CurveInterpolation.LogLinearDiscount);
Console.WriteLine();
Console.WriteLine("== EStr OIS curve ==");
Console.WriteLine($"{"Instrument",-12}{"Maturity",12}{"Quote",9}");
foreach (var (kind, tenor, quote) in estrQuotes)
{
    ICurveInstrument instrument = kind == "deposit"
        ? Deposit.FromTenor(trade, Period.Parse(tenor), estrIndex.FixingCalendar, 0, BusinessDayConvention.Following)
        : OisSwap.FromTenor(trade, Period.Parse(tenor), estrIndex, OisConventions.EstrOis);
    estrBuilder.Add(instrument, quote);
    Console.WriteLine($"{(kind == "deposit" ? "Deposit " : "OIS ") + tenor,-12}{instrument.MaturityDate,12:yyyy-MM-dd}{Pct(quote, 3),9}");
}
BootstrapResult estrResult = estrBuilder.Bootstrap();
InterpolatedDiscountCurve estr = estrResult.Curve;
Console.WriteLine($"Bootstrap: {estrResult.Passes} pass(es), max repricing error {estrResult.MaxRepricingError:0.00E+0} (in rate)");

// ---- Euribor 6M forecast curve: deposit, FRAs and swaps, bootstrapped with the EStr curve as the discount curve. ----
(string Kind, string Tenor, double Quote)[] euriborQuotes =
{
    ("deposit", "6M", 0.02105), ("fra", "6M", 0.02148), ("fra", "12M", 0.02215), ("swap", "2Y", 0.02390), ("swap", "3Y", 0.02455),
    ("swap", "5Y", 0.02575), ("swap", "7Y", 0.02690), ("swap", "10Y", 0.02830), ("swap", "15Y", 0.02930), ("swap", "20Y", 0.02945),
    ("swap", "30Y", 0.02845),
};
var euriborBuilder = new PiecewiseYieldCurveBuilder(trade, DayCounter.Actual365Fixed)
    .WithInterpolation(CurveInterpolation.LogLinearDiscount)
    .WithDiscountCurve(estr);
Console.WriteLine();
Console.WriteLine("== Euribor 6M forecast curve (discounted on EStr) ==");
Console.WriteLine($"{"Instrument",-12}{"Maturity",12}{"Quote",9}");
foreach (var (kind, tenor, quote) in euriborQuotes)
{
    ICurveInstrument instrument = kind switch
    {
        "deposit" => Deposit.FromTenor(trade, Period.Parse(tenor), target, 2, BusinessDayConvention.ModifiedFollowing, DayCounter.Actual360, true),
        "fra" => ForwardRateAgreement.FromTenors(trade, Period.Parse(tenor), Period.Parse("6M"), target, 2,
            BusinessDayConvention.ModifiedFollowing, DayCounter.Actual360, true),
        _ => VanillaSwap.FromTenor(trade, Period.Parse(tenor), eur),
    };
    euriborBuilder.Add(instrument, quote);
    string label = kind == "deposit" ? "Deposit " + tenor : kind == "fra" ? "FRA " + tenor + "x" + (int.Parse(tenor.TrimEnd('M')) + 6) + "M" : "Swap " + tenor;
    Console.WriteLine($"{label,-12}{instrument.MaturityDate,12:yyyy-MM-dd}{Pct(quote, 3),9}");
}
BootstrapResult euriborResult = euriborBuilder.Bootstrap();
InterpolatedDiscountCurve euribor = euriborResult.Curve;
Console.WriteLine($"Bootstrap: {euriborResult.Passes} pass(es), max repricing error {euriborResult.MaxRepricingError:0.00E+0} (in rate)");

Console.WriteLine();
Console.WriteLine("== Curves (log-linear discount factors) ==");
Console.WriteLine($"{"Pillar",12}{"t (yrs)",9}{"DF EStr",11}{"DF Euribor",12}{"Zero EStr",11}{"Zero Eur.",11}{"Basis (bp)",12}");
for (int i = 0; i < euribor.PillarTimes.Count; i++)
{
    double t = euribor.PillarTimes[i];
    DateOnly date = euribor.PillarDates![i];
    double zeroEstr = estr.ZeroRate(t), zeroEuribor = euribor.ZeroRate(t);
    Console.WriteLine($"{date,12:yyyy-MM-dd}{t,9:F3}{estr.DiscountFactor(t),11:F6}{euribor.DiscountFactor(t),12:F6}{Pct(zeroEstr, 4),11}{Pct(zeroEuribor, 4),11}{(zeroEuribor - zeroEstr) * 1e4,12:F2}");
}

// ---- Forwards and par rates. ----
Console.WriteLine();
Console.WriteLine("== Six-month forwards: Euribor (forecast curve) against the EStr compounded rate ==");
Console.WriteLine($"{"Fixing start",14}{"Euribor 6M",12}{"EStr 6M",10}{"Spread (bp)",13}");
foreach (var years in new[] { 1, 2, 5, 10 })
{
    DateOnly start = target.Adjust(trade.AddMonths(12 * years), BusinessDayConvention.ModifiedFollowing);
    DateOnly end = target.Adjust(start.AddMonths(6), BusinessDayConvention.ModifiedFollowing);
    double tau = DayCounter.Actual360.YearFraction(start, end);
    double fEuribor = SimpleForward(euribor, start, end, tau), fEstr = SimpleForward(estr, start, end, tau);
    Console.WriteLine($"{start,14:yyyy-MM-dd}{Pct(fEuribor, 4),12}{Pct(fEstr, 4),10}{(fEuribor - fEstr) * 1e4,13:F2}");
}

var par5 = VanillaSwap.FromTenor(trade, Period.Parse("5Y"), eur);
Console.WriteLine();
Console.WriteLine("== 5Y swap against 6M Euribor ==");
Console.WriteLine($"Dual-curve par rate (EStr discounting, Euribor projection) {Pct(par5.ParRate(estr, euribor), 4)}  (the 5Y quote is {Pct(0.02575, 3)})");
Console.WriteLine($"Single-curve par rate on the Euribor curve alone            {Pct(par5.ParRate(euribor), 4)}  (what a one-curve model would report)");
var payer = VanillaSwap.FromTenor(trade, Period.Parse("5Y"), eur, fixedRate: 0.025, notional: 10_000_000.0);
Console.WriteLine($"5Y payer 2.50% on 10,000,000: NPV {payer.Npv(estr, euribor):N2} dual-curve, {payer.Npv(euribor):N2} on the Euribor curve alone");
Console.WriteLine($"PV01 (fixed annuity on EStr x 1bp) {payer.Pv01(estr):N2}, dual-curve DV01 (parallel bump of both curves) {payer.Dv01(estr, euribor):N2}");

// ---- Hull-White calibrated to normal-volatility swaptions. ----
// The short rate lives on the EStr curve; the Euribor index is the discount curve times a deterministic basis per period. The
// swaption expires two business days before the swap starts.
Console.WriteLine();
Console.WriteLine("== Hull-White: normal-volatility swaption grid, ATM payer (strike = dual-curve forward swap rate) ==");
var model = new HullWhite(0.03, 0.005, t => estr.DiscountFactor(t), t => estr.InstantaneousForward(t))
    .WithForecastCurve(t => euribor.DiscountFactor(t));
(string Expiry, string Tenor, double NormalVolBp)[] grid =
{
    ("1Y", "5Y", 95.0), ("2Y", "5Y", 92.0), ("5Y", "5Y", 85.0), ("10Y", "5Y", 75.0), ("1Y", "10Y", 90.0), ("5Y", "10Y", 70.0),
};
var swaptions = new List<(string Label, double Expiry, double[] FixedTimes, double[] FixedAccruals, double[] Starts, double[] Ends, double Forward, double Vol)>();
var targets = new List<HullWhiteCalibrationTarget>();
foreach (var (expiry, tenor, volBp) in grid)
{
    var swap = VanillaSwap.FromForwardTenor(trade, Period.Parse(expiry), Period.Parse(tenor), eur);
    double expiryTime = estr.TimeFromReference(target.Advance(swap.StartDate, -2));
    var fixedTimes = new double[swap.FixedPeriods.Count];
    var fixedAccruals = new double[fixedTimes.Length];
    for (int i = 0; i < fixedTimes.Length; i++)
    {
        fixedTimes[i] = estr.TimeFromReference(swap.FixedPeriods[i].End);
        fixedAccruals[i] = swap.FixedPeriods[i].YearFraction;
    }
    var starts = new double[swap.FloatingPeriods.Count];
    var ends = new double[starts.Length];
    for (int i = 0; i < starts.Length; i++)
    {
        starts[i] = estr.TimeFromReference(swap.FloatingPeriods[i].Start);
        ends[i] = estr.TimeFromReference(swap.FloatingPeriods[i].End);
    }
    double forward = swap.ParRate(estr, euribor);
    string label = expiry + "x" + tenor;
    swaptions.Add((label, expiryTime, fixedTimes, fixedAccruals, starts, ends, forward, volBp * 1e-4));
    targets.Add(HullWhiteCalibrationTarget.IndexSwaption(model, SwaptionType.Payer, expiryTime, fixedTimes, fixedAccruals, forward, starts, ends,
        VolatilityQuote.Normal(volBp * 1e-4)));
}

HullWhiteCalibrationResult fit = HullWhiteCalibrator.Calibrate(model, targets);
HullWhite calibrated = fit.Model;
Console.WriteLine($"Calibrated: mean reversion a {calibrated.MeanReversion:F5}, sigma {calibrated.Volatility * 1e4:F2} bp, " +
                  $"RMS relative price error {Pct(fit.RootMeanSquareRelativeError, 3)} after {fit.Fit.Iterations} iterations");
Console.WriteLine();
Console.WriteLine($"{"Swaption",-9}{"Expiry",8}{"Strike",9}{"Mkt vol",9}{"Mkt price",12}{"Model price",13}{"Model vol",11}{"Error",9}");
for (int i = 0; i < swaptions.Count; i++)
{
    var s = swaptions[i];
    double annuity = 0.0;
    for (int k = 0; k < s.FixedTimes.Length; k++) annuity += s.FixedAccruals[k] * calibrated.DiscountFactor(s.FixedTimes[k]);
    double modelPrice = targets[i].ModelPrice(calibrated);
    double modelVol = ImpliedVolatility.Bachelier(s.Forward, s.Forward, s.Expiry, annuity, modelPrice, OptionType.Call);
    Console.WriteLine($"{s.Label,-9}{s.Expiry,8:F3}{Pct(s.Forward, 3),9}{s.Vol * 1e4,7:F1}bp{targets[i].MarketPrice,12:F6}{modelPrice,13:F6}{modelVol * 1e4,9:F1}bp" +
                      $"{Pct(modelPrice / targets[i].MarketPrice - 1.0, 2),9}");
}

// ---- What the basis changes: the calibrated model prices an Euribor swaption and cap with and without it. ----
Console.WriteLine();
Console.WriteLine("== Dual-curve prices against a model that ignores the basis (same a and sigma, per unit of notional) ==");
var s25 = swaptions[1];
var cap = VanillaSwap.FromTenor(trade, Period.Parse("5Y"), eur);
var capStarts = new double[cap.FloatingPeriods.Count];
var capEnds = new double[capStarts.Length];
var capAccruals = new double[capStarts.Length];
for (int i = 0; i < capStarts.Length; i++)
{
    capStarts[i] = estr.TimeFromReference(cap.FloatingPeriods[i].Start);
    capEnds[i] = estr.TimeFromReference(cap.FloatingPeriods[i].End);
    capAccruals[i] = cap.FloatingPeriods[i].YearFraction;
}
const double swaptionStrike = 0.03, capStrike = 0.025;
Console.WriteLine($"{"Instrument",-32}{"Dual-curve",14}{"Basis ignored",15}");
Console.WriteLine($"{"2Yx5Y payer swaption at 3.00%",-32}{calibrated.IndexSwaption(SwaptionType.Payer, s25.Expiry, s25.FixedTimes, s25.FixedAccruals, swaptionStrike, s25.Starts, s25.Ends),14:F6}" +
                  $"{calibrated.Swaption(SwaptionType.Payer, s25.Expiry, s25.FixedTimes, s25.FixedAccruals, swaptionStrike),15:F6}");
Console.WriteLine($"{"5Y cap at 2.50% (6M caplets)",-32}{calibrated.IndexCap(capStarts, capEnds, capAccruals, capStrike),14:F6}" +
                  $"{calibrated.Cap(capStarts, capEnds, capAccruals, capStrike),15:F6}");

static double SimpleForward(IYieldCurve curve, DateOnly start, DateOnly end, double tau) =>
    (curve.DiscountFactor(start) / curve.DiscountFactor(end) - 1.0) / tau;

static string Pct(double x, int decimals) => (x * 100.0).ToString("F" + decimals) + "%";
