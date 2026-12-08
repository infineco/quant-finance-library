using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace InFine.QuantFinance.Market.Tests;

public class OisSwapTests
{
    // QuantLib date serial number = DayNumber - 693593 (2025-09-17 is 45917).
    private const int SerialOffset = 693593;

    private static OvernightIndex NewIndex(string name) => name == "SOFR" ? OvernightIndex.Sofr() : OvernightIndex.Estr();

    private static OisConventions ConventionsOf(string name, int lookback = 0, bool shift = false) =>
        (name == "SOFR" ? OisConventions.SofrOis : OisConventions.EstrOis) with { LookbackDays = lookback, ObservationShift = shift };

    // The reference curve of the QuantLib cases: log-linear on discount factors through the pillars of OisReferenceData.
    private static InterpolatedDiscountCurve CurveAt(DateOnly reference) =>
        new(reference, DayCounter.Actual365Fixed, OisReferenceData.CurveDays.Select(d => reference.AddDays(d)).ToArray(),
            OisReferenceData.CurveDiscountFactors, CurveInterpolation.LogLinearDiscount);

    // The fixing history of the QuantLib cases, see OisReferenceData.
    private static void FillHistory(OvernightIndex index, DateOnly valuation, int mode)
    {
        for (var d = new DateOnly(2023, 1, 2); d < valuation || (mode == 2 && d == valuation); d = d.AddDays(1))
        {
            if (!index.FixingCalendar.IsBusinessDay(d)) continue;
            var serial = d.DayNumber - SerialOffset;
            index.AddFixing(d, 0.025 + 0.0003 * ((serial % 7) - 3) + 0.00001 * ((serial / 7) % 5));
        }
    }

    public static IEnumerable<object[]> DateCaseIds => Enumerable.Range(0, OisReferenceData.Dates.Length).Select(i => new object[] { i });

    public static IEnumerable<object[]> PricingCaseIds => Enumerable.Range(0, OisReferenceData.Pricing.Length).Select(i => new object[] { i });

    // ---------------------------------------------------------------- schedules against QuantLib's MakeOIS

    // Exact: every start, accrual end, accrual period and payment date of both legs equals QuantLib's. The cases cover the
    // end-of-month rule when the spot date is the calendar month end (30 April) and when it is only the last business day (30 May:
    // QuantLib rolls the 31 May interior dates, not the 30 May ones), the holiday weeks, forward starts and the 1D tenor.
    [Theory]
    [MemberData(nameof(DateCaseIds))]
    public void SchedulesMatchQuantLib(int caseIndex)
    {
        var c = OisReferenceData.Dates[caseIndex];
        var forward = Period.Parse(c.Forward);
        var tenor = Period.Parse(c.Tenor);
        if (c.Start.Length == 0)
        {
            Assert.ThrowsAny<Exception>(() => OisSwap.FromForwardTenor(D.Of(c.Trade), forward, tenor, NewIndex(c.Index), ConventionsOf(c.Index)));
            return;
        }
        var swap = OisSwap.FromForwardTenor(D.Of(c.Trade), forward, tenor, NewIndex(c.Index), ConventionsOf(c.Index));
        Assert.Equal(D.Of(c.Start), swap.StartDate);
        Assert.Equal(D.Of(c.End), swap.AccrualEndDate);
        Assert.Equal(c.Fixed, swap.FixedLegCashFlows().Select(f => $"{f.AccrualStart:yyyy-MM-dd}|{f.AccrualEnd:yyyy-MM-dd}|{f.PaymentDate:yyyy-MM-dd}").ToArray());
        Assert.Equal(c.Overnight, swap.OvernightCoupons.Select(f => $"{f.AccrualStart:yyyy-MM-dd}|{f.AccrualEnd:yyyy-MM-dd}|{f.PaymentDate:yyyy-MM-dd}").ToArray());
        var lastPayment = D.Of(c.Fixed[^1].Split('|')[2]) > D.Of(c.Overnight[^1].Split('|')[2]) ? D.Of(c.Fixed[^1].Split('|')[2]) : D.Of(c.Overnight[^1].Split('|')[2]);
        Assert.Equal(lastPayment, swap.MaturityDate);
    }

