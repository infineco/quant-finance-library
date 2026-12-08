using System;
using System.Collections.Generic;

namespace InFine.QuantFinance.Market
{
    /// <summary>
    /// An overnight rate index such as €STR or SOFR. The fixing of a business day <c>d</c> of <see cref="FixingCalendar"/>
    /// is the simple rate, under <see cref="DayCounter"/>, earned from <c>d</c> to the next business day; the index
    /// has no fixing lag, i.e. the fixing is indexed by the first day of the period it applies to (QuantLib's
    /// <c>OvernightIndex</c> with zero fixing days). The publication delay of the real rate (one business day) is not
    /// modelled: a fixing is looked up by effective date, and it is the caller's decision, through the valuation date
    /// given to the coupons, whether a date is already known.
    /// <para>
    /// The index keeps the history of its past fixings, which is mutable state: instances returned by
    /// <see cref="Estr"/> and <see cref="Sofr"/> are new, with an empty history, so that two valuations never share
    /// fixings by accident. All members are thread-safe; the history is guarded by a lock.
    /// </para>
    /// </summary>
    public sealed class OvernightIndex
    {
        private readonly Dictionary<DateOnly, double> _fixings = new();

        /// <summary>Creates an index with an empty fixing history.</summary>
        /// <param name="name">A short name, used in diagnostics.</param>
        /// <param name="fixingCalendar">The calendar whose business days carry a fixing.</param>
        /// <param name="dayCounter">The convention converting the overnight period to a year fraction (Actual/360 for €STR and SOFR).</param>
        /// <exception cref="ArgumentException"><paramref name="name"/> is empty.</exception>
        public OvernightIndex(string name, IHolidayCalendar fixingCalendar, IDayCounter dayCounter)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            ArgumentNullException.ThrowIfNull(fixingCalendar);
            ArgumentNullException.ThrowIfNull(dayCounter);
            Name = name;
            FixingCalendar = fixingCalendar;
            DayCounter = dayCounter;
        }

        /// <summary>A new euro short-term rate (€STR) index: TARGET calendar, Actual/360.</summary>
        public static OvernightIndex Estr() => new("ESTR", TargetCalendar.Instance, Market.DayCounter.Actual360);

        /// <summary>
        /// A new Secured Overnight Financing Rate (SOFR) index: <see cref="UsGovernmentSecuritiesCalendar.Sofr"/> calendar,
        /// Actual/360.
        /// </summary>
        public static OvernightIndex Sofr() => new("SOFR", UsGovernmentSecuritiesCalendar.Sofr, Market.DayCounter.Actual360);

        /// <summary>The index name.</summary>
        public string Name { get; }

        /// <summary>The calendar whose business days carry a fixing.</summary>
        public IHolidayCalendar FixingCalendar { get; }

        /// <summary>The convention turning an overnight period into a year fraction.</summary>
        public IDayCounter DayCounter { get; }

        /// <summary>
        /// Records the fixing of <paramref name="date"/>, replacing any previous value for that date.
        /// </summary>
        /// <exception cref="ArgumentException"><paramref name="date"/> is not a business day of <see cref="FixingCalendar"/>.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="rate"/> is not finite.</exception>
        public void AddFixing(DateOnly date, double rate)
        {
            if (!FixingCalendar.IsBusinessDay(date))
                throw new ArgumentException($"{date:yyyy-MM-dd} is not a business day of the {FixingCalendar.Name} calendar, so {Name} has no fixing for it.", nameof(date));
            if (!double.IsFinite(rate))
                throw new ArgumentOutOfRangeException(nameof(rate), rate, "The fixing must be finite.");
            lock (_fixings) _fixings[date] = rate;
        }

        /// <summary>Records several fixings, as <see cref="AddFixing"/> does for each one.</summary>
        public void AddFixings(IEnumerable<KeyValuePair<DateOnly, double>> fixings)
        {
            ArgumentNullException.ThrowIfNull(fixings);
            foreach (var (date, rate) in fixings) AddFixing(date, rate);
        }

        /// <summary>True and the stored rate when a fixing is recorded for <paramref name="date"/>.</summary>
        public bool TryGetFixing(DateOnly date, out double rate)
        {
            lock (_fixings) return _fixings.TryGetValue(date, out rate);
        }

        /// <summary>The recorded fixing of <paramref name="date"/>.</summary>
        /// <exception cref="InvalidOperationException">No fixing is recorded for <paramref name="date"/>; the message names the date.</exception>
        public double PastFixing(DateOnly date) =>
            TryGetFixing(date, out var rate)
                ? rate
                : throw new InvalidOperationException($"Missing {Name} fixing for {date:yyyy-MM-dd}.");

        /// <summary>The end of the period to which the fixing of <paramref name="fixingDate"/> applies: the next business day.</summary>
        public DateOnly FixingPeriodEnd(DateOnly fixingDate) => FixingCalendar.Advance(fixingDate, 1);

        /// <summary>
        /// The fixing forecast from <paramref name="curve"/>: the simple rate of the period from <paramref name="fixingDate"/> to
        /// <see cref="FixingPeriodEnd"/>, <c>(P(d1) / P(d2) - 1) / tau</c> with <c>tau</c> the year fraction under <see cref="DayCounter"/>.
        /// </summary>
        /// <exception cref="ArgumentException"><paramref name="fixingDate"/> is not a business day of <see cref="FixingCalendar"/>.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="fixingDate"/> is before the reference date of the curve.</exception>
        public double ForecastFixing(IYieldCurve curve, DateOnly fixingDate)
        {
            ArgumentNullException.ThrowIfNull(curve);
            if (!FixingCalendar.IsBusinessDay(fixingDate))
                throw new ArgumentException($"{fixingDate:yyyy-MM-dd} is not a business day of the {FixingCalendar.Name} calendar, so {Name} has no fixing for it.", nameof(fixingDate));
            var end = FixingPeriodEnd(fixingDate);
            var tau = DayCounter.YearFraction(fixingDate, end);
            return (curve.DiscountFactor(fixingDate) / curve.DiscountFactor(end) - 1.0) / tau;
        }

        /// <summary>
        /// The fixing of <paramref name="fixingDate"/> as seen on <paramref name="valuationDate"/>: the recorded one for a date
        /// before the valuation date (it must exist), for the valuation date itself when it is recorded, and the forecast from
        /// <paramref name="curve"/> otherwise. A recorded fixing after the valuation date is ignored.
        /// </summary>
        /// <exception cref="InvalidOperationException">The fixing is in the past and not recorded; the message names the date.</exception>
        /// <exception cref="ArgumentNullException">A forecast is needed and <paramref name="curve"/> is null.</exception>
        public double Fixing(DateOnly fixingDate, IYieldCurve? curve, DateOnly valuationDate)
        {
            if (fixingDate < valuationDate) return PastFixing(fixingDate);
            if (fixingDate == valuationDate && TryGetFixing(fixingDate, out var known)) return known;
            ArgumentNullException.ThrowIfNull(curve);
            return ForecastFixing(curve, fixingDate);
        }

        /// <inheritdoc />
        public override string ToString() => Name;
    }
}
