using System;
using System.Collections.Generic;

namespace InFine.QuantFinance.Market
{
    /// <summary>
    /// An overnight indexed swap (OIS): a fixed leg against the daily-compounded rate of an <see cref="OvernightIndex"/>
    /// (€STR, SOFR) plus an optional spread, both legs paid on their own schedule, each coupon <see cref="PaymentLagDays"/>
    /// business days after its period end. It is a bootstrap input: <see cref="ImpliedRate(IYieldCurve)"/> is the par fixed rate and
    /// <see cref="MaturityDate"/> is the last payment date, QuantLib's <c>Pillar::LastRelevantDate</c> for an
    /// <c>OISRateHelper</c> (the discount factor at the last payment date is the unknown of the last pillar).
    /// <para>
    /// <b>Valuation.</b> Present values are at the reference date of the discount curve, include the payments strictly after
    /// that date (a payment on the valuation date is excluded, QuantLib's <c>DiscountingSwapEngine</c> default), and are
    /// per unit notional unless a method says <c>Npv</c>. The overnight coupons are those of
    /// <see cref="OvernightIndexedCoupon"/>: past fixings (before the valuation date, and on it when recorded) come from the
    /// history of <see cref="Index"/> (a missing one is an error naming the date), later ones are forecast from the
    /// forecast curve. A seasoned swap therefore needs the fixings of its current coupon in the index history. Pricing takes
    /// a discount curve and a forecast curve; the single-curve overloads use one curve for both, the framework of
    /// <see cref="PiecewiseYieldCurveBuilder"/>, where the floating leg of a swap without spread telescopes to
    /// <c>P(start) - P(end)</c> for a one-period leg.
    /// </para>
    /// <para>
    /// Not modelled: a notional schedule, averaging (arithmetic) of the overnight rate, spread compounding, rounding of
    /// the coupon rates.
    /// </para>
    /// </summary>
    public sealed class OisSwap : ICurveInstrument
    {
        private readonly AccrualPeriod[] _fixed;
        private readonly DateOnly[] _fixedPayments;
        private readonly OvernightIndexedCoupon[] _overnight;

        /// <summary>A swap from explicit leg schedules.</summary>
        /// <param name="fixedSchedule">Accrual schedule of the fixed leg.</param>
        /// <param name="overnightSchedule">Accrual schedule of the overnight leg.</param>
        /// <param name="index">The overnight index.</param>
        /// <param name="fixedRate">The fixed rate (<see cref="ParRate(IYieldCurve, IYieldCurve)"/> does not use it).</param>
        /// <param name="notional">Notional of both legs.</param>
        /// <param name="direction">Payer or receiver of the fixed leg.</param>
        /// <param name="overnightSpread">Spread added to the compounded overnight rate, not compounded.</param>
        /// <param name="paymentLagDays">Business days between a period end and its payment, on both legs.</param>
        /// <param name="paymentCalendar">Calendar of the payment lag; the index fixing calendar when <c>null</c>.</param>
        /// <param name="paymentConvention">Roll of the payment date when the lag is zero.</param>
        /// <param name="fixedDayCounter">Accrual convention of the fixed leg; the index day counter when <c>null</c>.</param>
        /// <param name="lookbackDays">Lookback of the overnight coupons in business days, zero for none.</param>
        /// <param name="lockoutDays">Lockout of the overnight coupons in business days, zero for none.</param>
        /// <param name="observationShift">True for the observation-shift convention of the overnight coupons.</param>
        /// <exception cref="ArgumentOutOfRangeException">A negative payment lag, direction unknown, a non-finite number, or an invalid coupon parameter.</exception>
        public OisSwap(Schedule fixedSchedule, Schedule overnightSchedule, OvernightIndex index, double fixedRate = 0.0,
            double notional = 1.0, SwapDirection direction = SwapDirection.Payer, double overnightSpread = 0.0, int paymentLagDays = 0,
            IHolidayCalendar? paymentCalendar = null, BusinessDayConvention paymentConvention = BusinessDayConvention.Following,
            IDayCounter? fixedDayCounter = null, int lookbackDays = 0, int lockoutDays = 0, bool observationShift = false)
        {
            ArgumentNullException.ThrowIfNull(fixedSchedule);
            ArgumentNullException.ThrowIfNull(overnightSchedule);
            ArgumentNullException.ThrowIfNull(index);
            if (!Enum.IsDefined(direction))
                throw new ArgumentOutOfRangeException(nameof(direction), direction, "Unknown swap direction.");
            if (!double.IsFinite(fixedRate))
                throw new ArgumentOutOfRangeException(nameof(fixedRate), fixedRate, "The fixed rate must be finite.");
            if (paymentLagDays < 0)
                throw new ArgumentOutOfRangeException(nameof(paymentLagDays), paymentLagDays, "The payment lag must not be negative.");
            var calendar = paymentCalendar ?? index.FixingCalendar;
            Index = index;
            FixedRate = fixedRate;
            Notional = notional;
            Direction = direction;
            OvernightSpread = overnightSpread;
            PaymentLagDays = paymentLagDays;
            FixedDayCounter = fixedDayCounter ?? index.DayCounter;
            var periods = fixedSchedule.GetAccrualPeriods(FixedDayCounter);
            _fixed = new AccrualPeriod[periods.Count];
            _fixedPayments = new DateOnly[periods.Count];
            for (var i = 0; i < _fixed.Length; i++)
            {
                _fixed[i] = periods[i];
                _fixedPayments[i] = PaymentDate(calendar, periods[i].End, paymentLagDays, paymentConvention);
            }
            var coupons = OvernightLeg.Build(overnightSchedule, index, notional, overnightSpread, lookbackDays, lockoutDays,
                observationShift, paymentLagDays, calendar, paymentConvention);
            _overnight = new OvernightIndexedCoupon[coupons.Count];
            for (var i = 0; i < _overnight.Length; i++) _overnight[i] = coupons[i];
        }

