using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using static InFine.QuantFinance.Samples.EurQuoteRiskFixture;

namespace InFine.QuantFinance.Market.Tests;

public class QuoteRiskReportTests
{
    // Absolute EUR or EUR/bp: one cent on EUR 10m, including tiny or cancelling buckets.
    private static void WithinCent(double expected, double actual) => Assert.InRange(Math.Abs(actual - expected), 0, 0.01);

    [Fact]
    public void ReconcilesTheYieldCurveSampleAtAndBetweenPillars()
    {
        var report = QuoteRiskReport.Calculate(Date, Discount, [Forecast],
            [new("4Y", Forecast.Label, Trade("4Y").Npv), new("5Y", Forecast.Label, Trade("5Y").Npv)]);

        // Issue 33 reference scenario and unshifted swap prices.
        WithinCent(11345.9089, report.BaseNpv.ByTrade["4Y"]);
        WithinCent(35116.6583, report.BaseNpv.ByTrade["5Y"]);
        WithinCent(46462.5672, report.BaseNpv.Portfolio);
        WithinCent(3787.6153, report.Total.ByTrade["4Y"]);
        WithinCent(4671.8932, report.Total.ByTrade["5Y"]);
        WithinCent(8459.5085, report.Total.Portfolio);
        WithinCent(-13.0938, report.ByCurve["€STR"].Portfolio);
        WithinCent(8472.6023, report.ByCurve["Euribor 6M"].Portfolio);

        Assert.Equal(13, report.Buckets.Count(b => b.Curve == "€STR"));
        Assert.Equal(11, report.Buckets.Count(b => b.Curve == "Euribor 6M"));
        foreach (var (trade, total) in report.Total.ByTrade)
        {
            WithinCent(total, report.Buckets.Sum(b => b.Dv01.ByTrade[trade]));
            WithinCent(total, report.Simultaneous.ByTrade[trade]);
        }
        WithinCent(report.Total.Portfolio, report.Simultaneous.Portfolio);

        // At the 5Y calibration pillar NPV = N * annuity * (par quote - strike).
        // The entire forecast sensitivity there is exactly the fixed annuity times N * 1 bp.
        var discount = Discount.Bootstrap(Date).Curve;
        var five = Trade("5Y");
        var fiveYearBucket = Assert.Single(report.Buckets, b => b.Curve == Forecast.Label && b.Quote == "Swap 5Y");
        WithinCent(five.Pv01(discount), fiveYearBucket.Dv01.ByTrade["5Y"]);
        WithinCent(2366.8447, fiveYearBucket.Dv01.ByTrade["4Y"]);
        WithinCent(4780.3279, five.Dv01(discount, Forecast.Bootstrap(Date, discount).Curve));

        // Two base curves, 13 discount shocks in both directions on both curves,
        // 11 forecast shocks in both directions on one curve, two joint shocks on both.
        Assert.Equal(2 + 13 * 4 + 11 * 2 + 4, report.Calibrations.Count);
        Assert.All(report.Calibrations, c =>
        {
            Assert.Equal(1, c.Passes);
            // Absolute decimal rate: accommodates short-tenor roundoff after the 1e-14 pillar solve.
            Assert.InRange(c.MaxRepricingError, 0, 1e-10);
        });
    }

    [Fact]
    public void OppositeTradesCancelInEveryBucket()
    {
        var report = QuoteRiskReport.Calculate(Date, Discount, [Forecast],
            [new("Payer", Forecast.Label, Trade("4Y").Npv),
             new("Receiver", Forecast.Label, Trade("4Y", SwapDirection.Receiver).Npv)]);

        // The direction changes only the sign, so exact cancellation is expected.
        Assert.True(report.Total.ByTrade["Payer"] > 0);
        Assert.Equal(0, report.BaseNpv.Portfolio);
        Assert.All(report.Buckets, b => Assert.Equal(0, b.Dv01.Portfolio));
        Assert.All(report.ByCurve.Values, v => Assert.Equal(0, v.Portfolio));
        Assert.Equal(0, report.Total.Portfolio);
        Assert.Equal(0, report.Simultaneous.Portfolio);
    }

    private static readonly RateQuote OneYear = new("1Y", new Deposit(Date, Date.AddYears(1), DayCounter.Actual365Fixed), 0.03);

    private static QuoteCurve Curve(string label) => new(label, DayCounter.Actual365Fixed, CurveInterpolation.LinearZero, [OneYear]);

