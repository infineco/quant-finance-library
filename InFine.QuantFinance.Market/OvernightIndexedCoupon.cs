using System;
using System.Collections.Generic;

namespace InFine.QuantFinance.Market
{
    /// <summary>
    /// A coupon paying the daily-compounded overnight rate of an <see cref="OvernightIndex"/> over an accrual period, plus a
    /// spread: <c>rate = (prod(1 + r_i tau_i) - 1) / tau + spread</c>, <c>amount = notional x rate x accrualYearFraction</c>.
    /// The spread is added to the compounded rate, it is not compounded (QuantLib's default).
    /// <para>
    /// <b>Observation grid.</b> The compounding runs over the business days of the index calendar. The first value date is the
    /// accrual start, rolled back (Preceding) when it is not a business day, the last one the accrual end, rolled forward
    /// (Following) when it is not one; the value dates between them are the successive business days. With accrual dates
    /// that are business days (the normal case) the value dates are exactly those and the rest of this paragraph only
    /// concerns the edge cases. Day <c>i</c> compounds the fixing of <see cref="FixingDates"/><c>[i]</c> for the
    /// weight <see cref="Weights"/><c>[i]</c>, a year fraction under the coupon day counter.
    /// </para>
    /// <para>
    /// <b>ISDA 2021 variants</b> (QuantLib 1.44 <c>OvernightIndexedCoupon</c> semantics, matched to 1e-12 by the tests):
    /// </para>
    /// <list type="bullet">
    /// <item><description>
    /// <b>Lookback</b> of <c>L</c> business days: the fixing for value date <c>d</c> is the one of <c>d</c> moved back by
    /// <c>L</c> business days of the index calendar.
    /// </description></item>
    /// <item><description>
    /// <b>Observation shift</b>, which needs a lookback to mean anything: the weights are the day counts between the
    /// shifted dates (the observation period), not between the interest dates, and the compounded rate is annualised
    /// over the observation period (<see cref="ObservationYearFraction"/>) instead of the accrual period. Without it the
    /// weights are the accrual day counts, whose sum is the accrual period, whatever the lookback. With a zero lookback the
    /// shift changes nothing. The coupon amount always accrues over the accrual period.
    /// <para>
    /// QuantLib 1.44 caveat: <c>OvernightIndexedCoupon</c> with <c>applyObservationShift</c> and <i>no</i> lookback argument
    /// (null, not 0), on accrual dates that are not business days, weights the fixings over the unclipped value dates but
    /// divides by the accrual period, which overstates the rate (3.6% for a 3.0% curve in a two-week test). This library follows
    /// the explicit <c>lookbackDays = 0</c> behaviour of QuantLib instead, which is the plain unshifted coupon.
    /// </para>
    /// </description></item>
    /// <item><description>
    /// <b>Lockout</b> of <c>K</c> business days: the fixings of the last <c>K</c> days are replaced by the fixing of the day
    /// before them (the cut-off date), so that the coupon is known <c>K</c> days before its end. With the ARRC rate
    /// cut-off convention, in which the cut-off date is <c>N</c> business days before the period end and the fixings
    /// from that date on equal its fixing, <c>K = N - 1</c>. <c>K</c> must be smaller than the number of days of the
    /// period. Lookback and lockout combine; the lockout counts days of the (possibly shifted) observation grid.
    /// </description></item>
    /// </list>
    /// <para>
    /// <b>Fixings.</b> Seen from a valuation date, a fixing date before it uses the history of the index (a missing one is an
    /// error naming the date), the valuation date itself uses the history when it holds the date and the curve otherwise,
    /// later dates are forecast from the curve with <see cref="OvernightIndex.ForecastFixing"/>. When every forecast
    /// fixing of the coupon is an exact sub-period of one contiguous stretch (no lockout, weights equal to the
    /// observation periods, the index day counter), the forecast part is computed as <c>P(first) / P(last)</c> without
    /// the daily loop; it differs from the daily product only by rounding.
    /// </para>
    /// <para>
    /// Not modelled: gearing, caps and floors, arithmetic averaging, compounding of the spread, ex-coupon dates, accrued
    /// amounts at an intermediate date. Instances are immutable; they refer to a mutable <see cref="OvernightIndex"/>
    /// history.
    /// </para>
    /// </summary>
    public sealed class OvernightIndexedCoupon
    {
        private readonly DateOnly[] _fixingDates;
        private readonly DateOnly[] _observationDates;
        private readonly double[] _weights;
        private readonly bool _telescopic;

