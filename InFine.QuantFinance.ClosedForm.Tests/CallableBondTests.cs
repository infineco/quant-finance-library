using System;
using System.Linq;
using InFine.QuantFinance.Market;
using InFine.QuantFinance.ClosedForm;
using Xunit;

namespace InFine.QuantFinance.ClosedForm.Tests;

public sealed class CallableBondTests
{
    private static readonly DateOnly Start = new(2025, 1, 15);
    private static FixedRateBond Bond(double coupon = 0.05, double redemption = 100, double notional = 100) =>
        new(Start, Start.AddYears(5), coupon, Frequency.Annual,
            paymentConvention: BusinessDayConvention.Unadjusted, redemption: redemption, notional: notional);
    private static FlatForward Curve(DateOnly? date = null) => new(date ?? Start, 0.04, DayCounter.Actual365Fixed);
    private static void Near(double expected, double actual, double tolerance = 1e-9) =>
        Assert.True(Math.Abs(expected - actual) <= tolerance, $"expected {expected:G17}, actual {actual:G17}, tolerance {tolerance}");
    private static BondExercise Right(DateOnly date, double price, BondExerciseType type = BondExerciseType.Call,
        BondExercisePriceType quote = BondExercisePriceType.Clean) => new(date, price, type, quote);

    [Fact]
    public void EmptyAndExpiredSchedulesMatchSeasonedStraightBond()
    {
        var bond = Bond(redemption: 103, notional: 1_000_000);
        var valuation = Start.AddMonths(19);
        var settlement = valuation.AddDays(3);
        var curve = Curve(valuation);
        foreach (var rights in new[] { Array.Empty<BondExercise>(), new[] { Right(Start.AddYears(1), 1) } })
        {
            var result = new CallableFixedRateBond(bond, rights).Price(curve, 0.03, 0.01, 0.1, settlement);
            Near(bond.DirtyPrice(curve, settlement), result.DirtyPrice);
            Near(bond.CleanPrice(curve, settlement), result.CleanPrice);
            Near(result.DirtyPrice * curve.DiscountFactor(settlement) * 10000, result.Npv, 1e-5);
        }
    }

    [Fact]
    public void HolderAndIssuerBoundsAndAdditionalRights()
    {
        var bond = Bond();
        var curve = Curve();
        var dates = Enumerable.Range(1, 4).Select(Start.AddYears).ToArray();
        var call = new CallableFixedRateBond(bond, dates.Select(d => Right(d, 100))).Price(curve, 0.03, 0.01);
        var put = new CallableFixedRateBond(bond, dates.Select(d => Right(d, 100, BondExerciseType.Put))).Price(curve, 0.03, 0.01);
        Assert.True(call.DirtyPrice < bond.DirtyPrice(curve));
        Assert.True(put.DirtyPrice > bond.DirtyPrice(curve));
        var single = new CallableFixedRateBond(bond, new[] { Right(dates[2], 100) }).Price(curve, 0.03, 0.01);
        Assert.True(call.DirtyPrice <= single.DirtyPrice + 1e-8);
    }

    [Theory]
    [InlineData(BondExerciseType.Call, 1.0)]
    [InlineData(BondExerciseType.Put, 1000.0)]
    public void DeepExercisePaysCouponThenExerciseInsteadOfRedemption(BondExerciseType type, double strike)
    {
        var bond = Bond(redemption: 103);
        var date = Start.AddYears(1);
        var curve = Curve();
        var result = new CallableFixedRateBond(bond, new[] { Right(date, strike, type) }).Price(curve, 0.03, 0.0);
        Near((5 + strike) * curve.DiscountFactor(date), result.DirtyPrice);
    }

    [Fact]
    public void CleanAndDirtyExerciseAgreeBetweenCouponsAndAtSettlement()
    {
        var bond = Bond();
        var date = Start.AddMonths(17);
        var curve = Curve(Start.AddMonths(3));
        var clean = new CallableFixedRateBond(bond, new[] { Right(date, 90) });
        var dirty = new CallableFixedRateBond(bond, new[] { Right(date, 90 + bond.AccruedInterest(date), quote: BondExercisePriceType.Dirty) });
        Near(clean.Price(curve, 0.03, 0.01).DirtyPrice, dirty.Price(curve, 0.03, 0.01).DirtyPrice);
        var immediate = clean.Price(Curve(date), 0.03, 0.01);
        Near(90, immediate.CleanPrice);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(1e-10)]
    public void DeterministicLimitMatchesIndependentCashFlowRecursion(double volatility)
    {
        var bond = Bond();
        var curve = Curve();
        var rights = new[] { Right(Start.AddYears(2), 101), Right(Start.AddYears(4), 102, BondExerciseType.Put) };
        // Independent scalar recursion: coupon paid before the ex-coupon exercise decision.
        var value = 105.0;
        for (var year = 4; year >= 1; year--)
        {
            value *= curve.DiscountFactor(Start.AddYears(year + 1)) / curve.DiscountFactor(Start.AddYears(year));
            if (year == 4) value = Math.Max(value, 102);
            if (year == 2) value = Math.Min(value, 101);
            value += 5;
        }
        value *= curve.DiscountFactor(Start.AddYears(1));
        Near(value, new CallableFixedRateBond(bond, rights).Price(curve, 0.03, volatility).DirtyPrice, 1e-8);
    }

