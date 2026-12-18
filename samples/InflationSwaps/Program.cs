using System;
using System.Collections.Generic;
using System.Globalization;
using InFine.QuantFinance.Market;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var valuation = new DateOnly(2024, 1, 1);
var curve = new FlatForward(valuation, .04, DayCounter.Actual365Fixed);
var index = new InflationIndex(new Dictionary<DateOnly, double> { [new DateOnly(2023, 10, 1)] = 200 },
    month => month.AddMonths(1).AddDays(14));
var projection = new ExampleProjection(valuation);
foreach (var type in new[] { InflationSwapType.ZeroCoupon, InflationSwapType.YearOnYear })
{
    var schedule = new ScheduleBuilder(valuation, new DateOnly(2026, 1, 1))
        .WithFrequency(type == InflationSwapType.ZeroCoupon ? Frequency.Once : Frequency.Annual)
        .WithConvention(BusinessDayConvention.Following).Build();
    var swap = new InflationSwap(schedule, DayCounter.Thirty360E, type, .025, 1_000_000,
        observationLagMonths: 3, interpolation: InflationInterpolation.Flat);
    Console.WriteLine($"{type}: fixed PV={swap.FixedLegPresentValue(curve):F6}, inflation PV={swap.InflationLegPresentValue(curve, index, projection):F6}, NPV={swap.Npv(curve, index, projection):F6}, par={swap.ParRate(curve, index, projection):F10}");
    foreach (var flow in swap.CashFlows(curve, index, projection))
        Console.WriteLine($"  {flow.PaymentDate:yyyy-MM-dd}: indices {flow.StartIndex:F6}->{flow.EndIndex:F6}, fixed={flow.FixedAmount:F6}, inflation={flow.InflationAmount:F6}, DF={flow.DiscountFactor:F10}");
}

sealed record ExampleProjection(DateOnly ValuationDate) : IInflationProjection
{
    public double MonthlyIndex(DateOnly month) => month == new DateOnly(2024, 10, 1) ? 206
        : month == new DateOnly(2025, 10, 1) ? 214 : throw new ArgumentOutOfRangeException(nameof(month));
}
