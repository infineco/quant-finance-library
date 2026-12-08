using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace InFine.QuantFinance.Market.Tests;

public class OvernightIndexedCouponTests
{
    private const double Notional = 1e6;
    private readonly ITestOutputHelper _output;

    public OvernightIndexedCouponTests(ITestOutputHelper output) => _output = output;

    public static IEnumerable<object[]> CaseIds => OvernightCouponReferenceData.Cases.Select(c => new object[] { c.Id });

    private static OvernightIndex NewIndex(string name) => name == "SOFR" ? OvernightIndex.Sofr() : OvernightIndex.Estr();

    // The history of the QuantLib reference cases (see OvernightCouponCase): 0.0525 + 0.0001 * ((DayNumber % 7) - 3) on
    // every business day from 2023-11-01 up to the valuation date (included only in mode 2).
    private static void FillHistory(OvernightIndex index, DateOnly valuation, int mode)
    {
        for (var d = new DateOnly(2023, 11, 1); d <= valuation; d = d.AddDays(1))
        {
            if (d == valuation && mode != 2) break;
            if (index.FixingCalendar.IsBusinessDay(d)) index.AddFixing(d, 0.0525 + 0.0001 * ((d.DayNumber % 7) - 3));
        }
    }

    private static IYieldCurve CurveOf(OvernightCouponCase c)
    {
        var reference = D.Of(c.Valuation);
        if (!c.NonFlatCurve) return new FlatForward(reference, 0.03, DayCounter.Actual365Fixed);
        var pillars = OvernightCouponReferenceData.PillarOffsetsDays.Select(o => reference.AddDays(o)).ToArray();
        return new InterpolatedDiscountCurve(reference, DayCounter.Actual365Fixed, pillars,
            OvernightCouponReferenceData.PillarDiscountFactors, CurveInterpolation.LogLinearDiscount);
    }

    private static OvernightIndexedCoupon CouponOf(OvernightCouponCase c, OvernightIndex index) =>
        new(index, D.Of(c.Start), D.Of(c.End), D.Of(c.End), Notional, c.Spread, c.Lookback, c.Lockout, c.Shift);

    // The coupon is rebuilt from the same inputs as the QuantLib one; the compounding grid (fixing dates, weights) and the
    // result must agree. Rate tolerance 1e-12 absolute (about 3e-11 relative): QuantLib and this library read the same
    // discount factors but a daily forward (P1 / P2 - 1) / tau with tau = 1/360 amplifies the 1e-16 rounding of the
    // discount-factor ratio by 360, and the compounding of ~60 of them over a 3-month coupon leaves a few 1e-15
    // (measured in AgreementSummary). The amount is checked at the same 1e-12 on the rate: 1e-12 x notional x 1 year.
    [Theory]
    [MemberData(nameof(CaseIds))]
    public void CouponMatchesQuantLib(string id)
    {
        var c = OvernightCouponReferenceData.Cases.Single(x => x.Id == id);
        var valuation = D.Of(c.Valuation);
        var index = NewIndex(c.Index);
        FillHistory(index, valuation, c.FixingMode);
        var coupon = CouponOf(c, index);

        Assert.Equal(c.Count, coupon.FixingDates.Count);
        Assert.Equal(c.FirstFixingDayNumber, coupon.FixingDates[0].DayNumber);
        Assert.Equal(c.LastFixingDayNumber, coupon.FixingDates[^1].DayNumber);
        Assert.Equal(c.FixingDayNumberSum, coupon.FixingDates.Sum(d => d.DayNumber));
        Assert.Equal(c.WeightChecksum, coupon.Weights.Select((w, i) => (int)Math.Round(w * 360.0) * (i + 1)).Sum());

        var curve = CurveOf(c);
        var rate = coupon.Rate(curve, valuation);
        Assert.Equal(c.Rate, rate, 1e-12);
        Assert.Equal(c.Amount, coupon.Amount(curve, valuation), 1e-12 * Notional);
        Assert.Equal(coupon.AccrualYearFraction * Notional * rate, coupon.CashFlow(curve, valuation).Amount, 1e-9);
        Assert.Equal(rate, coupon.Rate(curve, valuation), 0.0);
    }