        /// <summary>
        /// A spot-starting swap of the given tenor: start = <see cref="OisConventions.SpotLag"/> business days after the trade date
        /// (on the index calendar), end = start + tenor before adjustment (see <see cref="FromDates"/> for the end-of-month rule).
        /// </summary>
        /// <param name="tradeDate">The trade date.</param>
        /// <param name="tenor">The tenor, e.g. "1W", "6M", "10Y".</param>
        /// <param name="index">The overnight index; its fixing calendar is the calendar of both legs.</param>
        /// <param name="conventions">The market conventions, e.g. <see cref="OisConventions.EstrOis"/>.</param>
        /// <param name="fixedRate">The fixed rate.</param>
        /// <param name="notional">The notional.</param>
        /// <param name="direction">Payer or receiver of the fixed leg.</param>
        /// <param name="overnightSpread">Spread added to the compounded overnight rate.</param>
        public static OisSwap FromTenor(DateOnly tradeDate, Period tenor, OvernightIndex index, OisConventions conventions,
            double fixedRate = 0.0, double notional = 1.0, SwapDirection direction = SwapDirection.Payer, double overnightSpread = 0.0) =>
            FromForwardTenor(tradeDate, new Period(0, PeriodUnit.Days), tenor, index, conventions, fixedRate, notional, direction, overnightSpread);

        /// <summary>
        /// A forward-starting swap: it starts <paramref name="forwardStart"/> after the spot date, rolled Following on the index
        /// calendar (Preceding for a negative forward start, as QuantLib does), and ends one <paramref name="tenor"/> later.
        /// </summary>
        public static OisSwap FromForwardTenor(DateOnly tradeDate, Period forwardStart, Period tenor, OvernightIndex index,
            OisConventions conventions, double fixedRate = 0.0, double notional = 1.0, SwapDirection direction = SwapDirection.Payer,
            double overnightSpread = 0.0)
        {
            ArgumentNullException.ThrowIfNull(index);
            ArgumentNullException.ThrowIfNull(conventions);
            var calendar = index.FixingCalendar;
            var spot = Deposit.SpotDate(tradeDate, calendar, conventions.SpotLag);
            var start = calendar.Adjust(forwardStart.AddTo(spot),
                forwardStart.Length < 0 ? BusinessDayConvention.Preceding : BusinessDayConvention.Following);
            return Build(start, null, tenor, index, conventions, fixedRate, notional, direction, overnightSpread);
        }

