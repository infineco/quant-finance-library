using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace InFine.QuantFinance.Market.Tests;

public class InflationSwapTests
{
    private sealed record Projection(DateOnly ValuationDate, Func<DateOnly, double> Forecast) : IInflationProjection
    {
        public double MonthlyIndex(DateOnly month) => Forecast(month);
    }

    private static DateOnly D(int y, int m, int d = 1) => new(y, m, d);
    private static DateOnly Publication(DateOnly month) => month.AddMonths(1).AddDays(14);
    private static void Near(double expected, double actual, double tolerance = 1e-10) =>
        Assert.InRange(actual, expected - tolerance, expected + tolerance);

    [Fact]
    public void PublicationBoundaryIgnoresFutureHistoryAndRequiresPublishedFixings()
    {
        var month = D(2024, 1);
        var history = new Dictionary<DateOnly, double> { [month] = 100 };
        var index = new InflationIndex(history, Publication);
        history[month] = 999; // Constructor takes a snapshot.
        var before = D(2024, 2, 14);
        Near(101, index.MonthlyIndex(month, before, new Projection(before, _ => 101)));
        foreach (var date in new[] { D(2024, 2, 15), D(2024, 2, 16) })
        {
            Near(100, index.MonthlyIndex(month, date, new Projection(date, _ => throw new Exception("Must not forecast"))));
            Assert.Throws<InvalidOperationException>(() => new InflationIndex(new Dictionary<DateOnly, double>(), Publication)
                .MonthlyIndex(month, date, new Projection(date, _ => 101)));
        }
        Assert.Throws<ArgumentException>(() => index.MonthlyIndex(month, before, new Projection(before.AddDays(1), _ => 101)));
    }

    [Theory]
    [InlineData(2024, 2, 29, 0, 100.0 + 28.0 / 29 * 10)]
    [InlineData(2023, 2, 28, 0, 100.0 + 27.0 / 28 * 10)]
    [InlineData(2024, 5, 31, 3, 100.0 + 28.0 / 29 * 10)]
    [InlineData(2024, 3, 1, 1, 100.0)]
    public void LagAndCalendarDayInterpolationMatchHandCalculation(int year, int month, int day, int lag, double expected)
    {
        var date = D(year, month, day);
        var valuation = D(year, 3, 15); // February published, March genuinely future.
        var index = new InflationIndex(new Dictionary<DateOnly, double> { [D(year, 2)] = 100, [D(year, 3)] = 999 }, Publication);
        var projection = new Projection(valuation, m => m == D(year, 3) ? 110 : throw new Exception());
        Near(expected, index.Observe(date, lag, InflationInterpolation.Linear, valuation, projection));
        Near(100, index.Observe(date, lag, InflationInterpolation.Flat, valuation, projection));
    }

    [Fact]
    public void ZeroWeightDoesNotRequireNextFixing()
    {
        var date = D(2024, 4, 15);
        var index = new InflationIndex(new Dictionary<DateOnly, double> { [D(2024, 2)] = 100 }, Publication);
        Near(100, index.Observe(D(2024, 2), 0, InflationInterpolation.Linear, date, new Projection(date, _ => throw new Exception())));
        Assert.Throws<InvalidOperationException>(() => index.Observe(D(2024, 2, 2), 0, InflationInterpolation.Linear, date, new Projection(date, _ => 110)));
    }

    private static Schedule ScheduleFor(InflationSwapType type) => new ScheduleBuilder(D(2024, 1), D(2026, 1))
        .WithFrequency(type == InflationSwapType.ZeroCoupon ? Frequency.Once : Frequency.Annual)
        .WithConvention(BusinessDayConvention.Following).Build();

