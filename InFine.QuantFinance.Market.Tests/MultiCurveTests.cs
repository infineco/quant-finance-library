using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace InFine.QuantFinance.Market.Tests;

/// <summary>
/// Multi-curve bootstrap: a 6M Euribor forecast curve (deposit, FRAs, swaps) and a 3M one (deposit, 3M-versus-6M basis swaps)
/// bootstrapped on an exogenous EStr discount curve, against QuantLib 1.44 (<see cref="MultiCurveReferenceData"/>), plus the
/// properties that need no reference: repricing, reduction to the single-curve case, the default dual-curve implementation of
/// deposits and FRAs, validation.
/// <para>
/// Tolerances against QuantLib: discount factors 1e-10 relative. Both libraries solve each pillar to better than 1e-12 on the
/// quote (QuantLib's default bootstrap accuracy; InFine's Brent tolerance is 1e-14), which moves a discount factor by
/// (1e-12 x duration) &lt;= 1e-11; the worst observed in tools/QuantLibParity is 7e-12 (LinearZero) and 3e-13 (LogLinearDiscount).
/// Par rates and spreads 1e-9 absolute, 1e-10 for the swap NPVs per unit of notional (they follow the discount factors, with
/// annuities up to 25).
/// </para>
/// </summary>
public class MultiCurveTests
{
    private static readonly DateOnly Trade = D.Of("2025-09-17");

    // The quotes of tools/QuantLibParity/parity/areas/multicurve.py (not market data).
    private static readonly (string Kind, string Tenor, double Rate)[] EstrQuotes =
    [
        ("deposit", "1D", 0.01920), ("ois", "1W", 0.01925), ("ois", "2W", 0.01928), ("ois", "1M", 0.01935), ("ois", "2M", 0.01942),
        ("ois", "3M", 0.01950), ("ois", "6M", 0.01968), ("ois", "9M", 0.01985), ("ois", "1Y", 0.02005), ("ois", "18M", 0.02040),
        ("ois", "2Y", 0.02075), ("ois", "3Y", 0.02150), ("ois", "4Y", 0.02215), ("ois", "5Y", 0.02275), ("ois", "7Y", 0.02380),
        ("ois", "10Y", 0.02510), ("ois", "12Y", 0.02575), ("ois", "15Y", 0.02630), ("ois", "20Y", 0.02655), ("ois", "25Y", 0.02620),
        ("ois", "30Y", 0.02560), ("ois", "40Y", 0.02400), ("ois", "50Y", 0.02250),
    ];

    private static readonly (string Kind, string Tenor, double Rate)[] EuriborQuotes =
    [
        ("deposit", "6M", 0.02105), ("fra", "6M", 0.02148), ("fra", "12M", 0.02215), ("swap", "2Y", 0.02390), ("swap", "3Y", 0.02455),
        ("swap", "4Y", 0.02515), ("swap", "5Y", 0.02575), ("swap", "6Y", 0.02635), ("swap", "7Y", 0.02690), ("swap", "8Y", 0.02745),
        ("swap", "9Y", 0.02790), ("swap", "10Y", 0.02830), ("swap", "12Y", 0.02890), ("swap", "15Y", 0.02930), ("swap", "20Y", 0.02945),
        ("swap", "25Y", 0.02905), ("swap", "30Y", 0.02845), ("swap", "40Y", 0.02680), ("swap", "50Y", 0.02510),
    ];

    private static readonly (string Kind, string Tenor, double Rate)[] BasisQuotes =
    [
        ("deposit", "3M", 0.02050), ("basis", "1Y", 0.00095), ("basis", "2Y", 0.00090), ("basis", "3Y", 0.00085), ("basis", "4Y", 0.00080),
        ("basis", "5Y", 0.00075), ("basis", "7Y", 0.00070), ("basis", "10Y", 0.00060), ("basis", "12Y", 0.00055), ("basis", "15Y", 0.00050),
        ("basis", "20Y", 0.00045), ("basis", "30Y", 0.00040), ("basis", "40Y", 0.00035), ("basis", "50Y", 0.00030),
    ];