    // ---------------------------------------------------------------- pricing on a curve against QuantLib

    // Tolerances: par rate and par spread 1e-12 absolute (observed 4e-16 on these cases, the daily forwards amplify the 1e-16 rounding
    // of the discount-factor ratios, see OvernightIndexedCouponTests); PV01 1e-12 relative (a sum of discount factors); NPV 1e-5
    // absolute, i.e. 1e-12 on the rate times the notional 1e7 (observed 4e-8).
    [Theory]
    [MemberData(nameof(PricingCaseIds))]
    public void PricingMatchesQuantLib(int caseIndex)
    {
        var c = OisReferenceData.Pricing[caseIndex];
        var valuation = D.Of(c.Valuation);
        var index = NewIndex(c.Index);
        if (c.Kind == "seasoned") FillHistory(index, valuation, c.HistoryMode);
        var swap = Build(c, index, valuation);
        var curve = CurveAt(valuation);
        Assert.Equal(c.ParRate, swap.ParRate(curve), 1e-12);
        Assert.Equal(c.ParRate, swap.ImpliedRate(curve), 1e-12);
        Assert.Equal(c.ParSpread, swap.ParSpread(curve), 1e-12);
        Assert.Equal(c.Pv01, swap.Pv01(curve), c.Pv01 * 1e-12);
        Assert.Equal(c.Npv, swap.Npv(curve), 1e-5);
    }

    private static OisSwap Build(OisPricingCase c, OvernightIndex index, DateOnly valuation)
    {
        var direction = c.Payer ? SwapDirection.Payer : SwapDirection.Receiver;
        var conventions = ConventionsOf(c.Index, c.Lookback, c.Shift);
        return c.Kind == "seasoned"
            ? OisSwap.FromDates(D.Of(c.Start), D.Of(c.End), index, conventions, c.Fixed, 1e7, direction, c.Spread)
            : OisSwap.FromForwardTenor(valuation, Period.Parse(c.Forward), Period.Parse(c.Tenor), index, conventions, c.Fixed, 1e7, direction, c.Spread);
    }

    [Fact]
    public void PricingAgreementSummary()
    {
        double worstRate = 0, worstNpv = 0;
        foreach (var c in OisReferenceData.Pricing)
        {
            var valuation = D.Of(c.Valuation);
            var index = NewIndex(c.Index);
            if (c.Kind == "seasoned") FillHistory(index, valuation, c.HistoryMode);
            var swap = Build(c, index, valuation);
            var curve = CurveAt(valuation);
            worstRate = Math.Max(worstRate, Math.Abs(swap.ParRate(curve) - c.ParRate));
            worstNpv = Math.Max(worstNpv, Math.Abs(swap.Npv(curve) - c.Npv));
        }
        Assert.True(worstRate < 1e-12, $"par rate {worstRate:E2}");
        Assert.True(worstNpv < 1e-5, $"npv {worstNpv:E2}");
    }

    // ---------------------------------------------------------------- bootstrap against QuantLib

    private static (PiecewiseYieldCurveBuilder Builder, List<(ICurveInstrument Instrument, double Quote)> Inputs) BuilderOf(
        string name, (string Kind, string Tenor, double Rate)[] quotes, CurveInterpolation interpolation)
    {
        var trade = D.Of("2025-09-17");
        var index = NewIndex(name);
        var builder = new PiecewiseYieldCurveBuilder(trade, DayCounter.Actual365Fixed).WithInterpolation(interpolation);
        var inputs = new List<(ICurveInstrument, double)>();
        foreach (var (kind, tenor, rate) in quotes)
        {
            ICurveInstrument instrument = kind == "deposit"
                ? Deposit.FromTenor(trade, Period.Parse(tenor), index.FixingCalendar, 0, BusinessDayConvention.Following)
                : OisSwap.FromTenor(trade, Period.Parse(tenor), index, ConventionsOf(name));
            builder.Add(instrument, rate);
            inputs.Add((instrument, rate));
        }
        return (builder, inputs);
    }