        /// <summary>Creates a coupon.</summary>
        /// <param name="index">The overnight index.</param>
        /// <param name="accrualStart">First accrual date, normally a business day of the index calendar.</param>
        /// <param name="accrualEnd">Last accrual date, after <paramref name="accrualStart"/>.</param>
        /// <param name="paymentDate">The payment date.</param>
        /// <param name="notional">The notional.</param>
        /// <param name="spread">Added to the compounded rate.</param>
        /// <param name="lookbackDays">Lookback in business days, zero for none.</param>
        /// <param name="lockoutDays">Lockout in business days, zero for none.</param>
        /// <param name="observationShift">True for the observation-shift weights and annualisation; has no effect without a lookback.</param>
        /// <param name="dayCounter">Convention of the weights and of the accrual period; the index day counter when <c>null</c>.</param>
        /// <exception cref="ArgumentException">The accrual period is empty or reversed, or the lockout is not smaller than the number of days of the period.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The notional or the spread is not finite, or a lookback or lockout is negative.</exception>
        public OvernightIndexedCoupon(OvernightIndex index, DateOnly accrualStart, DateOnly accrualEnd, DateOnly paymentDate,
            double notional, double spread = 0.0, int lookbackDays = 0, int lockoutDays = 0, bool observationShift = false,
            IDayCounter? dayCounter = null)
        {
            ArgumentNullException.ThrowIfNull(index);
            if (accrualEnd <= accrualStart)
                throw new ArgumentException($"The accrual end {accrualEnd:yyyy-MM-dd} must be after the start {accrualStart:yyyy-MM-dd}.", nameof(accrualEnd));
            if (!double.IsFinite(notional))
                throw new ArgumentOutOfRangeException(nameof(notional), notional, "The notional must be finite.");
            if (!double.IsFinite(spread))
                throw new ArgumentOutOfRangeException(nameof(spread), spread, "The spread must be finite.");
            if (lookbackDays < 0)
                throw new ArgumentOutOfRangeException(nameof(lookbackDays), lookbackDays, "The lookback must not be negative.");
            if (lockoutDays < 0)
                throw new ArgumentOutOfRangeException(nameof(lockoutDays), lockoutDays, "The lockout must not be negative.");
            Index = index;
            AccrualStart = accrualStart;
            AccrualEnd = accrualEnd;
            PaymentDate = paymentDate;
            Notional = notional;
            Spread = spread;
            LookbackDays = lookbackDays;
            LockoutDays = lockoutDays;
            ObservationShift = observationShift;
            DayCounter = dayCounter ?? index.DayCounter;
            AccrualYearFraction = DayCounter.YearFraction(accrualStart, accrualEnd);

            var calendar = index.FixingCalendar;
            var first = calendar.Adjust(accrualStart, BusinessDayConvention.Preceding);
            var last = calendar.Adjust(accrualEnd, BusinessDayConvention.Following);
            var valueDates = new List<DateOnly> { first };
            for (var d = first; d < last;)
            {
                d = calendar.Advance(d, 1);
                valueDates.Add(d);
            }
            var n = valueDates.Count - 1;
            if (lockoutDays >= n)
                throw new ArgumentException($"The lockout of {lockoutDays} days must be smaller than the {n} fixing days of the period.", nameof(lockoutDays));

            _observationDates = new DateOnly[n + 1];
            for (var i = 0; i <= n; i++)
                _observationDates[i] = lookbackDays == 0 ? valueDates[i] : calendar.Advance(valueDates[i], -lookbackDays);

            _weights = new double[n];
            _fixingDates = new DateOnly[n];
            var observed = 0.0;
            // The shifted dates weight the fixings only when there is a lookback to shift by; without one the observation
            // period is the accrual period, whose interest dates are the value dates clipped at both ends (QuantLib
            // 1.44 with an explicit lookbackDays = 0; the two differ only for accrual dates that are not business days).
            var shifted = observationShift && lookbackDays > 0;
            for (var i = 0; i < n; i++)
            {
                var from = shifted ? _observationDates[i] : i == 0 ? accrualStart : valueDates[i];
                var to = shifted ? _observationDates[i + 1] : i == n - 1 ? accrualEnd : valueDates[i + 1];
                _weights[i] = DayCounter.YearFraction(from, to);
                observed += _weights[i];
                _fixingDates[i] = i < n - lockoutDays ? _observationDates[i] : _fixingDates[n - lockoutDays - 1];
            }
            ObservationYearFraction = observed;
            _telescopic = lockoutDays == 0
                && ReferenceEquals(DayCounter, index.DayCounter)
                && (shifted || (lookbackDays == 0 && accrualStart == first && accrualEnd == last));
        }

        /// <summary>The overnight index.</summary>
        public OvernightIndex Index { get; }

        /// <summary>First accrual date.</summary>
        public DateOnly AccrualStart { get; }

