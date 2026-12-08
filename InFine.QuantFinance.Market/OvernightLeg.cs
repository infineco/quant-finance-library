using System;
using System.Collections.Generic;

namespace InFine.QuantFinance.Market
{
    /// <summary>Builds legs of <see cref="OvernightIndexedCoupon"/>.</summary>
    public static class OvernightLeg
    {
        /// <summary>
        /// One coupon per accrual period of <paramref name="schedule"/>, accruing between its adjusted dates and paid
        /// <paramref name="paymentLagDays"/> business days of <paramref name="paymentCalendar"/> after the adjusted period end
        /// (the end itself, rolled with <paramref name="paymentConvention"/>, when the lag is zero). All coupons share the
        /// same notional, spread and ISDA 2021 conventions.
        /// </summary>
        /// <param name="schedule">The accrual schedule; its calendar is the default payment calendar.</param>
        /// <param name="index">The overnight index.</param>
        /// <param name="notional">The notional of every coupon.</param>
        /// <param name="spread">Spread added to every compounded rate.</param>
        /// <param name="lookbackDays">Lookback in business days, zero for none.</param>
        /// <param name="lockoutDays">Lockout in business days, zero for none.</param>
        /// <param name="observationShift">True for the observation-shift convention.</param>
        /// <param name="paymentLagDays">Business days between the period end and the payment (2 for a standard SOFR swap, 1 for €STR).</param>
        /// <param name="paymentCalendar">The payment calendar; the schedule's calendar when <c>null</c>.</param>
        /// <param name="paymentConvention">Roll of the payment date when the lag is zero.</param>
        /// <param name="dayCounter">Convention of the coupons; the index day counter when <c>null</c>.</param>
        /// <exception cref="ArgumentOutOfRangeException">A negative payment lag, or an invalid coupon parameter.</exception>
        public static IReadOnlyList<OvernightIndexedCoupon> Build(Schedule schedule, OvernightIndex index, double notional,
            double spread = 0.0, int lookbackDays = 0, int lockoutDays = 0, bool observationShift = false,
            int paymentLagDays = 0, IHolidayCalendar? paymentCalendar = null,
            BusinessDayConvention paymentConvention = BusinessDayConvention.Following, IDayCounter? dayCounter = null)
        {
            ArgumentNullException.ThrowIfNull(schedule);
            ArgumentNullException.ThrowIfNull(index);
            if (paymentLagDays < 0)
                throw new ArgumentOutOfRangeException(nameof(paymentLagDays), paymentLagDays, "The payment lag must not be negative.");
            var calendar = paymentCalendar ?? schedule.Calendar;
            var dates = schedule.AdjustedDates;
            var coupons = new OvernightIndexedCoupon[schedule.PeriodCount];
            for (var i = 0; i < coupons.Length; i++)
            {
                var paymentDate = paymentLagDays == 0
                    ? calendar.Adjust(dates[i + 1], paymentConvention)
                    : calendar.Advance(dates[i + 1], paymentLagDays);
                coupons[i] = new OvernightIndexedCoupon(index, dates[i], dates[i + 1], paymentDate, notional, spread,
                    lookbackDays, lockoutDays, observationShift, dayCounter);
            }
            return coupons;
        }
    }
}