    [Theory]
    [InlineData(InflationSwapType.ZeroCoupon)]
    [InlineData(InflationSwapType.YearOnYear)]
    public void DatedCashFlowsLegsDirectionAndParReconcile(InflationSwapType type)
    {
        var valuation = D(2024, 1);
        var curve = new FlatForward(valuation, .04, DayCounter.Actual365Fixed);
        var index = new InflationIndex(new Dictionary<DateOnly, double> { [D(2023, 10)] = 200 }, Publication);
        var projection = new Projection(valuation, m => m == D(2024, 10) ? 206 : m == D(2025, 10) ? 214 : throw new Exception());
        InflationSwap Swap(double rate, SwapDirection direction = SwapDirection.Payer) => new(ScheduleFor(type),
            DayCounter.Thirty360E, type, rate, 1_000_000, direction, 3, InflationInterpolation.Flat);
        var swap = Swap(.025);
        // Independent, dated coupon calculation: no schedule/day-counter/pricer used for oracle.
        var df1 = Math.Exp(-.04 * 366 / 365);
        var df2 = Math.Exp(-.04 * 731 / 365);
        var fixedPv = type == InflationSwapType.ZeroCoupon ? 1_000_000 * (.025 * 2 + .025 * .025) * df2 : 25_000 * (df1 + df2);
        var inflationPv = type == InflationSwapType.ZeroCoupon ? 70_000 * df2 : 30_000 * df1 + 1_000_000 * (8.0 / 206) * df2;
        Near(fixedPv, swap.FixedLegPresentValue(curve), 1e-8);
        Near(inflationPv, swap.InflationLegPresentValue(curve, index, projection), 1e-8);
        Near(inflationPv - fixedPv, swap.Npv(curve, index, projection), 1e-8);
        Near(fixedPv - inflationPv, Swap(.025, SwapDirection.Receiver).Npv(curve, index, projection), 1e-8);
        var flows = swap.CashFlows(curve, index, projection);
        Assert.Equal(D(2026, 1), flows[^1].PaymentDate);
        Near(fixedPv, flows.Sum(f => f.FixedPresentValue), 1e-8);
        Near(inflationPv, flows.Sum(f => f.InflationPresentValue), 1e-8);
        Near(0, Swap(swap.ParRate(curve, index, projection)).Npv(curve, index, projection), 1e-8);
    }

    [Theory]
    [InlineData(InflationSwapType.ZeroCoupon, 0)]
    [InlineData(InflationSwapType.YearOnYear, 0)]
    [InlineData(InflationSwapType.ZeroCoupon, .03)]
    [InlineData(InflationSwapType.YearOnYear, .03)]
    [InlineData(InflationSwapType.ZeroCoupon, -.02)]
    [InlineData(InflationSwapType.YearOnYear, -.02)]
    public void ConstantIndexAndConstantInflationPaths(InflationSwapType type, double rate)
    {
        var valuation = D(2024, 1);
        var index = new InflationIndex(new Dictionary<DateOnly, double> { [D(2023, 10)] = 100 }, Publication);
        var projection = new Projection(valuation, m => 100 * Math.Pow(1 + rate, (12 * (m.Year - 2023) + m.Month - 10) / 12.0));
        var curve = new FlatForward(valuation, .02, DayCounter.Actual365Fixed);
        var swap = new InflationSwap(ScheduleFor(type), DayCounter.Thirty360E, type, rate, 1_000_000,
            observationLagMonths: 3, interpolation: InflationInterpolation.Flat);
        Near(rate, swap.ParRate(curve, index, projection));
        Near(0, swap.Npv(curve, index, projection), 1e-8);
    }

    [Fact]
    public void SettledCouponsAreSkippedAndTodaysPaymentIsIncluded()
    {
        var swap = new InflationSwap(ScheduleFor(InflationSwapType.YearOnYear), DayCounter.Thirty360E, InflationSwapType.YearOnYear, .02,
            observationLagMonths: 3, interpolation: InflationInterpolation.Flat);
        var index = new InflationIndex(new Dictionary<DateOnly, double> { [D(2024, 10)] = 103, [D(2025, 10)] = 106 }, Publication);
        var today = D(2026, 1);
        var curve = new FlatForward(today, .04, DayCounter.Actual365Fixed);
        var flows = swap.CashFlows(curve, index, new Projection(today, _ => throw new Exception()));
        Assert.Single(flows);
        Near(1, flows[0].DiscountFactor);
        Near(3.0 / 103 - .02, swap.Npv(curve, index, new Projection(today, _ => 0)));
        var expired = new FlatForward(today.AddDays(1), .04, DayCounter.Actual365Fixed);
        Near(0, swap.Npv(expired, index, new Projection(today.AddDays(1), _ => 0)));
        Assert.Throws<InvalidOperationException>(() => swap.ParRate(expired, index, new Projection(today.AddDays(1), _ => 0)));
    }