    [Fact]
    public void EuropeanZeroCouponReferenceConvergesToIndependentAnalyticValue()
    {
        // Python stdlib erf reference in samples/CallableBond/reference.py, no production pricing code.
        // 5Y zero coupon, exercise 2Y, actual/365 times (maturity includes leap day), K=90.
        var bond = Bond(0);
        var curve = Curve();
        var callable = new CallableFixedRateBond(bond, new[] { Right(Start.AddYears(2), 90) });
        const double reference = 81.085659539099;
        var coarse = callable.Price(curve, 0.03, 0.01, 0.25).DirtyPrice;
        var fine = callable.Price(curve, 0.03, 0.01, 0.025).DirtyPrice;
        Near(reference, fine, 0.005);
        Assert.True(Math.Abs(fine - reference) < Math.Abs(coarse - reference));
    }

    [Theory]
    [InlineData(BondExerciseType.Call, 102.991410966690)]
    [InlineData(BondExerciseType.Put, 104.399704764712)]
    public void CouponBondMatchesIndependentEuropeanOptionReference(BondExerciseType type, double reference)
    {
        var product = new CallableFixedRateBond(Bond(), new[] { Right(Start.AddYears(4), 100, type) });
        Near(reference, product.Price(Curve(), 0.03, 0.01, 0.0125).DirtyPrice, 0.001);
    }

    [Fact]
    public void IrregularRolledScheduleMatchesStraightAndCleanDirtyQuotes()
    {
        var bond = new FixedRateBond(new DateOnly(2024, 3, 10), new DateOnly(2030, 5, 15), 0.045,
            Frequency.Semiannual, settlementDays: 2, redemption: 102, notional: 100000);
        var curve = Curve(new DateOnly(2026, 8, 20));
        var empty = new CallableFixedRateBond(bond, Array.Empty<BondExercise>()).Price(curve, 0, 0.012);
        Near(bond.DirtyPrice(curve), empty.DirtyPrice);
        Near(bond.CleanPrice(curve), empty.CleanPrice);
        Near(bond.Npv(curve), empty.Npv, 1e-6);
        var exercise = bond.Coupons[6].PaymentDate;
        var clean = new CallableFixedRateBond(bond, new[] { Right(exercise, 90) }).Price(curve, 0, 0.012);
        var dirty = new CallableFixedRateBond(bond, new[] { Right(exercise, 90 + bond.AccruedInterest(exercise), quote: BondExercisePriceType.Dirty) }).Price(curve, 0, 0.012);
        Near(clean.DirtyPrice, dirty.DirtyPrice);
        Assert.True(clean.DirtyPrice < empty.DirtyPrice);
    }

    [Fact]
    public void ExCouponStraightBondIsSupportedButActiveDetachedRightsAreRejected()
    {
        var bond = new FixedRateBond(Start, Start.AddYears(5), 0.05, Frequency.Annual,
            paymentConvention: BusinessDayConvention.Unadjusted, exCouponDays: 7);
        var curve = Curve(Start.AddYears(1).AddDays(-3));
        var empty = new CallableFixedRateBond(bond, Array.Empty<BondExercise>());
        Near(bond.DirtyPrice(curve), empty.Price(curve, 0.03, 0.01).DirtyPrice);
        var active = new CallableFixedRateBond(bond, new[] { Right(Start.AddYears(2), 100) });
        Assert.Throws<NotSupportedException>(() => active.Price(curve, 0.03, 0.01));
    }

    [Fact]
    public void RejectsInvalidAndAmbiguousSchedules()
    {
        var bond = Bond();
        var date = Start.AddYears(1);
        Assert.Throws<ArgumentException>(() => new CallableFixedRateBond(bond, new[] { Right(date, 100), Right(date, 100, BondExerciseType.Put) }));
        Assert.Throws<ArgumentException>(() => new CallableFixedRateBond(bond, new[] { Right(date.AddDays(1), 100), Right(date, 100) }));
        Assert.Throws<ArgumentException>(() => new CallableFixedRateBond(bond, new[] { Right(Start.AddDays(-1), 100) }));
        Assert.Throws<ArgumentException>(() => new CallableFixedRateBond(bond, new[] { Right(bond.FinalPaymentDate, 100) }));
        Assert.Throws<ArgumentException>(() => new CallableFixedRateBond(bond, new[] { Right(date, double.NaN) }));
        Assert.Throws<ArgumentException>(() => new CallableFixedRateBond(bond, new[] { Right(date, -1) }));
        Assert.Throws<ArgumentException>(() => new CallableFixedRateBond(bond, new[] { Right(date, 100, (BondExerciseType)42) }));
        Assert.Throws<ArgumentException>(() => new CallableFixedRateBond(bond, new[] { Right(date, 100, quote: (BondExercisePriceType)42) }));
        var product = new CallableFixedRateBond(bond, Array.Empty<BondExercise>());
        Assert.Throws<ArgumentOutOfRangeException>(() => product.Price(Curve(), -1, 0.01));
        Assert.Throws<ArgumentOutOfRangeException>(() => product.Price(Curve(), 0.03, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => product.Price(Curve(), 0.03, 0.01, 0));
        Assert.Throws<ArgumentException>(() => product.Price(Curve(), 0.03, 0.01, settlement: Start.AddDays(-1)));
        Assert.Throws<ArgumentException>(() => product.Price(Curve(), 0.03, 0.01, settlement: bond.FinalPaymentDate));
    }
}