    // Tolerances: discount factors 1e-10 relative. Both libraries solve each pillar to better than 1e-12 on the quote (QuantLib's
    // default bootstrap accuracy), which moves a discount factor by (1e-12 x duration) <= 1e-11; the observed worst case is
    // 6e-12 (LinearZero) and 5e-13 (LogLinearDiscount). The repricing check is InFine's own: 1e-12 on every quote.
    [Theory]
    [InlineData("ESTR", "LogLinearDiscount")]
    [InlineData("ESTR", "LinearZero")]
    [InlineData("SOFR", "LogLinearDiscount")]
    [InlineData("SOFR", "LinearZero")]
    public void BootstrapMatchesQuantLib(string name, string interpolationName)
    {
        var interpolation = interpolationName == "LinearZero" ? CurveInterpolation.LinearZero : CurveInterpolation.LogLinearDiscount;
        var quotes = name == "SOFR" ? OisReferenceData.SofrQuotes : OisReferenceData.EstrQuotes;
        var (builder, inputs) = BuilderOf(name, quotes, interpolation);
        var result = builder.Bootstrap();
        var curve = result.Curve;
        var pillars = name == "SOFR" ? OisReferenceData.SofrPillars : OisReferenceData.EstrPillars;
        var pillarDf = (name, interpolationName) switch
        {
            ("ESTR", "LinearZero") => OisReferenceData.EstrLinearZeroPillarDf,
            ("ESTR", _) => OisReferenceData.EstrLogLinearDiscountPillarDf,
            (_, "LinearZero") => OisReferenceData.SofrLinearZeroPillarDf,
            _ => OisReferenceData.SofrLogLinearDiscountPillarDf,
        };
        var probeDf = (name, interpolationName) switch
        {
            ("ESTR", "LinearZero") => OisReferenceData.EstrLinearZeroProbeDf,
            ("ESTR", _) => OisReferenceData.EstrLogLinearDiscountProbeDf,
            (_, "LinearZero") => OisReferenceData.SofrLinearZeroProbeDf,
            _ => OisReferenceData.SofrLogLinearDiscountProbeDf,
        };

        // QuantLib's pillar is the last relevant date: the last payment date, one or two business days after the maturity.
        Assert.Equal(pillars, curve.PillarDates!.Select(d => d.ToString("yyyy-MM-dd")).ToArray());
        for (var i = 0; i < pillars.Length; i++)
            Assert.Equal(pillarDf[i], curve.DiscountFactor(D.Of(pillars[i])), pillarDf[i] * 1e-10);
        var trade = D.Of("2025-09-17");
        var probes = new[] { 3, 10, 45, 100, 400, 1000, 2500, 6000, 12000, 20000 };
        for (var i = 0; i < probes.Length; i++)
            Assert.Equal(probeDf[i], curve.DiscountFactor(trade.AddDays(probes[i])), probeDf[i] * 1e-10);

        Assert.True(result.MaxRepricingError <= 1e-12, $"repricing {result.MaxRepricingError:E2}");
        foreach (var (instrument, quote) in inputs)
            Assert.Equal(quote, instrument.ImpliedRate(curve), 1e-12);
    }

    // ---------------------------------------------------------------- closed forms and properties