        /// <summary>
        /// A swap between explicit unadjusted start and end dates (either may be in the past for a seasoned swap). Both legs are
        /// generated backward with the conventions' frequencies, business-day convention and end-of-month rule, which
        /// follows QuantLib's <c>MakeOIS</c>: <see cref="OisConventions.EndOfMonth"/> applies to the schedules, and
        /// <c>null</c> means "when <paramref name="start"/> is the last business day of its month".
        /// </summary>
        public static OisSwap FromDates(DateOnly start, DateOnly end, OvernightIndex index, OisConventions conventions,
            double fixedRate = 0.0, double notional = 1.0, SwapDirection direction = SwapDirection.Payer, double overnightSpread = 0.0)
        {
            ArgumentNullException.ThrowIfNull(index);
            ArgumentNullException.ThrowIfNull(conventions);
            return Build(start, end, default, index, conventions, fixedRate, notional, direction, overnightSpread);
        }

        private static OisSwap Build(DateOnly start, DateOnly? explicitEnd, Period tenor, OvernightIndex index, OisConventions conventions,
            double fixedRate, double notional, SwapDirection direction, double overnightSpread)
        {
            var calendar = index.FixingCalendar;
            var endOfMonth = conventions.EndOfMonth ?? IsLastBusinessDayOfMonth(calendar, start);
            DateOnly end;
            if (explicitEnd is { } given) end = given;
            else
            {
                end = tenor.AddTo(start);
                if (endOfMonth && tenor.TotalMonths is not null && IsLastBusinessDayOfMonth(calendar, start))
                    end = calendar.Adjust(end.EndOfMonth(), BusinessDayConvention.Preceding);
            }
            Schedule Leg(Frequency frequency) => new ScheduleBuilder(start, end)
                .WithFrequency(frequency)
                .WithCalendar(calendar)
                .WithConvention(conventions.Convention)
                .WithEndOfMonth(endOfMonth)
                .Build();
            return new OisSwap(Leg(conventions.FixedFrequency), Leg(conventions.OvernightFrequency), index, fixedRate, notional, direction,
                overnightSpread, conventions.PaymentLagDays, conventions.PaymentCalendar, conventions.PaymentConvention,
                conventions.FixedDayCounter, conventions.LookbackDays, conventions.LockoutDays, conventions.ObservationShift);
        }

        // QuantLib's Calendar::isEndOfMonth: the date is not before the last business day of its month.
        internal static bool IsLastBusinessDayOfMonth(IHolidayCalendar calendar, DateOnly date) =>
            date >= calendar.Adjust(date.EndOfMonth(), BusinessDayConvention.Preceding);

        private static DateOnly PaymentDate(IHolidayCalendar calendar, DateOnly periodEnd, int lagDays, BusinessDayConvention convention) =>
            lagDays == 0 ? calendar.Adjust(periodEnd, convention) : calendar.Advance(periodEnd, lagDays);

        /// <summary>The overnight index.</summary>
        public OvernightIndex Index { get; }

        /// <summary>The fixed rate.</summary>
        public double FixedRate { get; }

        /// <summary>The notional of both legs.</summary>
        public double Notional { get; }

        /// <summary>Payer or receiver of the fixed leg.</summary>
        public SwapDirection Direction { get; }

        /// <summary>The spread added to the compounded overnight rate.</summary>
        public double OvernightSpread { get; }

        /// <summary>Business days between a period end and its payment, on both legs.</summary>
        public int PaymentLagDays { get; }

        /// <summary>The accrual convention of the fixed leg.</summary>
        public IDayCounter FixedDayCounter { get; }

        /// <summary>The fixed-leg accrual periods, on adjusted dates.</summary>
        public IReadOnlyList<AccrualPeriod> FixedPeriods => _fixed;

        /// <summary>The payment date of each fixed-leg period.</summary>
        public IReadOnlyList<DateOnly> FixedPaymentDates => _fixedPayments;

        /// <summary>The compounded overnight coupons, one per overnight-leg period.</summary>
        public IReadOnlyList<OvernightIndexedCoupon> OvernightCoupons => _overnight;

        /// <summary>The earliest accrual start of the two legs.</summary>
        public DateOnly StartDate => _fixed[0].Start < _overnight[0].AccrualStart ? _fixed[0].Start : _overnight[0].AccrualStart;