    [Theory]
    [InlineData(InflationSwapType.ZeroCoupon)]
    [InlineData(InflationSwapType.YearOnYear)]
    public void InterpolatedSeasonedSwapUsesUnadjustedObservationsAndAdjustedPayment(InflationSwapType type)
    {
        var valuation = D(2024, 3, 15);
        var schedule = new ScheduleBuilder(D(2023, 5, 31), D(2024, 5, 31))
            .WithConvention(BusinessDayConvention.Following).Build();
        var index = new InflationIndex(new Dictionary<DateOnly, double>
        {
            [D(2023, 2)] = 100,
            [D(2023, 3)] = 102,
            [D(2024, 2)] = 104,
            [D(2024, 3)] = 999
        }, Publication);
        var projection = new Projection(valuation, _ => 108);
        var curve = new FlatForward(valuation, .04, DayCounter.Actual365Fixed);
        var swap = new InflationSwap(schedule, DayCounter.Thirty360E, type, .025, 1_000_000);
        var start = 100 + 27.0 / 28 * 2;
        var end = 104 + 28.0 / 29 * 4;
        var df = Math.Exp(-.04 * 77 / 365);
        Near(1_000_000 * (end / start - 1 - .025) * df, swap.Npv(curve, index, projection), 1e-8);
        Near(start, swap.CashFlows(curve, index, projection)[0].StartIndex);
        Near(end, swap.CashFlows(curve, index, projection)[0].EndIndex);

        // Sunday maturity rolls to Monday; the observed index still refers to Sunday.
        var weekend = new ScheduleBuilder(D(2023, 6, 30), D(2024, 6, 30))
            .WithConvention(BusinessDayConvention.Following).Build();
        var projectedIndex = new InflationIndex(new Dictionary<DateOnly, double>(), _ => D(2025, 1));
        var linear = new Projection(valuation, m => m.Year == 2023 ? 100 : m.Month == 6 ? 104 : 110);
        var rolled = new InflationSwap(weekend, DayCounter.Thirty360E, type, .025, observationLagMonths: 0);
        var flow = rolled.CashFlows(curve, projectedIndex, linear)[0];
        Assert.Equal(D(2024, 7), flow.PaymentDate);
        Near(104 + 29.0 / 30 * 6, flow.EndIndex);
        Near(Math.Exp(-.04 * 108 / 365), flow.DiscountFactor);
    }

    [Fact]
    public void InvalidInputsFailExplicitly()
    {
        Assert.Throws<ArgumentException>(() => new InflationIndex(new Dictionary<DateOnly, double> { [D(2024, 1, 2)] = 100 }, Publication));
        foreach (var value in new[] { 0, -1, double.NaN, double.PositiveInfinity })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new InflationIndex(new Dictionary<DateOnly, double> { [D(2024, 1)] = value }, Publication));
            var index = new InflationIndex(new Dictionary<DateOnly, double>(), Publication);
            Assert.Throws<ArgumentOutOfRangeException>(() => index.MonthlyIndex(D(2024, 1), D(2024, 1), new Projection(D(2024, 1), _ => value)));
        }
        Assert.Throws<ArgumentException>(() => new InflationSwap(ScheduleFor(InflationSwapType.YearOnYear), DayCounter.Actual365Fixed, InflationSwapType.ZeroCoupon, .02));
        Assert.Throws<ArgumentOutOfRangeException>(() => new InflationSwap(ScheduleFor(InflationSwapType.ZeroCoupon), DayCounter.Actual365Fixed, InflationSwapType.ZeroCoupon, -1));
    }
}