    // One period, payment lag 1: both legs are paid on the same date, so the discount curve cancels and the par rate is the
    // simple forward of the forecast curve over the accrual period, whatever the discount curve is.
    [Fact]
    public void SinglePeriodParRateIsTheSimpleForwardOnTheForecastCurve()
    {
        var trade = D.Of("2025-09-17");
        var forecast = CurveAt(trade);
        var discount = new FlatForward(trade, 0.011, DayCounter.Actual365Fixed);
        foreach (var (name, tenor) in new[] { "ESTR", "SOFR" }.SelectMany(n => new[] { "1W", "3M", "1Y" }.Select(t => (n, t))))
        {
            var swap = OisSwap.FromTenor(trade, Period.Parse(tenor), NewIndex(name), ConventionsOf(name), 0.03);
            var coupon = swap.OvernightCoupons.Single();
            var tau = (coupon.AccrualEnd.DayNumber - coupon.AccrualStart.DayNumber) / 360.0;
            var forward = (forecast.DiscountFactor(coupon.AccrualStart) / forecast.DiscountFactor(coupon.AccrualEnd) - 1.0) / tau;
            Assert.Equal(forward, swap.ParRate(discount, forecast), 1e-13);
            Assert.Equal(forward, swap.ParRate(forecast), 1e-13);
        }
    }

    // Annual coupons: par rate = sum (P(s_i) / P(e_i) - 1) P(pay_i) / sum tau_i P(pay_i), written from the dates of the coupons.
    [Fact]
    public void MultiPeriodParRateMatchesTheTelescopedClosedForm()
    {
        var trade = D.Of("2025-09-17");
        var curve = CurveAt(trade);
        var swap = OisSwap.FromTenor(trade, Period.Parse("7Y"), OvernightIndex.Estr(), OisConventions.EstrOis, 0.03);
        double floating = 0, annuity = 0;
        foreach (var coupon in swap.OvernightCoupons)
        {
            floating += (curve.DiscountFactor(coupon.AccrualStart) / curve.DiscountFactor(coupon.AccrualEnd) - 1.0) * curve.DiscountFactor(coupon.PaymentDate);
            annuity += (coupon.AccrualEnd.DayNumber - coupon.AccrualStart.DayNumber) / 360.0 * curve.DiscountFactor(coupon.PaymentDate);
        }
        Assert.Equal(7, swap.OvernightCoupons.Count);
        Assert.Equal(floating / annuity, swap.ParRate(curve), 1e-13);
        Assert.Equal(annuity, swap.FixedLegAnnuity(curve), 1e-13);
    }

    [Fact]
    public void ValueIsZeroAtTheParRateAndMovesByThePv01()
    {
        var trade = D.Of("2025-09-17");
        var curve = CurveAt(trade);
        var index = OvernightIndex.Sofr();
        var atMarket = OisSwap.FromTenor(trade, Period.Parse("5Y"), index, OisConventions.SofrOis, 0.03, 1e8);
        var par = atMarket.ParRate(curve);
        var swap = OisSwap.FromTenor(trade, Period.Parse("5Y"), index, OisConventions.SofrOis, par, 1e8);
        Assert.Equal(0.0, swap.Npv(curve), 1e-5);
        var bumped = OisSwap.FromTenor(trade, Period.Parse("5Y"), index, OisConventions.SofrOis, par + 1e-4, 1e8);
        Assert.Equal(-swap.Pv01(curve), bumped.Npv(curve), 1e-6);
        Assert.True(swap.Pv01(curve) > 0.0);
        var receiver = OisSwap.FromTenor(trade, Period.Parse("5Y"), index, OisConventions.SofrOis, 0.03, 1e8, SwapDirection.Receiver);
        Assert.Equal(-atMarket.Npv(curve), receiver.Npv(curve), 1e-6);
    }