    private static CurveInterpolation Interp(string name) => name switch
    {
        "LinearZero" => CurveInterpolation.LinearZero,
        "MonotoneCubicZero" => CurveInterpolation.MonotoneCubicZero,
        _ => CurveInterpolation.LogLinearDiscount,
    };

    private static PiecewiseYieldCurveBuilder NewBuilder(DateOnly trade, string interpolation) =>
        new PiecewiseYieldCurveBuilder(trade, DayCounter.Actual365Fixed).WithInterpolation(Interp(interpolation));

    private static InterpolatedDiscountCurve Estr(DateOnly trade, string interpolation)
    {
        var estr = OvernightIndex.Estr();
        var builder = NewBuilder(trade, interpolation);
        foreach (var (kind, tenor, rate) in EstrQuotes)
            builder.Add(kind == "deposit"
                ? Deposit.FromTenor(trade, Period.Parse(tenor), estr.FixingCalendar, 0, BusinessDayConvention.Following)
                : OisSwap.FromTenor(trade, Period.Parse(tenor), estr, OisConventions.EstrOis), rate);
        return builder.Build();
    }

    // Euribor conventions of QuantLib (euriborEOM): month- and year-based tenors roll end-of-month.
    private static ICurveInstrument Euribor6M(DateOnly trade, string kind, string tenor) => kind switch
    {
        "deposit" => Deposit.FromTenor(trade, Period.Parse(tenor), TargetCalendar.Instance, 2, BusinessDayConvention.ModifiedFollowing,
            DayCounter.Actual360, true),
        "fra" => ForwardRateAgreement.FromTenors(trade, Period.Parse(tenor), Period.Parse("6M"), TargetCalendar.Instance, 2,
            BusinessDayConvention.ModifiedFollowing, DayCounter.Actual360, true),
        _ => VanillaSwap.FromTenor(trade, Period.Parse(tenor), SwapConventions.EurSixMonth),
    };

    private static (BootstrapResult Result, List<(ICurveInstrument Instrument, double Quote)> Inputs) Euribor6MCurve(
        DateOnly trade, string interpolation, IYieldCurve discount)
    {
        var builder = NewBuilder(trade, interpolation).WithDiscountCurve(discount);
        var inputs = new List<(ICurveInstrument, double)>();
        foreach (var (kind, tenor, rate) in EuriborQuotes)
        {
            var instrument = Euribor6M(trade, kind, tenor);
            builder.Add(instrument, rate);
            inputs.Add((instrument, rate));
        }
        return (builder.Bootstrap(), inputs);
    }

    private static (BootstrapResult Result, List<(ICurveInstrument Instrument, double Quote)> Inputs) Euribor3MCurve(
        DateOnly trade, string interpolation, IYieldCurve discount, IYieldCurve curve6M)
    {
        var builder = NewBuilder(trade, interpolation).WithDiscountCurve(discount);
        var inputs = new List<(ICurveInstrument, double)>();
        foreach (var (kind, tenor, rate) in BasisQuotes)
        {
            ICurveInstrument instrument = kind == "deposit"
                ? Deposit.FromTenor(trade, Period.Parse(tenor), TargetCalendar.Instance, 2, BusinessDayConvention.ModifiedFollowing,
                    DayCounter.Actual360, true)
                : TenorBasisSwap.FromTenor(trade, Period.Parse(tenor), curve6M, SwapConventions.EurSixMonth);
            builder.Add(instrument, rate);
            inputs.Add((instrument, rate));
        }
        return (builder.Bootstrap(), inputs);
    }

    private static string[] Iso(IEnumerable<DateOnly> dates) => dates.Select(d => d.ToString("yyyy-MM-dd")).ToArray();

    // ---------------------------------------------------------------- the 6M forecast curve against QuantLib

