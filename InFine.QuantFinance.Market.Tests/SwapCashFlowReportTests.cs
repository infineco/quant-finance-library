using System;
using System.Linq;
using Xunit;

namespace InFine.QuantFinance.Market.Tests;

public class SwapCashFlowReportTests
{
    private static readonly DateOnly Today = new(2025, 1, 15);
    private const double Notional = 10_000_000;
    // One cent per EUR 10m, absolute because the net value can be zero at par.
    private const double Cent = 0.01;

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void SignedRowsReconcileEachLegAndNetWithAFrontStub(bool dualCurve, bool atPar)
    {
        var discount = BondTests.BuildEurCurve(Today);
        IYieldCurve forecast = dualCurve ? new FlatForward(Today, 0.031, DayCounter.Actual365Fixed) : discount;
        VanillaSwap Trade(double rate, SwapDirection side) => VanillaSwap.FromDates(Today.AddDays(2), Today.AddMonths(40),
            SwapConventions.EurSixMonth, rate, 0.001, Notional, side);
        var rate = atPar ? Trade(0, SwapDirection.Payer).ParRate(discount, forecast) : 0.025;
        var payer = Trade(rate, SwapDirection.Payer);
        var receiver = Trade(rate, SwapDirection.Receiver);
        Assert.True(payer.FixedPeriods[0].YearFraction < 0.5);
        Assert.True(payer.FloatingPeriods[0].YearFraction < 0.5);

        SwapCashFlowReport Report(VanillaSwap swap) => dualCurve
            ? SwapCashFlowReport.Create(swap, discount, forecast)
            : SwapCashFlowReport.Create(swap, discount);
        var pay = Report(payer);
        var receive = Report(receiver);
        Assert.Equal(Today, pay.ValuationDate);
        Assert.Equal(SwapDirection.Payer, pay.Direction);
        Assert.Equal(SwapDirection.Receiver, receive.Direction);
        Assert.Equal(payer.FixedLegCashFlows(), pay.Rows.Where(r => r.Leg == SwapLeg.Fixed).Select(r => r.Coupon));
        Assert.Equal(payer.FloatingLegCashFlows(forecast), pay.Rows.Where(r => r.Leg == SwapLeg.Floating).Select(r => r.Coupon));
        Assert.Equal(pay.Rows.Count, receive.Rows.Count);
        for (int i = 0; i < pay.Rows.Count; i++)
        {
            var row = pay.Rows[i];
            Assert.Equal(row.Leg == SwapLeg.Fixed ? -row.Coupon.Amount : row.Coupon.Amount, row.SignedAmount);
            Assert.Equal(discount.DiscountFactor(row.Coupon.PaymentDate), row.DiscountFactor);
            Assert.Equal(row with { SignedAmount = -row.SignedAmount }, receive.Rows[i]);
        }

        Assert.Equal(-Notional * rate * payer.FixedLegAnnuity(discount), pay.FixedLegPv, Cent);
        Assert.Equal(Notional * payer.FloatingLegPresentValue(discount, forecast), pay.FloatingLegPv, Cent);
        Assert.Equal(-pay.FixedLegPv, receive.FixedLegPv);
        Assert.Equal(-pay.FloatingLegPv, receive.FloatingLegPv);
        Assert.Equal(payer.Npv(discount, forecast), pay.Npv, Cent);
        Assert.Equal(receiver.Npv(discount, forecast), receive.Npv, Cent);
        Assert.Equal(pay.Npv, pay.Rows.Sum(r => r.PresentValue), Cent);
        if (atPar) Assert.Equal(0.0, pay.Npv, Cent);
    }

    [Fact]
    public void NegativeFloatingCouponsMatchTheSingleCurveTelescopingIdentity()
    {
        var curve = new FlatForward(Today, -0.01, DayCounter.Actual365Fixed);
        var swap = VanillaSwap.FromDates(Today, Today.AddYears(1), SwapConventions.EurSixMonth, 0.025, notional: Notional);
        var report = SwapCashFlowReport.Create(swap, curve);
        // Exactly 365 days. With zero spread each discounted forward coupon is N * (P(start) - P(end)).
        Assert.Equal(Notional * (1 - Math.Exp(0.01)), report.FloatingLegPv, Cent);
        Assert.Equal(-Notional * 0.025 * Math.Exp(0.01), report.FixedLegPv, Cent);
        Assert.All(report.Rows, row => Assert.True(row.SignedAmount < 0));
    }

    [Fact]
    public void ReportPreservesSchedulesCurveDataAndPriceExactly()
    {
        var discount = BondTests.BuildEurCurve(Today);
        var forecast = new FlatForward(Today, 0.03, DayCounter.Actual365Fixed);
        var swap = VanillaSwap.FromTenor(Today, Period.Parse("5Y"), SwapConventions.EurSixMonth, 0.025, 0.001, Notional);
        var fixedPeriods = swap.FixedPeriods.ToArray();
        var floatingPeriods = swap.FloatingPeriods.ToArray();
        var pillars = discount.PillarDates!.ToArray();
        var factors = discount.DiscountFactors.ToArray();
        var price = swap.Npv(discount, forecast);

        var report = SwapCashFlowReport.Create(swap, discount, forecast);

        Assert.Equal(fixedPeriods, swap.FixedPeriods);
        Assert.Equal(floatingPeriods, swap.FloatingPeriods);
        Assert.Equal(pillars, discount.PillarDates);
        Assert.Equal(factors, discount.DiscountFactors);
        Assert.Equal(0.03, forecast.Rate);
        Assert.Equal(price, swap.Npv(discount, forecast));
        Assert.Equal(price, report.Npv, Cent);
    }
}