    [Fact]
    public void ParSpreadSetsTheValueToZero()
    {
        var trade = D.Of("2025-09-17");
        var curve = CurveAt(trade);
        var index = OvernightIndex.Estr();
        var swap = OisSwap.FromTenor(trade, Period.Parse("3Y"), index, OisConventions.EstrOis, 0.025, 1e7, SwapDirection.Payer, 0.0007);
        var spread = swap.ParSpread(curve);
        var fair = OisSwap.FromTenor(trade, Period.Parse("3Y"), index, OisConventions.EstrOis, 0.025, 1e7, SwapDirection.Payer, spread);
        Assert.Equal(0.0, fair.Npv(curve), 1e-5);
        // The par spread does not depend on the spread the swap was built with.
        Assert.Equal(spread, fair.ParSpread(curve), 1e-13);
        // And the spread leg is worth spread x annuity: par rate shifts by exactly the spread when the annuities are equal.
        var zero = OisSwap.FromTenor(trade, Period.Parse("3Y"), index, OisConventions.EstrOis, 0.025);
        Assert.Equal(zero.ParRate(curve) + 0.0007 * zero.OvernightLegAnnuity(curve) / zero.FixedLegAnnuity(curve), swap.ParRate(curve), 1e-13);
    }

    // A payment on the valuation date is not part of the value (QuantLib's DiscountingSwapEngine default); one day later it is.
    [Fact]
    public void PaymentsOnTheValuationDateAreExcluded()
    {
        var index = OvernightIndex.Estr();
        FillHistory(index, D.Of("2025-09-17"), 1);
        var swap = OisSwap.FromDates(D.Of("2024-09-17"), D.Of("2025-09-16"), index, OisConventions.EstrOis, 0.02);
        Assert.Equal(D.Of("2025-09-17"), swap.MaturityDate);
        var onTheDate = CurveAt(D.Of("2025-09-17"));
        Assert.Equal(0.0, swap.FixedLegAnnuity(onTheDate));
        Assert.Equal(0.0, swap.OvernightLegAnnuity(onTheDate));
        Assert.Equal(0.0, swap.Npv(onTheDate));
        var dayBefore = CurveAt(D.Of("2025-09-16"));
        Assert.True(swap.FixedLegAnnuity(dayBefore) > 0.0);
        Assert.True(swap.OvernightLegAnnuity(dayBefore) > 0.0);
    }

    [Fact]
    public void ASeasonedSwapNeedsItsPastFixingsAndNamesTheMissingDate()
    {
        var index = OvernightIndex.Estr();
        var swap = OisSwap.FromDates(D.Of("2025-03-20"), D.Of("2026-03-20"), index, OisConventions.EstrOis, 0.02);
        var curve = CurveAt(D.Of("2025-09-17"));
        var e = Assert.Throws<InvalidOperationException>(() => swap.Npv(curve));
        Assert.Contains("2025-03-20", e.Message);
        FillHistory(index, D.Of("2025-09-17"), 1);
        Assert.True(double.IsFinite(swap.Npv(curve)));
        // The cash flows list the coupon: compounded rate seen from the valuation date, amounts for the notional.
        var flows = swap.OvernightLegCashFlows(curve);
        Assert.Single(flows);
        Assert.Equal(swap.OvernightCoupons[0].Rate(curve, curve.ReferenceDate), flows[0].Rate, 0.0);
        Assert.Equal(flows[0].Rate * flows[0].YearFraction, flows[0].Amount, 1e-15);
        Assert.Equal(D.Of("2026-03-23"), flows[0].PaymentDate);
        var fixedFlow = Assert.Single(swap.FixedLegCashFlows());
        Assert.Equal(0.02 * fixedFlow.YearFraction, fixedFlow.Amount, 1e-15);
    }

