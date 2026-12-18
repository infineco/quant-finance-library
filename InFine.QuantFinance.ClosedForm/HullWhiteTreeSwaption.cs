using System;
using System.Collections.Generic;
using System.Linq;

namespace InFine.QuantFinance.ClosedForm
{
    /// <summary>Physically settled, single-curve co-terminal Bermudan swaptions on a HullWhiteTree.</summary>
    public static class HullWhiteTreeSwaption
    {
        /// <summary>Prices the right to enter the remaining swap on selected reset dates.
        /// Periods must be contiguous, reset at period start and pay at period end, without payment lag.
        /// Exercise occurs after the previous coupon is paid, before the next period resets.
        /// Accruals are explicit and may differ from elapsed model time. Returns currency value.</summary>
        public static double Price(HullWhiteTree tree, SwaptionType type,
            IReadOnlyList<double> resetTimes, IReadOnlyList<double> paymentTimes,
            IReadOnlyList<double> accruals, IReadOnlyList<double> exerciseTimes,
            double fixedRate, double notional = 1)
        {
            if (tree == null) throw new ArgumentNullException(nameof(tree));
            if (type != SwaptionType.Payer && type != SwaptionType.Receiver) throw new ArgumentOutOfRangeException(nameof(type));
            if (!double.IsFinite(fixedRate)) throw new ArgumentOutOfRangeException(nameof(fixedRate));
            HullWhiteTree.RequireNonNegative(notional, nameof(notional));
            if (resetTimes == null || paymentTimes == null || accruals == null || exerciseTimes == null) throw new ArgumentNullException("schedule");
            int n = paymentTimes.Count;
            if (n == 0 || resetTimes.Count != n || accruals.Count != n || exerciseTimes.Count == 0) throw new ArgumentException("Inconsistent or empty schedules.");
            var coupons = new Dictionary<int, double>();
            for (int i = 0; i < n; i++)
            {
                if (!double.IsFinite(resetTimes[i]) || !double.IsFinite(paymentTimes[i]) || !(resetTimes[i] >= 0) || !(paymentTimes[i] > resetTimes[i])
                    || !(accruals[i] > 0) || !double.IsFinite(accruals[i]) || (i > 0 && resetTimes[i] != paymentTimes[i - 1]))
                    throw new ArgumentException("Periods must be finite, positive and contiguous with no payment lag.");
                tree.Level(resetTimes[i]);
                double coupon = fixedRate * accruals[i];
                if (!double.IsFinite(coupon)) throw new ArgumentException("Coupon overflow.");
                coupons.Add(tree.Level(paymentTimes[i]), coupon);
            }
            var exercises = new HashSet<int>();
            foreach (double t in exerciseTimes)
            {
                if (!resetTimes.Contains(t) || !exercises.Add(tree.Level(t))) throw new ArgumentException("Exercise dates must be distinct reset dates.");
            }
            int maturity = tree.Level(paymentTimes[n - 1]);
            var bond = Enumerable.Repeat(1.0 + coupons[maturity], tree.NodeCount(maturity)).ToArray();
            var option = new double[bond.Length];
            for (int i = maturity - 1; i >= 0; i--)
            {
                bond = tree.Rollback(i, bond);
                option = tree.Rollback(i, option);
                // Ex-coupon bond is the remaining fixed leg plus terminal principal.
                // The reset floating leg plus principal is par, so payer = 1 - bond.
                if (exercises.Contains(i))
                    for (int j = 0; j < option.Length; j++) option[j] = Math.Max(option[j], (int)type * (1 - bond[j]));
                if (coupons.TryGetValue(i, out double coupon))
                    for (int j = 0; j < bond.Length; j++) bond[j] += coupon;
            }
            return notional * option[0];
        }
    }
}