    // Pillars are QuantLib's (Pillar::LastRelevantDate): deposit and FRA at the index maturity (EOM rolled), swap at the last
    // accrual end, which equals its last payment date and the end of its last fixing period.
    [Theory]
    [InlineData("LogLinearDiscount")]
    [InlineData("LinearZero")]
    public void Euribor6MCurveMatchesQuantLib(string interpolation)
    {
        var estr = Estr(Trade, interpolation);
        var (result, inputs) = Euribor6MCurve(Trade, interpolation, estr);
        var curve = result.Curve;
        var pillarDf = interpolation == "LinearZero" ? MultiCurveReferenceData.Euribor6MLinearZeroPillarDf : MultiCurveReferenceData.Euribor6MLogLinearDiscountPillarDf;
        var probeDf = interpolation == "LinearZero" ? MultiCurveReferenceData.Euribor6MLinearZeroProbeDf : MultiCurveReferenceData.Euribor6MLogLinearDiscountProbeDf;
        Assert.Equal(MultiCurveReferenceData.Euribor6MPillars, Iso(curve.PillarDates!));
        for (var i = 0; i < pillarDf.Length; i++)
            Assert.Equal(pillarDf[i], curve.DiscountFactor(D.Of(MultiCurveReferenceData.Euribor6MPillars[i])), pillarDf[i] * 1e-10);
        for (var i = 0; i < probeDf.Length; i++)
            Assert.Equal(probeDf[i], curve.DiscountFactor(Trade.AddDays(MultiCurveReferenceData.ProbeDays[i])), probeDf[i] * 1e-10);
        Assert.True(result.MaxRepricingError <= 1e-12, $"repricing {result.MaxRepricingError:E2}");
        Assert.Equal(1, result.Passes);
        foreach (var (instrument, quote) in inputs)
            Assert.Equal(quote, instrument.ImpliedRate(estr, curve), 1e-12);
    }

    [Fact]
    public void DiscountCurveOfTheForecastCurveIsQuantLibsToo()
    {
        // Sanity of the baseline: the EStr curve the forecast curve is discounted on is the single-curve OIS bootstrap of QuantLib.
        var estr = Estr(Trade, "LogLinearDiscount");
        for (var i = 0; i < MultiCurveReferenceData.ProbeDays.Length; i++)
        {
            var expected = MultiCurveReferenceData.EStrLogLinearDiscountProbeDf[i];
            Assert.Equal(expected, estr.DiscountFactor(Trade.AddDays(MultiCurveReferenceData.ProbeDays[i])), expected * 1e-10);
        }
    }

    // Dual-curve par rate and NPV of spot- and forward-starting swaps off the pillars, priced like QuantLib's MakeVanillaSwap with
    // Euribor6M(forecast curve) and DiscountingSwapEngine(EStr curve), including a forward start that QuantLib rolls Following.
    [Fact]
    public void DualCurveSwapsMatchQuantLib()
    {
        var estr = Estr(Trade, "LogLinearDiscount");
        var curve = Euribor6MCurve(Trade, "LogLinearDiscount", estr).Result.Curve;
        for (var i = 0; i < MultiCurveReferenceData.SwapTenors.Length; i++)
        {
            var swap = VanillaSwap.FromForwardTenor(Trade, Period.Parse(MultiCurveReferenceData.SwapForwards[i]),
                Period.Parse(MultiCurveReferenceData.SwapTenors[i]), SwapConventions.EurSixMonth, 0.03, 0.0, 1_000_000);
            var label = $"{MultiCurveReferenceData.SwapForwards[i]} x {MultiCurveReferenceData.SwapTenors[i]}";
            Assert.True(D.Of(MultiCurveReferenceData.SwapStarts[i]) == swap.StartDate, $"{label} start {swap.StartDate}");
            Assert.True(D.Of(MultiCurveReferenceData.SwapEnds[i]) == swap.MaturityDate, $"{label} end {swap.MaturityDate}");
            Assert.Equal(MultiCurveReferenceData.SwapParRates[i], swap.ParRate(estr, curve), 1e-9);
            Assert.Equal(MultiCurveReferenceData.SwapNpvs[i] / 1e6, swap.Npv(estr, curve) / 1e6, 1e-10);
        }
    }

    // ---------------------------------------------------------------- end-of-month and forward-start dates

