namespace InFine.QuantFinance.Market
{
    /// <summary>
    /// Market conventions of an overnight indexed swap (OIS) used by <see cref="OisSwap.FromTenor"/>: a fixed leg against the
    /// compounded overnight rate of an <see cref="OvernightIndex"/>. The business-day calendar of both legs and of the
    /// spot lag is the fixing calendar of the index, as in QuantLib's <c>MakeOIS</c>.
    /// <para>
    /// Defaults shared with QuantLib 1.44 <c>OISRateHelper</c> / <c>MakeOIS</c> (each one is tested against it): both legs annual
    /// and generated backward (short front stub), every schedule date including the termination date rolled
    /// ModifiedFollowing, the fixed leg accrues with the index day counter, the end date is the start date plus the tenor
    /// before adjustment (so a "1W" swap ends 7 calendar days after the start, adjusted), and the payment date of both
    /// legs is the adjusted period end moved by the payment lag in business days. The presets differ from the bare
    /// QuantLib defaults in the payment lag only (QuantLib's default is zero, the markets' conventions are below), which
    /// QuantLib takes as an argument.
    /// </para>
    /// </summary>
    /// <param name="SpotLag">Business days from trade date to start date.</param>
    /// <param name="PaymentLagDays">Business days between the adjusted end of a period and its payment, on both legs.</param>
    /// <param name="Convention">Business-day convention of every schedule date, termination date included.</param>
    /// <param name="FixedFrequency">Coupon frequency of the fixed leg.</param>
    /// <param name="OvernightFrequency">Coupon frequency of the overnight leg.</param>
    /// <param name="EndOfMonth">
    /// The end-of-month rule of the maturity and the schedules. <c>null</c> (QuantLib's default) applies it exactly when the
    /// start date is the last business day of its month; for a month- or year-based tenor the maturity is then the last
    /// business day of its month.
    /// </param>
    /// <param name="FixedDayCounter">Accrual convention of the fixed leg; the index day counter when <c>null</c>.</param>
    /// <param name="PaymentCalendar">Calendar of the payment lag; the index fixing calendar when <c>null</c>.</param>
    /// <param name="PaymentConvention">Roll of the payment date when the payment lag is zero.</param>
    /// <param name="LookbackDays">Lookback of the overnight coupons in business days, zero for none (ISDA 2021 variants, see <see cref="OvernightIndexedCoupon"/>).</param>
    /// <param name="LockoutDays">Lockout of the overnight coupons in business days, zero for none.</param>
    /// <param name="ObservationShift">True for the observation-shift convention of the overnight coupons.</param>
    public sealed record OisConventions(
        int SpotLag,
        int PaymentLagDays,
        BusinessDayConvention Convention,
        Frequency FixedFrequency,
        Frequency OvernightFrequency,
        bool? EndOfMonth = null,
        IDayCounter? FixedDayCounter = null,
        IHolidayCalendar? PaymentCalendar = null,
        BusinessDayConvention PaymentConvention = BusinessDayConvention.Following,
        int LookbackDays = 0,
        int LockoutDays = 0,
        bool ObservationShift = false)
    {
        /// <summary>
        /// The euro €STR OIS (pair it with <see cref="OvernightIndex.Estr"/>): TARGET, spot lag 2, both legs annual Actual/360,
        /// ModifiedFollowing, payment lag 1 TARGET day, QuantLib's default end-of-month rule.
        /// </summary>
        public static OisConventions EstrOis { get; } = new(2, 1, BusinessDayConvention.ModifiedFollowing, Frequency.Annual, Frequency.Annual);

        /// <summary>
        /// The US SOFR OIS (pair it with <see cref="OvernightIndex.Sofr"/>): SOFR calendar, spot lag 2, both legs annual
        /// Actual/360, ModifiedFollowing, payment lag 2 business days, QuantLib's default end-of-month rule.
        /// </summary>
        public static OisConventions SofrOis { get; } = new(2, 2, BusinessDayConvention.ModifiedFollowing, Frequency.Annual, Frequency.Annual);
    }
}