    [Fact]
    public void AgreementSummary()
    {
        var worst = new Dictionary<string, double>();
        foreach (var c in OvernightCouponReferenceData.Cases)
        {
            var valuation = D.Of(c.Valuation);
            var index = NewIndex(c.Index);
            FillHistory(index, valuation, c.FixingMode);
            var coupon = CouponOf(c, index);
            var error = Math.Abs(coupon.Rate(CurveOf(c), valuation) - c.Rate);
            var family = string.Join('_', c.Id.Split('_').Take(2));
            worst[family] = Math.Max(worst.GetValueOrDefault(family), error);
        }
        foreach (var (family, error) in worst.OrderBy(p => p.Key)) _output.WriteLine($"{family}: max |rate - QuantLib| = {error:E2}");
        Assert.True(worst.Values.Max() < 1e-12);
    }

    // The coupon is never worse than rounding away from the plain daily product (telescoping is exact in theory):
    // growth errors of about 1e-16 per day, divided by the tenor of the coupon.
    [Theory]
    [InlineData("SOFR", "2024-06-20", "2024-09-19", 0, false, 3e-14)]
    [InlineData("SOFR", "2024-06-20", "2024-09-19", 5, true, 3e-14)]
    [InlineData("ESTR", "2024-06-20", "2024-09-19", 0, false, 3e-14)]
    [InlineData("ESTR", "2024-06-20", "2024-09-19", 2, true, 3e-14)]
    [InlineData("SOFR", "2024-09-18", "2025-09-18", 0, false, 1e-14)]
    [InlineData("ESTR", "2024-09-18", "2025-09-18", 5, true, 1e-14)]
    [InlineData("SOFR", "2024-05-20", "2024-05-29", 0, false, 3e-13)] // 6 days: the same rounding over a short tenor
    public void TelescopedForecastEqualsTheDailyProduct(string indexName, string start, string end, int lookback, bool shift, double tolerance)
    {
        var valuation = D.Of("2024-03-15");
        var index = NewIndex(indexName);
        var curve = CurveOf(new OvernightCouponCase("", indexName, "2024-03-15", true, start, end, 0, 0, 0, false, 1, 0, 0, 0, 0, 0, 0, 0));
        var coupon = new OvernightIndexedCoupon(index, D.Of(start), D.Of(end), D.Of(end), Notional, 0.0, lookback, 0, shift);
        var growth = 1.0;
        for (var i = 0; i < coupon.Weights.Count; i++)
            growth *= 1.0 + index.ForecastFixing(curve, coupon.FixingDates[i]) * coupon.Weights[i];
        var daily = (growth - 1.0) / coupon.ObservationYearFraction;
        var rate = coupon.Rate(curve, valuation);
        _output.WriteLine($"{indexName} {start}..{end} lookback {lookback} shift {shift}: |telescoped - daily| = {Math.Abs(rate - daily):E2}");
        Assert.Equal(daily, rate, tolerance);
    }

    [Fact]
    public void OnTheGridWithoutLookbackTheFlatForwardCouponIsExactlyTheForward()
    {
        // Telescoping: (P(start) / P(end) - 1) / tau, the plain simple forward of the accrual period (business-day dates).
        var curve = new FlatForward(D.Of("2024-03-15"), 0.03, DayCounter.Actual365Fixed);
        var coupon = new OvernightIndexedCoupon(OvernightIndex.Estr(), D.Of("2024-06-20"), D.Of("2024-09-19"), D.Of("2024-09-19"), Notional);
        var expected = (Math.Exp(0.03 * 91 / 365.0) - 1.0) / (91 / 360.0);
        Assert.Equal(expected, coupon.Rate(curve), 1e-14);
    }