    // 2025-06-26: the spot date is 2025-06-30, the last business day of June. The Euribor deposit and FRAs roll end-of-month (QuantLib's
    // Euribor index), the swaps do not; the pillars are those of QuantLib's helpers.
    [Fact]
    public void PillarsMatchQuantLibWhenTheSpotDateIsTheLastBusinessDayOfTheMonth()
    {
        var trade = D.Of("2025-06-26");
        var estr = Estr(trade, "LogLinearDiscount");
        var curve6M = Euribor6MCurve(trade, "LogLinearDiscount", estr).Result.Curve;
        Assert.Equal(MultiCurveReferenceData.EomEuribor6MPillars, Iso(curve6M.PillarDates!));
        var curve3M = Euribor3MCurve(trade, "LogLinearDiscount", estr, curve6M).Result.Curve;
        Assert.Equal(MultiCurveReferenceData.EomEuribor3MPillars, Iso(curve3M.PillarDates!));
    }

    // QuantLib's Euribor index rolls end-of-month from a start date that is the last BUSINESS day of its month, not only from a calendar
    // month end: the spot date 2025-11-28 (Friday, the 30th being a Sunday) plus 6M is 2026-05-29, the last business day of May, and not
    // 2026-05-28. Expected dates are QuantLib 1.44 helper pillar dates (DepositRateHelper / FraRateHelper with Euribor6M), trade dates
    // found by the 511-day scan of tools/QuantLibParity (area multicurve).
    [Theory]
    [InlineData("2025-11-26", "deposit", "6M", "2026-05-29")]
    [InlineData("2026-01-28", "deposit", "6M", "2026-07-31")]
    [InlineData("2026-02-25", "deposit", "6M", "2026-08-31")]
    [InlineData("2025-05-27", "fra", "6M", "2026-05-29")]
    [InlineData("2025-01-29", "fra", "12M", "2026-07-31")]
    [InlineData("2025-02-25", "fra", "12M", "2026-08-31")]
    [InlineData("2025-09-17", "deposit", "6M", "2026-03-19")]
    public void EuriborDepositAndFraRollEndOfMonthLikeQuantLib(string trade, string kind, string tenor, string expectedPillar) =>
        Assert.Equal(D.Of(expectedPillar), Euribor6M(D.Of(trade), kind, tenor).MaturityDate);

    // QuantLib's MakeVanillaSwap adds the forward start to the spot date as a plain period and rolls it Following: a 5Y forward start
    // from 2025-06-30 is Sunday 2030-06-30, which moves to Monday 2030-07-01 (ModifiedFollowing would have given Friday 2030-06-28).
    [Fact]
    public void ForwardStartIsRolledFollowingLikeQuantLib()
    {
        var trade = D.Of("2025-06-26");
        for (var i = 0; i < MultiCurveReferenceData.SwapTenors.Length; i++)
        {
            var swap = VanillaSwap.FromForwardTenor(trade, Period.Parse(MultiCurveReferenceData.SwapForwards[i]),
                Period.Parse(MultiCurveReferenceData.SwapTenors[i]), SwapConventions.EurSixMonth);
            Assert.Equal(MultiCurveReferenceData.EomSwapStarts[i], swap.StartDate.ToString("yyyy-MM-dd"));
        }
    }

    // ---------------------------------------------------------------- the 3M curve and the basis swaps against QuantLib

    [Theory]
    [InlineData("LogLinearDiscount")]
    [InlineData("LinearZero")]
    public void Euribor3MCurveMatchesQuantLib(string interpolation)
    {
        var estr = Estr(Trade, interpolation);
        var curve6M = Euribor6MCurve(Trade, interpolation, estr).Result.Curve;
        var (result, inputs) = Euribor3MCurve(Trade, interpolation, estr, curve6M);
        var curve = result.Curve;
        var pillarDf = interpolation == "LinearZero" ? MultiCurveReferenceData.Euribor3MLinearZeroPillarDf : MultiCurveReferenceData.Euribor3MLogLinearDiscountPillarDf;
        var probeDf = interpolation == "LinearZero" ? MultiCurveReferenceData.Euribor3MLinearZeroProbeDf : MultiCurveReferenceData.Euribor3MLogLinearDiscountProbeDf;
        Assert.Equal(MultiCurveReferenceData.Euribor3MPillars, Iso(curve.PillarDates!));
        for (var i = 0; i < pillarDf.Length; i++)
            Assert.Equal(pillarDf[i], curve.DiscountFactor(D.Of(MultiCurveReferenceData.Euribor3MPillars[i])), pillarDf[i] * 1e-10);
        for (var i = 0; i < probeDf.Length; i++)
            Assert.Equal(probeDf[i], curve.DiscountFactor(Trade.AddDays(MultiCurveReferenceData.ProbeDays[i])), probeDf[i] * 1e-10);
        Assert.True(result.MaxRepricingError <= 1e-12, $"repricing {result.MaxRepricingError:E2}");
        foreach (var (instrument, quote) in inputs)
            Assert.Equal(quote, instrument.ImpliedRate(estr, curve), 1e-12);
    }