        /// <summary>Last accrual date.</summary>
        public DateOnly AccrualEnd { get; }

        /// <summary>The payment date.</summary>
        public DateOnly PaymentDate { get; }

        /// <summary>The notional.</summary>
        public double Notional { get; }

        /// <summary>The spread added to the compounded rate.</summary>
        public double Spread { get; }

        /// <summary>Lookback in business days, zero for none.</summary>
        public int LookbackDays { get; }

        /// <summary>Lockout in business days, zero for none.</summary>
        public int LockoutDays { get; }

        /// <summary>True when the observation-shift weights and annualisation are used.</summary>
        public bool ObservationShift { get; }

        /// <summary>The day counter of the weights and of the accrual period.</summary>
        public IDayCounter DayCounter { get; }

        /// <summary>The year fraction from <see cref="AccrualStart"/> to <see cref="AccrualEnd"/>, over which the amount accrues.</summary>
        public double AccrualYearFraction { get; }

        /// <summary>
        /// The sum of <see cref="Weights"/>, the denominator of the compounded rate: <see cref="AccrualYearFraction"/> without
        /// observation shift, the length of the shifted observation period with it.
        /// </summary>
        public double ObservationYearFraction { get; }

        /// <summary>The fixing date of each compounding day, after lookback and lockout. Not decreasing.</summary>
        public IReadOnlyList<DateOnly> FixingDates => _fixingDates;

        /// <summary>The year fraction weighting the fixing of each compounding day.</summary>
        public IReadOnlyList<double> Weights => _weights;

        /// <summary>
        /// The compounded rate plus the spread, seen from <paramref name="valuationDate"/>, with the forecasts read from
        /// <paramref name="forecastCurve"/>.
        /// </summary>
        /// <param name="forecastCurve">The projection curve; may be null when every fixing is in the past.</param>
        /// <param name="valuationDate">Fixings before this date, and on it when recorded, come from the index history.</param>
        /// <exception cref="InvalidOperationException">
        /// A past fixing is missing (the message names its date), or a fixing to forecast is before the curve's reference date.
        /// </exception>
        /// <exception cref="ArgumentNullException">A forecast is needed and <paramref name="forecastCurve"/> is null.</exception>
        public double Rate(IYieldCurve? forecastCurve, DateOnly valuationDate)
        {
            var n = _weights.Length;
            var growth = 1.0;
            var i = 0;
            for (; i < n; i++)
            {
                var date = _fixingDates[i];
                double fixing;
                if (date < valuationDate) fixing = Index.PastFixing(date);
                else if (date != valuationDate || !Index.TryGetFixing(date, out fixing)) break;
                growth *= 1.0 + fixing * _weights[i];
            }
            if (i < n)
            {
                ArgumentNullException.ThrowIfNull(forecastCurve);
                if (_fixingDates[i] < forecastCurve.ReferenceDate)
                    throw new InvalidOperationException(
                        $"The {Index.Name} fixing for {_fixingDates[i]:yyyy-MM-dd} is neither in the past (valuation date {valuationDate:yyyy-MM-dd}) nor on the forecast curve, which starts on {forecastCurve.ReferenceDate:yyyy-MM-dd}.");
                if (_telescopic)
                    growth *= forecastCurve.DiscountFactor(_observationDates[i]) / forecastCurve.DiscountFactor(_observationDates[n]);
                else
                    for (; i < n; i++)
                        growth *= 1.0 + Index.ForecastFixing(forecastCurve, _fixingDates[i]) * _weights[i];
            }
            return (growth - 1.0) / ObservationYearFraction + Spread;
        }

        /// <summary>The rate seen from the reference date of <paramref name="forecastCurve"/>.</summary>
        public double Rate(IYieldCurve forecastCurve)
        {
            ArgumentNullException.ThrowIfNull(forecastCurve);
            return Rate(forecastCurve, forecastCurve.ReferenceDate);
        }

        /// <summary>The coupon amount <c>notional x rate x accrual year fraction</c>.</summary>
        public double Amount(IYieldCurve? forecastCurve, DateOnly valuationDate) =>
            Notional * Rate(forecastCurve, valuationDate) * AccrualYearFraction;

        /// <summary>The coupon as a <see cref="LegCashFlow"/>, like the coupons of the other legs of the library.</summary>
        public LegCashFlow CashFlow(IYieldCurve? forecastCurve, DateOnly valuationDate)
        {
            var rate = Rate(forecastCurve, valuationDate);
            return new LegCashFlow(AccrualStart, AccrualEnd, PaymentDate, AccrualYearFraction, rate, Notional * rate * AccrualYearFraction);
        }
    }
}