    // Independent hand computation (no QuantLib, no curve): week Mon 8 Jan - Mon 15 Jan 2024 on TARGET, weights 1 1 1 1 3.
    [Fact]
    public void PastCouponByHand()
    {
        var index = OvernightIndex.Estr();
        double[] fixings = [0.0390, 0.0391, 0.0392, 0.0393, 0.0394, 0.0395, 0.0396, 0.0397]; // 8 Jan .. 17 Jan business days
        var days = Enumerable.Range(0, 10).Select(i => new DateOnly(2024, 1, 8).AddDays(i)).Where(TargetCalendar.Instance.IsBusinessDay).ToArray();
        for (var i = 0; i < days.Length; i++) index.AddFixing(days[i], fixings[i]);
        var valuation = new DateOnly(2024, 2, 1);

        var plain = new OvernightIndexedCoupon(index, new DateOnly(2024, 1, 8), new DateOnly(2024, 1, 15), new DateOnly(2024, 1, 15), 100.0);
        var expectedPlain = ((1 + 0.0390 / 360) * (1 + 0.0391 / 360) * (1 + 0.0392 / 360) * (1 + 0.0393 / 360) * (1 + 3 * 0.0394 / 360) - 1) / (7.0 / 360);
        Assert.Equal(expectedPlain, plain.Rate(null, valuation), 1e-15);
        Assert.Equal(100.0 * expectedPlain * 7 / 360, plain.Amount(null, valuation), 1e-12);

        // Spread is added after compounding.
        var spread = new OvernightIndexedCoupon(index, new DateOnly(2024, 1, 8), new DateOnly(2024, 1, 15), new DateOnly(2024, 1, 15), 100.0, 0.001);
        Assert.Equal(expectedPlain + 0.001, spread.Rate(null, valuation), 1e-15);

        // Lookback 1, no shift: each day uses the fixing of the previous business day, weights unchanged. Monday 8 Jan
        // looks back to Friday 5 Jan, for which the history has a value too.
        index.AddFixing(new DateOnly(2024, 1, 5), 0.0380);
        var lookback = new OvernightIndexedCoupon(index, new DateOnly(2024, 1, 8), new DateOnly(2024, 1, 15), new DateOnly(2024, 1, 15), 100.0, 0.0, 1);
        var expectedLookback = ((1 + 0.0380 / 360) * (1 + 0.0390 / 360) * (1 + 0.0391 / 360) * (1 + 0.0392 / 360) * (1 + 3 * 0.0393 / 360) - 1) / (7.0 / 360);
        Assert.Equal(expectedLookback, lookback.Rate(null, valuation), 1e-15);

        // Lookback 1 with observation shift: the observation period is Fri 5 Jan to Fri 12 Jan (days 3 1 1 1 1, 7 days
        // here too, but the Friday-to-Monday weight now belongs to the Friday 5 Jan fixing).
        var shifted = new OvernightIndexedCoupon(index, new DateOnly(2024, 1, 8), new DateOnly(2024, 1, 15), new DateOnly(2024, 1, 15), 100.0, 0.0, 1, 0, true);
        var expectedShifted = ((1 + 3 * 0.0380 / 360) * (1 + 0.0390 / 360) * (1 + 0.0391 / 360) * (1 + 0.0392 / 360) * (1 + 0.0393 / 360) - 1) / (7.0 / 360);
        Assert.Equal(expectedShifted, shifted.Rate(null, valuation), 1e-15);
        Assert.Equal(7.0 / 360, shifted.ObservationYearFraction, 1e-15);
        Assert.Equal(7.0 / 360, shifted.AccrualYearFraction, 1e-15);

        // Lockout 2: the last two days (Thu 11, Fri 12) take the fixing of Wed 10 (the day before the lockout).
        var lockout = new OvernightIndexedCoupon(index, new DateOnly(2024, 1, 8), new DateOnly(2024, 1, 15), new DateOnly(2024, 1, 15), 100.0, 0.0, 0, 2);
        var expectedLockout = ((1 + 0.0390 / 360) * (1 + 0.0391 / 360) * (1 + 0.0392 / 360) * (1 + 0.0392 / 360) * (1 + 3 * 0.0392 / 360) - 1) / (7.0 / 360);
        Assert.Equal(expectedLockout, lockout.Rate(null, valuation), 1e-15);
        Assert.Equal(new[] { new DateOnly(2024, 1, 8), new DateOnly(2024, 1, 9), new DateOnly(2024, 1, 10), new DateOnly(2024, 1, 10), new DateOnly(2024, 1, 10) },
            lockout.FixingDates.ToArray());
    }

    [Fact]
    public void ShiftedObservationPeriodCanBeLongerThanTheAccrualPeriod()
    {
        // Lookback 2 and observation shift over Tue 9 Jan - Fri 12 Jan 2024: value dates Tue 9, Wed 10, Thu 11, Fri 12;
        // shifted to Fri 5, Mon 8, Tue 9, Wed 10: 3 + 1 + 1 days = 5 days observed for a 3-day accrual.
        var index = OvernightIndex.Estr();
        var coupon = new OvernightIndexedCoupon(index, new DateOnly(2024, 1, 9), new DateOnly(2024, 1, 12), new DateOnly(2024, 1, 12), 1.0, 0.0, 2, 0, true);
        Assert.Equal(3.0 / 360, coupon.AccrualYearFraction, 1e-15);
        Assert.Equal(5.0 / 360, coupon.ObservationYearFraction, 1e-15);
        Assert.Equal(new[] { 3.0 / 360, 1.0 / 360, 1.0 / 360 }, coupon.Weights.ToArray());
    }