    [Fact]
    public void OffPillarBasisSwapsMatchQuantLib()
    {
        var estr = Estr(Trade, "LogLinearDiscount");
        var curve6M = Euribor6MCurve(Trade, "LogLinearDiscount", estr).Result.Curve;
        var curve3M = Euribor3MCurve(Trade, "LogLinearDiscount", estr, curve6M).Result.Curve;
        for (var i = 0; i < MultiCurveReferenceData.BasisTenors.Length; i++)
        {
            var swap = TenorBasisSwap.FromTenor(Trade, Period.Parse(MultiCurveReferenceData.BasisTenors[i]), curve6M, SwapConventions.EurSixMonth);
            Assert.Equal(MultiCurveReferenceData.BasisParSpreads[i], swap.ParSpread(estr, curve3M), 1e-9);
        }
    }

    // ---------------------------------------------------------------- properties

    // With the single-curve bootstrap as discount curve, the dual-curve bootstrap of the same instruments returns that curve: the
    // par rate of a swap on (P, P) is the single-curve par rate, and a deposit or an FRA never looks at the discount curve.
    [Theory]
    [InlineData("LogLinearDiscount")]
    [InlineData("LinearZero")]
    public void DiscountEqualToForecastReproducesTheSingleCurve(string interpolation)
    {
        var quotes = BootstrapTests.EurQuotes();
        var single = BootstrapTests.Builder(interpolation, quotes).Build();
        var dual = BootstrapTests.Builder(interpolation, quotes).WithDiscountCurve(single).Bootstrap();
        Assert.Equal(single.PillarDates!, dual.Curve.PillarDates!);
        for (var i = 0; i < single.DiscountFactors.Count; i++)
            Assert.Equal(single.DiscountFactors[i], dual.Curve.DiscountFactors[i], 1e-12);
        Assert.True(dual.MaxRepricingError <= 1e-12);
    }

    [Fact]
    public void WithoutADiscountCurveNothingChanges()
    {
        var quotes = BootstrapTests.EurQuotes();
        var builder = BootstrapTests.Builder("LogLinearDiscount", quotes);
        Assert.Null(builder.DiscountCurve);
        var before = builder.Bootstrap();
        // The dual-curve call with one curve on both sides is the single-curve value.
        foreach (var (instrument, _) in quotes)
            Assert.Equal(instrument.ImpliedRate(before.Curve), instrument.ImpliedRate(before.Curve, before.Curve), 1e-15);
        Assert.True(before.MaxRepricingError <= 1e-10);
    }

    [Theory]
    [InlineData("LogLinearDiscount")]
    [InlineData("LinearZero")]
    public void EveryInputInstrumentIsRepricedOnTheTwoCurves(string interpolation)
    {
        var estr = Estr(Trade, interpolation);
        var (result6, inputs6) = Euribor6MCurve(Trade, interpolation, estr);
        Assert.True(result6.MaxRepricingError <= 1e-12, $"6M {result6.MaxRepricingError:E2}");
        foreach (var (instrument, quote) in inputs6)
            Assert.True(Math.Abs(instrument.ImpliedRate(estr, result6.Curve) - quote) <= 1e-12, $"{instrument.MaturityDate}");
        var (result3, inputs3) = Euribor3MCurve(Trade, interpolation, estr, result6.Curve);
        Assert.True(result3.MaxRepricingError <= 1e-12, $"3M {result3.MaxRepricingError:E2}");
        foreach (var (instrument, quote) in inputs3)
            Assert.True(Math.Abs(instrument.ImpliedRate(estr, result3.Curve) - quote) <= 1e-12, $"{instrument.MaturityDate}");
    }