        /// <summary>The last accrual end of the two legs (before the payment lag).</summary>
        public DateOnly AccrualEndDate => _fixed[^1].End > _overnight[^1].AccrualEnd ? _fixed[^1].End : _overnight[^1].AccrualEnd;

        /// <summary>The last payment date of the two legs.</summary>
        public DateOnly LastPaymentDate
        {
            get
            {
                var last = _fixedPayments[^1] > _overnight[^1].PaymentDate ? _fixedPayments[^1] : _overnight[^1].PaymentDate;
                return last > AccrualEndDate ? last : AccrualEndDate;
            }
        }

        /// <summary>
        /// The last payment date (never before the accrual end): the discount factor there is the unknown of the swap's
        /// bootstrap pillar, as <c>Pillar::LastRelevantDate</c> of QuantLib's <c>OISRateHelper</c>.
        /// </summary>
        public DateOnly MaturityDate => LastPaymentDate;

        /// <summary>
        /// The fixed-leg annuity per unit notional, <c>A = sum tau_i P(T_i)</c> over the fixed coupons paid after the discount curve's
        /// reference date, <c>T_i</c> the payment dates.
        /// </summary>
        public double FixedLegAnnuity(IYieldCurve discountCurve)
        {
            ArgumentNullException.ThrowIfNull(discountCurve);
            var valuation = discountCurve.ReferenceDate;
            var annuity = 0.0;
            for (var i = 0; i < _fixed.Length; i++)
                if (_fixedPayments[i] > valuation)
                    annuity += _fixed[i].YearFraction * discountCurve.DiscountFactor(_fixedPayments[i]);
            return annuity;
        }

        /// <summary>
        /// The overnight-leg annuity per unit notional, <c>sum tau_j P(T_j)</c> over the coupons paid after the reference date: the
        /// value of one unit of spread.
        /// </summary>
        public double OvernightLegAnnuity(IYieldCurve discountCurve)
        {
            ArgumentNullException.ThrowIfNull(discountCurve);
            var valuation = discountCurve.ReferenceDate;
            var annuity = 0.0;
            foreach (var coupon in _overnight)
                if (coupon.PaymentDate > valuation)
                    annuity += coupon.AccrualYearFraction * discountCurve.DiscountFactor(coupon.PaymentDate);
            return annuity;
        }

        /// <summary>
        /// The overnight-leg present value per unit notional, <c>sum tau_j (R_j + spread) P_d(T_j)</c> over the coupons paid after the
        /// discount curve's reference date, <c>R_j</c> the compounded rate of the coupon seen from that date (history for the past
        /// fixings, <paramref name="forecastCurve"/> for the others).
        /// </summary>
        /// <exception cref="InvalidOperationException">A past fixing is missing, or a fixing to forecast precedes the forecast curve's reference date.</exception>
        public double OvernightLegPresentValue(IYieldCurve discountCurve, IYieldCurve forecastCurve)
        {
            ArgumentNullException.ThrowIfNull(discountCurve);
            ArgumentNullException.ThrowIfNull(forecastCurve);
            var valuation = discountCurve.ReferenceDate;
            var pv = 0.0;
            foreach (var coupon in _overnight)
                if (coupon.PaymentDate > valuation)
                    pv += coupon.AccrualYearFraction * coupon.Rate(forecastCurve, valuation) * discountCurve.DiscountFactor(coupon.PaymentDate);
            return pv;
        }

        /// <summary>Single-curve overnight-leg present value per unit notional.</summary>
        public double OvernightLegPresentValue(IYieldCurve curve) => OvernightLegPresentValue(curve, curve);

        /// <summary>
        /// The fixed rate that sets the value to zero: overnight-leg value (spread included) over fixed-leg annuity. This is the
        /// quote of an OIS.
        /// </summary>
        public double ParRate(IYieldCurve discountCurve, IYieldCurve forecastCurve) =>
            OvernightLegPresentValue(discountCurve, forecastCurve) / FixedLegAnnuity(discountCurve);

        /// <summary>Single-curve par rate.</summary>
        public double ParRate(IYieldCurve curve) => ParRate(curve, curve);