    [Fact]
    public void ObservationShiftWithoutLookbackIsTheUnshiftedCoupon()
    {
        // Saturday 18 May to Saturday 1 June 2024: the first and last value dates are Fri 17 May and Mon 3 June, but the
        // weights stay clipped to the 14-day accrual period (QuantLib 1.44 with lookbackDays = 0).
        var index = OvernightIndex.Sofr();
        var plain = new OvernightIndexedCoupon(index, new DateOnly(2024, 5, 18), new DateOnly(2024, 6, 1), new DateOnly(2024, 6, 1), 1.0);
        var shifted = new OvernightIndexedCoupon(index, new DateOnly(2024, 5, 18), new DateOnly(2024, 6, 1), new DateOnly(2024, 6, 1), 1.0, 0.0, 0, 0, true);
        Assert.Equal(plain.Weights.ToArray(), shifted.Weights.ToArray());
        Assert.Equal(plain.FixingDates.ToArray(), shifted.FixingDates.ToArray());
        Assert.Equal(14.0 / 360, shifted.ObservationYearFraction, 1e-15);
        Assert.Equal(shifted.AccrualYearFraction, shifted.ObservationYearFraction, 1e-15);
        Assert.Equal(2.0 / 360, shifted.Weights[0], 1e-15);
        Assert.Equal(1.0 / 360, shifted.Weights[^1], 1e-15);
        var curve = new FlatForward(new DateOnly(2024, 3, 15), 0.03, DayCounter.Actual365Fixed);
        Assert.Equal(plain.Rate(curve), shifted.Rate(curve), 0.0);
    }

    [Fact]
    public void MissingPastFixingNamesTheDate()
    {
        var index = OvernightIndex.Sofr();
        var coupon = new OvernightIndexedCoupon(index, new DateOnly(2024, 1, 8), new DateOnly(2024, 1, 11), new DateOnly(2024, 1, 11), 1.0);
        var curve = new FlatForward(new DateOnly(2024, 2, 1), 0.03, DayCounter.Actual365Fixed);
        var ex = Assert.Throws<InvalidOperationException>(() => coupon.Rate(curve, new DateOnly(2024, 2, 1)));
        Assert.Contains("2024-01-08", ex.Message);
        Assert.Contains("SOFR", ex.Message);
        index.AddFixing(new DateOnly(2024, 1, 8), 0.05);
        ex = Assert.Throws<InvalidOperationException>(() => coupon.Rate(curve, new DateOnly(2024, 2, 1)));
        Assert.Contains("2024-01-09", ex.Message);
    }

    [Fact]
    public void ForecastNeedsACurveAndAFixingDateOnTheCurve()
    {
        var index = OvernightIndex.Estr();
        var coupon = new OvernightIndexedCoupon(index, new DateOnly(2024, 6, 3), new DateOnly(2024, 6, 10), new DateOnly(2024, 6, 10), 1.0);
        Assert.Throws<ArgumentNullException>(() => coupon.Rate(null, new DateOnly(2024, 3, 15)));
        // Valuation on 2024-03-15 but a curve that starts after the first fixing date.
        var late = new FlatForward(new DateOnly(2024, 6, 5), 0.03, DayCounter.Actual365Fixed);
        var ex = Assert.Throws<InvalidOperationException>(() => coupon.Rate(late, new DateOnly(2024, 3, 15)));
        Assert.Contains("2024-06-03", ex.Message);
    }

    [Fact]
    public void FixingOnTheValuationDateUsesTheHistoryWhenItIsThereAndTheCurveOtherwise()
    {
        var index = OvernightIndex.Estr();
        var valuation = new DateOnly(2024, 3, 15);
        var curve = new FlatForward(valuation, 0.03, DayCounter.Actual365Fixed);
        var coupon = new OvernightIndexedCoupon(index, valuation, new DateOnly(2024, 3, 18), new DateOnly(2024, 3, 18), 1.0);
        var forecast = coupon.Rate(curve, valuation);
        index.AddFixing(valuation, 0.0123);
        // One 3-day period: ((1 + 0.0123 x 3 / 360) - 1) / (3 / 360); the 1e-16 rounding of 1 + x is divided by 3 / 360, hence 1e-13.
        Assert.Equal(0.0123, coupon.Rate(curve, valuation), 1e-13);
        Assert.NotEqual(0.0123, forecast);
        // A fixing recorded after the valuation date is ignored.
        var future = new OvernightIndexedCoupon(index, new DateOnly(2024, 3, 18), new DateOnly(2024, 3, 19), new DateOnly(2024, 3, 19), 1.0);
        index.AddFixing(new DateOnly(2024, 3, 18), 0.0999);
        Assert.Equal(index.ForecastFixing(curve, new DateOnly(2024, 3, 18)), future.Rate(curve, valuation), 1e-14);
    }