    // A non-local interpolation makes a pillar move the whole curve: the global iteration of the bootstrap applies to the forecast curve
    // too, on a fixed (here also cubic) discount curve, and the instruments are repriced on the final curves.
    [Fact]
    public void MonotoneCubicForecastCurveConvergesAndRepricesEveryInstrument()
    {
        var estr = Estr(Trade, "MonotoneCubicZero");
        var (result6, inputs6) = Euribor6MCurve(Trade, "MonotoneCubicZero", estr);
        Assert.True(result6.Passes > 1);
        Assert.True(result6.MaxRepricingError <= 1e-10, $"6M {result6.MaxRepricingError:E2}");
        foreach (var (instrument, quote) in inputs6)
            Assert.True(Math.Abs(instrument.ImpliedRate(estr, result6.Curve) - quote) <= 1e-10, $"{instrument.MaturityDate}");
        var (result3, _) = Euribor3MCurve(Trade, "MonotoneCubicZero", estr, result6.Curve);
        Assert.True(result3.MaxRepricingError <= 1e-10, $"3M {result3.MaxRepricingError:E2}");
    }

    // A deposit and an FRA are forward rates of the projection curve alone: the default dual-curve implementation ignores the
    // discount curve, whatever it is (and an instrument that overrides it does not).
    [Fact]
    public void DepositAndFraImpliedRateIgnoreTheDiscountCurve()
    {
        var forecast = new FlatForward(Trade, 0.025, DayCounter.Actual365Fixed);
        var low = new FlatForward(Trade, 0.001, DayCounter.Actual365Fixed);
        var high = new FlatForward(Trade, 0.08, DayCounter.Actual365Fixed);
        foreach (var instrument in new[] { Euribor6M(Trade, "deposit", "6M"), Euribor6M(Trade, "fra", "6M") })
        {
            Assert.Equal(instrument.ImpliedRate(forecast), instrument.ImpliedRate(low, forecast));
            Assert.Equal(instrument.ImpliedRate(forecast), instrument.ImpliedRate(high, forecast));
        }
        var swap = VanillaSwap.FromTenor(Trade, Period.Parse("5Y"), SwapConventions.EurSixMonth);
        var asInstrument = (ICurveInstrument)swap;
        Assert.Equal(swap.ParRate(low, forecast), asInstrument.ImpliedRate(low, forecast));
        Assert.NotEqual(asInstrument.ImpliedRate(low, forecast), asInstrument.ImpliedRate(high, forecast));
        Assert.Equal(swap.ParRate(forecast), asInstrument.ImpliedRate(forecast));
        var ois = OisSwap.FromTenor(Trade, Period.Parse("2Y"), OvernightIndex.Estr(), OisConventions.EstrOis);
        Assert.Equal(ois.ParRate(low, forecast), ((ICurveInstrument)ois).ImpliedRate(low, forecast));
        Assert.Equal(ois.ImpliedRate(forecast), ((ICurveInstrument)ois).ImpliedRate(forecast));
    }

    // The floating leg and the fixed leg of a swap with one period each are paid on the same date, so the discount curve cancels:
    // par rate = simple forward x floating accrual / fixed accrual, whatever the discount curve is.
    [Fact]
    public void OnePeriodSwapParRateDoesNotDependOnTheDiscountCurve()
    {
        var forecast = new FlatForward(Trade, 0.025, DayCounter.Actual365Fixed);
        var discount = new FlatForward(Trade, 0.012, DayCounter.Actual365Fixed);
        var swap = VanillaSwap.FromTenor(Trade, Period.Parse("6M"), SwapConventions.EurSixMonth);
        var period = swap.FloatingPeriods.Single();
        var forward = (forecast.DiscountFactor(period.Start) / forecast.DiscountFactor(period.End) - 1.0) / period.YearFraction;
        var expected = forward * period.YearFraction / swap.FixedPeriods.Single().YearFraction;
        Assert.Equal(expected, ((ICurveInstrument)swap).ImpliedRate(discount, forecast), 1e-13);
    }