    [Fact]
    public void AOneYearCashFlowHasTheSignedCentralDifferenceOfASimpleDiscountFactor()
    {
        var quotes = new[] { OneYear };
        var curve = new QuoteCurve("D", DayCounter.Actual365Fixed, CurveInterpolation.LinearZero, quotes);
        quotes[0] = OneYear with { Rate = 0.07 }; // Changing the source array must not change the report.
        var report = QuoteRiskReport.Calculate(Date, curve, [],
            [new("Cash", "D", (d, f) => 1_000_000 * f.DiscountFactor(Date.AddYears(1)))]);

        // P = 1/(1+r) on this exact Act/365F year. Allow 1e-7 EUR for pillar solve error
        // (1e-14 times 1m) and rounding when subtracting two nearly equal cash flows.
        var expected = -100 / (1.03 * 1.03 - 1e-8);
        Assert.InRange(Math.Abs(report.Total.Portfolio - expected), 0, 1e-7);
        Assert.InRange(Math.Abs(report.BaseNpv.Portfolio - 1_000_000 / 1.03), 0, 1e-7);
    }

    [Fact]
    public void SharesEachRebuildAndKeepsUnrelatedCurvesFixed()
    {
        var first = new List<(IYieldCurve Discount, IYieldCurve Forecast)>();
        var second = new List<(IYieldCurve Discount, IYieldCurve Forecast)>();
        var report = QuoteRiskReport.Calculate(Date, Curve("D"), [Curve("A"), Curve("B")],
        [
            new("First", "A", (d, f) => { first.Add((d, f)); return 0; }),
            new("Same", "A", (d, f) => { Assert.Same(first[^1].Discount, d); Assert.Same(first[^1].Forecast, f); return 0; }),
            new("Second", "B", (d, f) => { second.Add((d, f)); return 0; }),
        ]);

        Assert.Equal(9, first.Count); // Base, +/- for D, A, B and all.
        Assert.Equal(19, report.Calibrations.Count); // 3 base + 6 D + 2 A + 2 B + 6 all.
        for (var i = 0; i < first.Count; i++)
        {
            Assert.Same(first[i].Discount, second[i].Discount);
            Assert.Same(CurveInterpolation.LinearZero, Assert.IsType<InterpolatedDiscountCurve>(first[i].Forecast).Interpolation);
            Assert.Equal(i is 0 or >= 3 and <= 6, ReferenceEquals(first[0].Discount, first[i].Discount));
            Assert.Equal(i is 0 or 5 or 6, ReferenceEquals(first[0].Forecast, first[i].Forecast));
            Assert.Equal(i is 0 or 3 or 4, ReferenceEquals(second[0].Forecast, second[i].Forecast));
        }
    }

    [Fact]
    public void RejectsAmbiguousOrUnresolvedLabelsBeforePricing()
    {
        var d = Curve("D");
        var t = new QuoteRiskTrade("Trade", "D", (_, _) => throw new Exception("Unexpected pricing"));
        Assert.Throws<ArgumentException>(() => new QuoteCurve("D", d.DayCounter, d.Interpolation, [OneYear, OneYear]));
        Assert.Throws<ArgumentException>(() => QuoteRiskReport.Calculate(Date, d, [Curve("d")], [t]));
        Assert.Throws<ArgumentException>(() => QuoteRiskReport.Calculate(Date, d, [], [t, t]));
        Assert.Throws<ArgumentException>(() => QuoteRiskReport.Calculate(Date, d, [], [t with { Label = " " }]));
        Assert.Throws<ArgumentException>(() => QuoteRiskReport.Calculate(Date, d, [], [t with { ForecastCurve = "missing" }]));
    }

    [Fact]
    public void IdentifiesTheFailedBumpAndTrade()
    {
        var trade = new QuoteRiskTrade("Cash", "D", (d, _) => OneYear.Instrument.ImpliedRate(d) < 0.02995 ? double.NaN : 0);
        var error = Assert.Throws<InvalidOperationException>(() => QuoteRiskReport.Calculate(Date, Curve("D"), [], [trade]));
        Assert.Contains("Cash", error.Message);
        Assert.Contains("'D' / '1Y' -1 bp", error.Message);
    }

    [Fact]
    public void IdentifiesTheDependentCurveWhenRecalibrationFails()
    {
        var f = new QuoteCurve("F", DayCounter.Actual365Fixed, CurveInterpolation.LinearZero,
            [OneYear with { Instrument = new DiscountSensitiveInstrument() }]);
        var error = Assert.Throws<InvalidOperationException>(() =>
            QuoteRiskReport.Calculate(Date, Curve("D"), [f], [new("Trade", "F", (_, _) => 0)]));
        Assert.Contains("calibrate 'F'", error.Message);
        Assert.Contains("'D' / '1Y' +1 bp", error.Message);
        Assert.NotNull(error.InnerException);
    }

    private sealed class DiscountSensitiveInstrument : ICurveInstrument
    {
        public DateOnly MaturityDate => OneYear.Instrument.MaturityDate;
        public double ImpliedRate(IYieldCurve curve) => OneYear.Instrument.ImpliedRate(curve);

        public double ImpliedRate(IYieldCurve discountCurve, IYieldCurve forecastCurve) =>
            ImpliedRate(discountCurve) > 0.03005 ? throw new InvalidOperationException("Outside calibration domain.") : ImpliedRate(forecastCurve);
    }
}