    [Fact]
    public void ConstructorRejectsInvalidInputs()
    {
        var index = OvernightIndex.Estr();
        var s = new DateOnly(2024, 6, 3);
        var e = new DateOnly(2024, 6, 10);
        Assert.Throws<ArgumentNullException>(() => new OvernightIndexedCoupon(null!, s, e, e, 1.0));
        Assert.Throws<ArgumentException>(() => new OvernightIndexedCoupon(index, e, s, e, 1.0));
        Assert.Throws<ArgumentException>(() => new OvernightIndexedCoupon(index, s, s, e, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OvernightIndexedCoupon(index, s, e, e, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OvernightIndexedCoupon(index, s, e, e, 1.0, double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OvernightIndexedCoupon(index, s, e, e, 1.0, 0.0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OvernightIndexedCoupon(index, s, e, e, 1.0, 0.0, 0, -1));
        // Five fixing days in the period (3 to 7 June): lockout 4 is the largest allowed, as in QuantLib.
        _ = new OvernightIndexedCoupon(index, s, e, e, 1.0, 0.0, 0, 4);
        Assert.Throws<ArgumentException>(() => new OvernightIndexedCoupon(index, s, e, e, 1.0, 0.0, 0, 5));
    }

    [Fact]
    public void LegHasOneCouponPerPeriodAndPaymentLag()
    {
        var schedule = new ScheduleBuilder(new DateOnly(2024, 6, 20), new DateOnly(2025, 6, 20))
            .WithTenor(new Period(3, PeriodUnit.Months))
            .WithCalendar(UsGovernmentSecuritiesCalendar.Sofr)
            .WithConvention(BusinessDayConvention.ModifiedFollowing)
            .Build();
        var index = OvernightIndex.Sofr();
        var leg = OvernightLeg.Build(schedule, index, 5e6, 0.0010, lookbackDays: 2, observationShift: true, paymentLagDays: 2);
        Assert.Equal(4, leg.Count);
        for (var i = 0; i < leg.Count; i++)
        {
            Assert.Equal(schedule.AdjustedDates[i], leg[i].AccrualStart);
            Assert.Equal(schedule.AdjustedDates[i + 1], leg[i].AccrualEnd);
            Assert.Equal(UsGovernmentSecuritiesCalendar.Sofr.Advance(schedule.AdjustedDates[i + 1], 2), leg[i].PaymentDate);
            Assert.Equal(5e6, leg[i].Notional);
            Assert.Equal(0.0010, leg[i].Spread);
            Assert.Equal(2, leg[i].LookbackDays);
            Assert.True(leg[i].ObservationShift);
        }
        // Zero lag: the payment date is the end, rolled with the convention (here already a business day).
        var noLag = OvernightLeg.Build(schedule, index, 1.0);
        Assert.Equal(schedule.AdjustedDates[1], noLag[0].PaymentDate);
        Assert.Throws<ArgumentOutOfRangeException>(() => OvernightLeg.Build(schedule, index, 1.0, paymentLagDays: -1));
    }

    // Independent identity: with accrual dates on business days and no lookback or lockout, a coupon of notional 1 paid at its end
    // is worth P(start) - P(end) on the curve it is forecast and discounted with, so a leg telescopes to P(first) - P(last).
    [Theory]
    [InlineData("SOFR")]
    [InlineData("ESTR")]
    public void ForecastLegTelescopesOnTheForecastCurve(string indexName)
    {
        var c = new OvernightCouponCase("", indexName, "2024-03-15", true, "", "", 0, 0, 0, false, 1, 0, 0, 0, 0, 0, 0, 0);
        var curve = CurveOf(c);
        var index = NewIndex(indexName);
        var schedule = new ScheduleBuilder(new DateOnly(2024, 6, 20), new DateOnly(2027, 6, 21))
            .WithTenor(new Period(6, PeriodUnit.Months))
            .WithCalendar(index.FixingCalendar)
            .WithConvention(BusinessDayConvention.ModifiedFollowing)
            .Build();
        var leg = OvernightLeg.Build(schedule, index, 1.0);
        var pv = leg.Sum(k => k.Amount(curve, curve.ReferenceDate) * curve.DiscountFactor(k.PaymentDate));
        var expected = curve.DiscountFactor(schedule.AdjustedDates[0]) - curve.DiscountFactor(schedule.AdjustedDates[^1]);
        Assert.Equal(expected, pv, 1e-12);
    }
}