    // Two identical legs: a basis swap whose spread curve is its reference curve is worth nothing without spread (both floating legs
    // telescope on the same dates only when the schedules coincide, so use equal frequencies), and its NPV is the spread annuity.
    [Fact]
    public void BasisSwapOnTheSameCurveHasZeroParSpreadAndTheSpreadAnnuityAsValue()
    {
        var curve = new FlatForward(Trade, 0.03, DayCounter.Actual365Fixed);
        var discount = new FlatForward(Trade, 0.02, DayCounter.Actual365Fixed);
        var swap = TenorBasisSwap.FromTenor(Trade, Period.Parse("5Y"), curve, SwapConventions.EurSixMonth, Frequency.Semiannual,
            Frequency.Semiannual, 0.001, 1_000_000);
        Assert.Equal(0.0, swap.ParSpread(discount, curve), 14);
        Assert.Equal(1_000_000 * 0.001 * swap.SpreadLegAnnuity(discount), swap.Npv(discount, curve), 8);
        // The NPV is zero at the par spread of a different spread curve.
        var other = new FlatForward(Trade, 0.028, DayCounter.Actual365Fixed);
        var par = swap.ParSpread(discount, other);
        var atPar = TenorBasisSwap.FromTenor(Trade, Period.Parse("5Y"), curve, SwapConventions.EurSixMonth, Frequency.Semiannual,
            Frequency.Semiannual, par, 1_000_000);
        Assert.Equal(0.0, atPar.Npv(discount, other), 7);
        Assert.True(par > 0.0);
    }

    // ---------------------------------------------------------------- validation

    [Fact]
    public void WithDiscountCurveValidatesItsArgument()
    {
        var builder = new PiecewiseYieldCurveBuilder(Trade, DayCounter.Actual365Fixed);
        Assert.Throws<ArgumentNullException>(() => builder.WithDiscountCurve(null!));
        var other = new FlatForward(Trade.AddDays(1), 0.02, DayCounter.Actual365Fixed);
        var e = Assert.Throws<ArgumentException>(() => builder.WithDiscountCurve(other));
        Assert.Contains("reference date", e.Message);
        Assert.Null(builder.DiscountCurve);
        var ok = new FlatForward(Trade, 0.02, DayCounter.Actual365Fixed);
        Assert.Same(builder, builder.WithDiscountCurve(ok));
        Assert.Same(ok, builder.DiscountCurve);
    }

    [Fact]
    public void BasisSwapValidatesItsArguments()
    {
        var curve = new FlatForward(Trade, 0.03, DayCounter.Actual365Fixed);
        Assert.Throws<ArgumentNullException>(() => TenorBasisSwap.FromTenor(Trade, Period.Parse("5Y"), null!, SwapConventions.EurSixMonth));
        Assert.Throws<ArgumentNullException>(() => TenorBasisSwap.FromTenor(Trade, Period.Parse("5Y"), curve, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TenorBasisSwap.FromTenor(Trade, Period.Parse("5Y"), curve, SwapConventions.EurSixMonth, spread: double.NaN));
    }

    [Fact]
    public void BasisSwapDatesAreThoseOfTheTwoLegs()
    {
        var curve = new FlatForward(Trade, 0.03, DayCounter.Actual365Fixed);
        var swap = TenorBasisSwap.FromTenor(Trade, Period.Parse("2Y"), curve, SwapConventions.EurSixMonth);
        Assert.Equal(8, swap.SpreadLegPeriods.Count);
        Assert.Equal(4, swap.ReferenceLegPeriods.Count);
        Assert.Equal(D.Of("2025-09-19"), swap.StartDate);
        Assert.Equal(D.Of("2027-09-20"), swap.MaturityDate);
        Assert.Same(curve, swap.ReferenceCurve);
    }
}