    [Fact]
    public void ConventionPresetsAreTheMarketOnes()
    {
        var estr = OisConventions.EstrOis;
        Assert.Equal((2, 1, BusinessDayConvention.ModifiedFollowing, Frequency.Annual, Frequency.Annual), (estr.SpotLag, estr.PaymentLagDays, estr.Convention, estr.FixedFrequency, estr.OvernightFrequency));
        Assert.Null(estr.EndOfMonth);
        var sofr = OisConventions.SofrOis;
        Assert.Equal((2, 2, BusinessDayConvention.ModifiedFollowing, Frequency.Annual, Frequency.Annual), (sofr.SpotLag, sofr.PaymentLagDays, sofr.Convention, sofr.FixedFrequency, sofr.OvernightFrequency));
        // Fixed leg on the index day counter (Actual/360) unless told otherwise.
        var swap = OisSwap.FromTenor(D.Of("2025-09-17"), Period.Parse("1Y"), OvernightIndex.Sofr(), sofr, 0.04);
        Assert.Same(DayCounter.Actual360, swap.FixedDayCounter);
        Assert.Equal(367.0 / 360.0, swap.FixedPeriods.Sum(p => p.YearFraction), 1e-15); // 2025-09-19 to Monday 2026-09-21
    }

    [Fact]
    public void ExplicitEndOfMonthOverridesTheDefaultRule()
    {
        // Spot date 2025-04-30 (month end): the rule is on by default and gives the 31 October interior date; off, the 30th.
        var on = OisSwap.FromTenor(D.Of("2025-04-28"), Period.Parse("18M"), OvernightIndex.Estr(), OisConventions.EstrOis);
        var off = OisSwap.FromTenor(D.Of("2025-04-28"), Period.Parse("18M"), OvernightIndex.Estr(), OisConventions.EstrOis with { EndOfMonth = false });
        Assert.Equal(D.Of("2025-10-31"), on.OvernightCoupons[0].AccrualEnd);
        Assert.Equal(D.Of("2025-10-30"), off.OvernightCoupons[0].AccrualEnd);
        Assert.Equal(D.Of("2026-10-30"), on.AccrualEndDate);
        Assert.Equal(D.Of("2026-10-30"), off.AccrualEndDate);
    }

    [Fact]
    public void InvalidArgumentsAreRejected()
    {
        var index = OvernightIndex.Estr();
        var trade = D.Of("2025-09-17");
        Assert.Throws<ArgumentNullException>(() => OisSwap.FromTenor(trade, Period.Parse("1Y"), null!, OisConventions.EstrOis));
        Assert.Throws<ArgumentNullException>(() => OisSwap.FromTenor(trade, Period.Parse("1Y"), index, null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => OisSwap.FromTenor(trade, Period.Parse("1Y"), index, OisConventions.EstrOis with { PaymentLagDays = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => OisSwap.FromTenor(trade, Period.Parse("1Y"), index, OisConventions.EstrOis, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => OisSwap.FromTenor(trade, Period.Parse("1Y"), index, OisConventions.EstrOis, 0.01, 1.0, (SwapDirection)7));
        var swap = OisSwap.FromTenor(trade, Period.Parse("1Y"), index, OisConventions.EstrOis);
        Assert.Throws<ArgumentNullException>(() => swap.Npv(null!, CurveAt(trade)));
        Assert.Throws<ArgumentNullException>(() => swap.Npv(CurveAt(trade), null!));
        Assert.Throws<ArgumentNullException>(() => swap.FixedLegAnnuity(null!));
    }

    // A zero payment lag rolls the end of each period with the payment convention instead of moving it by business days.
    [Fact]
    public void ZeroPaymentLagPaysOnTheAdjustedPeriodEnd()
    {
        var swap = OisSwap.FromTenor(D.Of("2025-09-17"), Period.Parse("2Y"), OvernightIndex.Estr(), OisConventions.EstrOis with { PaymentLagDays = 0 });
        for (var i = 0; i < swap.FixedPeriods.Count; i++)
        {
            Assert.Equal(swap.FixedPeriods[i].End, swap.FixedPaymentDates[i]);
            Assert.Equal(swap.OvernightCoupons[i].AccrualEnd, swap.OvernightCoupons[i].PaymentDate);
        }
        Assert.Equal(swap.AccrualEndDate, swap.MaturityDate);
    }
}
