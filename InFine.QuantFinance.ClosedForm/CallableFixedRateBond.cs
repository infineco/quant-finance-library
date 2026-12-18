using System;
using System.Collections.Generic;
using System.Linq;
using InFine.QuantFinance.Market;

namespace InFine.QuantFinance.ClosedForm;

/// <summary>Issuer call or investor put, applied to the ex-coupon continuation value.</summary>
public enum BondExerciseType { Call, Put }
/// <summary>Dirty includes accrued interest; clean adds the underlying bond's accrued interest on exercise.</summary>
public enum BondExercisePriceType { Clean, Dirty }
/// <summary>An exact, unadjusted exercise date and price per 100 face. No notice period or payment delay.</summary>
public readonly record struct BondExercise(DateOnly Date, double Price, BondExerciseType Type,
    BondExercisePriceType PriceType = BondExercisePriceType.Clean);
/// <summary>Settlement prices per 100 and currency NPV at the curve reference date.</summary>
public readonly record struct CallableBondPrice(double DirtyPrice, double CleanPrice, double Npv);

/// <summary>A fixed-rate bond with discrete issuer calls and/or investor puts, priced on the shared Hull–White tree.
/// Coupons on exercise dates are paid first. Exercise replaces all subsequent flows, including redemption.
/// Simultaneous rights are rejected. Dates before settlement have expired; a right on settlement is live.</summary>
public sealed class CallableFixedRateBond
{
    private readonly BondExercise[] exercises;
    public FixedRateBond Bond { get; }
    public IReadOnlyList<BondExercise> Exercises { get; }

    public CallableFixedRateBond(FixedRateBond bond, IEnumerable<BondExercise> exerciseSchedule)
    {
        ArgumentNullException.ThrowIfNull(bond);
        ArgumentNullException.ThrowIfNull(exerciseSchedule);
        Bond = bond;
        exercises = exerciseSchedule.ToArray();
        for (int i = 0; i < exercises.Length; i++)
        {
            var e = exercises[i];
            if (!Enum.IsDefined(e.Type) || !Enum.IsDefined(e.PriceType) || !double.IsFinite(e.Price) || e.Price < 0)
                throw new ArgumentException("Exercise type and quote must be defined and price finite and non-negative.", nameof(exerciseSchedule));
            if (e.Date < bond.IssueDate || e.Date >= bond.FinalPaymentDate)
                throw new ArgumentException("Exercise dates must be on or after issue and strictly before final payment.", nameof(exerciseSchedule));
            if (i > 0 && e.Date <= exercises[i - 1].Date)
                throw new ArgumentException("Exercise dates must be strictly increasing; simultaneous rights are ambiguous.", nameof(exerciseSchedule));
        }
        Exercises = Array.AsReadOnly(exercises);
    }

    /// <summary>Discounts entitled flows from the curve reference date, then divides by P(settlement).
    /// Settlement defaults to the bond's business-day settlement lag. A coupon on settlement belongs to the seller.
    /// The grid includes every payment and active exercise exactly; maxTimeStep is in curve years.
    /// Ex-coupon bonds with active rights are unsupported because detached coupon rights require a separate contract.</summary>
    public CallableBondPrice Price(IYieldCurve curve, double meanReversion, double volatility,
        double maxTimeStep = 0.05, DateOnly? settlement = null)
    {
        ArgumentNullException.ThrowIfNull(curve);
        HullWhiteTree.RequireNonNegative(meanReversion, nameof(meanReversion));
        HullWhiteTree.RequireNonNegative(volatility, nameof(volatility));
        if (!(maxTimeStep > 0) || !double.IsFinite(maxTimeStep)) throw new ArgumentOutOfRangeException(nameof(maxTimeStep));
        var settle = settlement ?? Bond.SettlementDate(curve.ReferenceDate);
        if (settle < curve.ReferenceDate || settle < Bond.IssueDate || settle >= Bond.FinalPaymentDate)
            throw new ArgumentException("Settlement must be on or after valuation and issue, and before final payment.", nameof(settlement));
        var active = exercises.Where(e => e.Date >= settle).ToArray();
        if (Bond.ExCouponDays > 0 && active.Length > 0)
            throw new NotSupportedException("Detached ex-coupon rights with active exercise are not supported.");
        var flows = new Dictionary<DateOnly, double>();
        bool first = true;
        foreach (var coupon in Bond.Coupons)
        {
            if (coupon.PaymentDate <= settle) continue;
            bool detached = first && Bond.ExCouponDays > 0 &&
                settle >= Bond.Schedule.Calendar.Advance(coupon.PaymentDate, -Bond.ExCouponDays);
            first = false;
            if (!detached) AddFlow(coupon.PaymentDate, coupon.Amount * 100 / Bond.Notional);
        }
        AddFlow(Bond.FinalPaymentDate, Bond.Redemption);
        var dates = flows.Keys.Concat(active.Select(e => e.Date)).Append(settle).Distinct().OrderBy(d => d).ToArray();
        var times = dates.Select(curve.TimeFromReference).ToArray();
        for (int i = 1; i < times.Length; i++)
            if (!(times[i] > times[i - 1]))
                throw new ArgumentException("Distinct event dates must have strictly increasing curve times.", nameof(curve));
        var tree = new HullWhiteTree(meanReversion, volatility, curve.DiscountFactor, times, maxTimeStep);
        var payments = flows.ToDictionary(f => tree.Level(curve.TimeFromReference(f.Key)), f => f.Value);
        var rights = active.ToDictionary(e => tree.Level(curve.TimeFromReference(e.Date)));
        var values = new double[tree.NodeCount(tree.StepCount)];
        for (int level = tree.StepCount; level >= 0; level--)
        {
            if (level < tree.StepCount) values = tree.Rollback(level, values);
            if (rights.TryGetValue(level, out var right))
            {
                double strike = right.Price + (right.PriceType == BondExercisePriceType.Clean ? Bond.AccruedInterest(right.Date) : 0);
                for (int j = 0; j < values.Length; j++)
                    values[j] = right.Type == BondExerciseType.Call ? Math.Min(values[j], strike) : Math.Max(values[j], strike);
            }
            // Backward ordering: apply exercise to ex-coupon continuation, then add today's coupon.
            if (payments.TryGetValue(level, out double payment))
                for (int j = 0; j < values.Length; j++) values[j] += payment;
        }
        double dirty = values[0] / curve.DiscountFactor(settle);
        return new CallableBondPrice(dirty, dirty - Bond.AccruedInterest(settle), values[0] * Bond.Notional / 100);

        void AddFlow(DateOnly date, double amount) => flows[date] = flows.GetValueOrDefault(date) + amount;
    }
}