        /// <inheritdoc />
        public double ImpliedRate(IYieldCurve curve) => ParRate(curve, curve);

        /// <summary>
        /// The par rate with separate curves: the swap is discounted on <paramref name="discountCurve"/> and its overnight rates
        /// projected on <paramref name="forecastCurve"/>. It is what an OIS quote implies when the curve being bootstrapped is a
        /// projection curve and the discount curve is given (see <see cref="PiecewiseYieldCurveBuilder.WithDiscountCurve"/>).
        /// </summary>
        public double ImpliedRate(IYieldCurve discountCurve, IYieldCurve forecastCurve) => ParRate(discountCurve, forecastCurve);

        /// <summary>
        /// The value at the discount curve's reference date: <c>N (overnight value - K A)</c> for a payer, the opposite for a receiver.
        /// </summary>
        public double Npv(IYieldCurve discountCurve, IYieldCurve forecastCurve)
        {
            var payer = OvernightLegPresentValue(discountCurve, forecastCurve) - FixedRate * FixedLegAnnuity(discountCurve);
            return Notional * (Direction == SwapDirection.Payer ? payer : -payer);
        }

        /// <summary>Single-curve value.</summary>
        public double Npv(IYieldCurve curve) => Npv(curve, curve);

        /// <summary>
        /// The overnight spread that sets the value to zero at the fixed rate of the swap, replacing <see cref="OvernightSpread"/>:
        /// <c>(K A_fixed - (overnight value - spread A_overnight)) / A_overnight</c>.
        /// </summary>
        public double ParSpread(IYieldCurve discountCurve, IYieldCurve forecastCurve)
        {
            var overnightAnnuity = OvernightLegAnnuity(discountCurve);
            var indexLeg = OvernightLegPresentValue(discountCurve, forecastCurve) - OvernightSpread * overnightAnnuity;
            return (FixedRate * FixedLegAnnuity(discountCurve) - indexLeg) / overnightAnnuity;
        }

        /// <summary>Single-curve par spread.</summary>
        public double ParSpread(IYieldCurve curve) => ParSpread(curve, curve);

        /// <summary>
        /// The PV01: the value of one basis point of fixed rate, <c>N A_fixed x 1e-4</c> (positive). A payer's value falls by this
        /// much, a receiver's rises, when the fixed rate rises by one basis point.
        /// </summary>
        public double Pv01(IYieldCurve discountCurve) => Notional * FixedLegAnnuity(discountCurve) * 1e-4;

        /// <summary>The fixed-leg coupons (rate <see cref="FixedRate"/>, amounts for <see cref="Notional"/>, unsigned), paid or not.</summary>
        public IReadOnlyList<LegCashFlow> FixedLegCashFlows()
        {
            var flows = new LegCashFlow[_fixed.Length];
            for (var i = 0; i < flows.Length; i++)
            {
                var p = _fixed[i];
                flows[i] = new LegCashFlow(p.Start, p.End, _fixedPayments[i], p.YearFraction, FixedRate, Notional * FixedRate * p.YearFraction);
            }
            return flows;
        }

        /// <summary>
        /// The overnight-leg coupons (compounded rate plus spread, amounts for <see cref="Notional"/>, unsigned) seen from
        /// <paramref name="valuationDate"/>: fixings before it come from the index history, the others from
        /// <paramref name="forecastCurve"/>, which may be <c>null</c> when every fixing is in the past.
        /// </summary>
        public IReadOnlyList<LegCashFlow> OvernightLegCashFlows(IYieldCurve? forecastCurve, DateOnly valuationDate)
        {
            var flows = new LegCashFlow[_overnight.Length];
            for (var i = 0; i < flows.Length; i++) flows[i] = _overnight[i].CashFlow(forecastCurve, valuationDate);
            return flows;
        }

        /// <summary>The overnight-leg coupons seen from the reference date of <paramref name="forecastCurve"/>.</summary>
        public IReadOnlyList<LegCashFlow> OvernightLegCashFlows(IYieldCurve forecastCurve)
        {
            ArgumentNullException.ThrowIfNull(forecastCurve);
            return OvernightLegCashFlows(forecastCurve, forecastCurve.ReferenceDate);
        }
    }
}
