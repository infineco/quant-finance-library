using System;
using System.Collections.Generic;

namespace InFine.QuantFinance.Market
{
    /// <summary>
    /// Fluent builder of <see cref="Schedule"/>. Defaults: Backward generation, Short stub, WeekendsOnly calendar,
    /// ModifiedFollowing for every date (the termination date uses the same convention unless
    /// <see cref="WithTerminationConvention"/> says otherwise), no end-of-month rule, and a single period
    /// (<see cref="Frequency.Once"/>) until a tenor or frequency is given.
    /// </summary>
    public sealed class ScheduleBuilder
    {
        private readonly DateOnly _effective;
        private readonly DateOnly _termination;
        private Period? _tenor;
        private DateGenerationRule _rule = DateGenerationRule.Backward;
        private StubPolicy _stub = StubPolicy.Short;
        private IHolidayCalendar _calendar = WeekendsOnlyCalendar.Instance;
        private BusinessDayConvention _convention = BusinessDayConvention.ModifiedFollowing;
        private BusinessDayConvention? _terminationConvention;
        private bool _endOfMonth;
        private DateOnly? _firstDate;
        private DateOnly? _nextToLastDate;

        private DateOnly GridAnchor => _rule == DateGenerationRule.Backward ? _nextToLastDate ?? _termination : _firstDate ?? _effective;

        /// <summary>Starts a schedule running from <paramref name="effectiveDate"/> to <paramref name="terminationDate"/> (unadjusted).</summary>
        public ScheduleBuilder(DateOnly effectiveDate, DateOnly terminationDate)
        {
            _effective = effectiveDate;
            _termination = terminationDate;
        }

        /// <summary>Sets the regular step between dates, e.g. 6 months. Must be positive.</summary>
        public ScheduleBuilder WithTenor(Period tenor)
        {
            _tenor = tenor;
            return this;
        }

        /// <summary>Sets the regular step from a frequency; <see cref="Frequency.Once"/> gives a single period.</summary>
        public ScheduleBuilder WithFrequency(Frequency frequency)
        {
            _tenor = frequency == Frequency.Once ? null : frequency.ToPeriod();
            return this;
        }

        /// <summary>Sets the date generation rule.</summary>
        public ScheduleBuilder WithRule(DateGenerationRule rule)
        {
            _rule = rule;
            return this;
        }

        /// <summary>Sets whether a leftover period is a short or a long stub.</summary>
        public ScheduleBuilder WithStub(StubPolicy stub)
        {
            _stub = stub;
            return this;
        }

        /// <summary>Sets the calendar used to adjust the dates.</summary>
        public ScheduleBuilder WithCalendar(IHolidayCalendar calendar)
        {
            ArgumentNullException.ThrowIfNull(calendar);
            _calendar = calendar;
            return this;
        }

        /// <summary>Sets the business-day convention of every date (and of the termination date unless overridden).</summary>
        public ScheduleBuilder WithConvention(BusinessDayConvention convention)
        {
            _convention = convention;
            return this;
        }

        /// <summary>Sets a separate business-day convention for the termination date (e.g. Unadjusted).</summary>
        public ScheduleBuilder WithTerminationConvention(BusinessDayConvention convention)
        {
            _terminationConvention = convention;
            return this;
        }

        /// <summary>
        /// Sets the end-of-month rule: when the date the grid is anchored on is a month end, every generated date is
        /// the month end of its month. Applies to month- and year-based tenors only.
        /// <para>
        /// As in QuantLib, the grid is shifted from a calendar month end, but the interior dates are then snapped to the end of their
        /// month, and rolled with the convention, when the anchor is the last <em>business</em> day of its month (a Friday 30 October
        /// when the 31st is a Saturday counts). A generated date that rolls onto the same business day as its neighbour nearer the anchor
        /// is skipped (the effective date included), and a snapped next-to-last date that lands on or after the termination date is
        /// dropped.
        /// </para>
        /// </summary>
        public ScheduleBuilder WithEndOfMonth(bool endOfMonth = true)
        {
            _endOfMonth = endOfMonth;
            return this;
        }

        /// <summary>
        /// Fixes the end of the first period (the first date after the effective date), making the first period an explicit stub;
        /// regular dates are then generated from it. Must lie strictly between effective and termination dates.
        /// </summary>
        public ScheduleBuilder WithFirstDate(DateOnly? firstDate)
        {
            _firstDate = firstDate;
            return this;
        }

        /// <summary>
        /// Fixes the start of the last period (the last date before the termination date), making the last period an explicit stub;
        /// regular dates are then generated back from it. Must lie strictly between effective and termination dates.
        /// </summary>
        public ScheduleBuilder WithNextToLastDate(DateOnly? nextToLastDate)
        {
            _nextToLastDate = nextToLastDate;
            return this;
        }

        /// <summary>Generates the schedule.</summary>
        /// <exception cref="InvalidOperationException">The settings are inconsistent (see the message).</exception>
        public Schedule Build()
        {
            Validate();
            var unadjusted = GenerateUnadjusted();
            if (unadjusted.Length < 2)
                throw new InvalidOperationException($"Degenerate schedule: every date between {_effective} and {_termination} rolls onto the same business day.");
            var terminationConvention = _terminationConvention ?? _convention;
            var adjusted = new DateOnly[unadjusted.Length];
            // QuantLib snaps the interior dates to the end of their month when the seed of the grid is the last BUSINESS day of its
            // month (Calendar::isEndOfMonth), which is wider than the calendar month end that steers the grid itself: a 30 October
            // seed with a 31 October Saturday still gives 31 October interior dates, rolled back or forward by the convention.
            var snapToMonthEnds = _endOfMonth && _tenor is { TotalMonths: not null } && _rule != DateGenerationRule.Zero && IsLastBusinessDayOfMonth(GridAnchor);
            for (var i = 0; i < adjusted.Length; i++)
            {
                var interior = i > 0 && i < adjusted.Length - 1;
                adjusted[i] = interior && snapToMonthEnds
                    ? _calendar.Adjust(unadjusted[i].EndOfMonth(), _convention)
                    : _calendar.Adjust(unadjusted[i], i == adjusted.Length - 1 ? terminationConvention : _convention);
            }

            // QuantLib's last safety checks: the end-of-month snap can put the next-to-last date on or after the termination date (a
            // Backward or Forward grid whose last date is snapped to the termination month end), or the first interior date on or
            // before the first date; the interior date is then dropped and the end dates are kept.
            if (adjusted.Length >= 3 && adjusted[^2] >= adjusted[^1])
            {
                unadjusted = RemoveAt(unadjusted, unadjusted.Length - 2);
                adjusted = RemoveAt(adjusted, adjusted.Length - 2);
            }
            if (adjusted.Length >= 3 && adjusted[1] <= adjusted[0])
            {
                unadjusted = RemoveAt(unadjusted, 1);
                adjusted = RemoveAt(adjusted, 1);
            }

            // A February boundary can be a month end even on a grid anchored on 28 August.
            var useMonthEnds = _endOfMonth && GridAnchor.IsEndOfMonth();
            var regular = new bool[unadjusted.Length - 1];
            // Interior periods lie on the generation grid, hence are regular, except the one joining an explicit date on the side
            // opposite the grid anchor (a Backward first date, or a next-to-last date under the other rules) to wherever the
            // grid stopped: that one is a stub unless the explicit date happens to fall on the grid.
            var joinsFirstDate = _firstDate is { } fd && _rule == DateGenerationRule.Backward ? Array.IndexOf(unadjusted, fd) : -1;
            var joinsNextToLastDate = _nextToLastDate is { } nd && _rule != DateGenerationRule.Backward ? Array.IndexOf(unadjusted, nd) - 1 : -1;
            for (var i = 0; i < regular.Length; i++)
                regular[i] = _tenor is not { } tenor || _rule == DateGenerationRule.Zero
                    || (i > 0 && i < regular.Length - 1 && i != joinsFirstDate && i != joinsNextToLastDate)
                    || Shift(tenor, _rule, useMonthEnds, unadjusted[i], +1) == unadjusted[i + 1]
                    || Shift(tenor, _rule, useMonthEnds, unadjusted[i + 1], -1) == unadjusted[i];

            var effectiveTenor = _rule == DateGenerationRule.Zero ? null : _tenor;
            return new Schedule(unadjusted, adjusted, regular, effectiveTenor, _rule, useMonthEnds, _calendar, _convention, terminationConvention);
        }

        private static DateOnly[] RemoveAt(DateOnly[] dates, int index)
        {
            var result = new List<DateOnly>(dates);
            result.RemoveAt(index);
            return result.ToArray();
        }

        private bool IsLastBusinessDayOfMonth(DateOnly date) =>
            date >= _calendar.Adjust(date.EndOfMonth(), BusinessDayConvention.Preceding);

        // The date k steps of the tenor from the anchor. Computed from the anchor rather than by iterating, so that month-end
        // clamping (30 Jun + 1M = 30 Jul, not the 31 Jul a clamped 30 Apr + 3M would give) cannot accumulate.
        internal static DateOnly Shift(Period tenor, DateGenerationRule rule, bool endOfMonth, DateOnly anchor, int steps)
        {
            var shifted = tenor.Multiply(steps).AddTo(anchor, endOfMonth);
            return rule == DateGenerationRule.ThirdWednesday
                ? DateRules.NthWeekday(shifted.Year, shifted.Month, DayOfWeek.Wednesday, 3)
                : shifted;
        }

        private void Validate()
        {
            if (_termination <= _effective)
                throw new InvalidOperationException($"The termination date {_termination} must be after the effective date {_effective}.");
            if (_firstDate is { } first && (first <= _effective || first >= _termination))
                throw new InvalidOperationException($"The first date {first} must be strictly between the effective and termination dates.");
            if (_nextToLastDate is { } last && (last <= _effective || last >= _termination))
                throw new InvalidOperationException($"The next-to-last date {last} must be strictly between the effective and termination dates.");
            if (_firstDate is { } f && _nextToLastDate is { } l && f >= l)
                throw new InvalidOperationException($"The first date {f} must be before the next-to-last date {l}.");
            if (_rule == DateGenerationRule.Zero || _tenor is null)
            {
                if (_firstDate is not null || _nextToLastDate is not null)
                    throw new InvalidOperationException("First and next-to-last dates need a periodic schedule.");
                return;
            }
            if (_tenor.Value.Length <= 0)
                throw new InvalidOperationException($"The tenor {_tenor.Value} must be positive.");
            if (_rule == DateGenerationRule.ThirdWednesday)
            {
                if (_tenor.Value.TotalMonths is null)
                    throw new InvalidOperationException("The ThirdWednesday rule needs a month- or year-based tenor.");
                if (_endOfMonth)
                    throw new InvalidOperationException("The end-of-month rule cannot be combined with the ThirdWednesday rule.");
            }
        }

        private DateOnly[] GenerateUnadjusted()
        {
            var dates = new List<DateOnly> { _effective };
            if (_rule != DateGenerationRule.Zero && _tenor is { } tenor)
            {
                if (_firstDate is { } first) dates.Add(first);
                var interior = _rule == DateGenerationRule.Backward ? Backward(tenor) : Forward(tenor);
                dates.AddRange(interior);
                if (_nextToLastDate is { } last) dates.Add(last);
            }
            dates.Add(_termination);
            return SkipBusinessDayDuplicates(dates);
        }

        // QuantLib does not keep a generated date that falls on the same business day as the neighbour nearer the seed (30 June +
        // 1 year with a Saturday 30 June: a backward grid's 31 May and 30 May effective date would both roll to 30 May): the date
        // farther from the seed is dropped, the effective date included, and the explicit next-to-last date is always kept under
        // Backward, the first date under Forward. Under Forward the termination date is dropped when the date before it rolls to the
        // same day with the termination convention.
        private DateOnly[] SkipBusinessDayDuplicates(List<DateOnly> dates)
        {
            if (_rule == DateGenerationRule.Zero || _tenor is null) return dates.ToArray();
            DateOnly Roll(DateOnly d) => _calendar.Adjust(d, _convention);
            var kept = new List<DateOnly>();
            if (_rule == DateGenerationRule.Backward)
            {
                kept.Add(dates[^1]);
                for (var i = dates.Count - 2; i >= 0; i--)
                    if ((i == dates.Count - 2 && _nextToLastDate is not null) || Roll(kept[^1]) != Roll(dates[i]))
                        kept.Add(dates[i]);
                kept.Reverse();
                return kept.ToArray();
            }
            kept.Add(dates[0]);
            for (var i = 1; i < dates.Count - 1; i++)
                if ((i == 1 && _firstDate is not null) || Roll(kept[^1]) != Roll(dates[i]))
                    kept.Add(dates[i]);
            var terminationConvention = _terminationConvention ?? _convention;
            if (_calendar.Adjust(kept[^1], terminationConvention) != _calendar.Adjust(dates[^1], terminationConvention))
                kept.Add(dates[^1]);
            return kept.ToArray();
        }

        // Regular dates strictly between the lower bound (first date or effective date) and the seed (next-to-last or
        // termination date), generated backward from the seed. Returned in increasing order.
        private List<DateOnly> Backward(Period tenor)
        {
            var seed = GridAnchor;
            var lower = _firstDate ?? _effective;
            var found = new List<DateOnly>();
            DateOnly candidate;
            for (var k = 1; (candidate = Shift(tenor, _rule, _endOfMonth, seed, -k)) > lower; k++)
                found.Add(candidate);
            // candidate <= lower is the first grid date outside; strictly before the effective date means a front stub.
            var hasStub = _firstDate is null && candidate < _effective;
            if (hasStub && _stub == StubPolicy.Long && found.Count > 0)
                found.RemoveAt(found.Count - 1);
            found.Reverse();
            return found;
        }

        // Regular dates strictly between the seed (first date or effective date) and the upper bound (next-to-last or
        // termination date), generated forward from the seed.
        private List<DateOnly> Forward(Period tenor)
        {
            var seed = GridAnchor;
            var upper = _nextToLastDate ?? _termination;
            var found = new List<DateOnly>();
            DateOnly candidate;
            for (var k = 1; (candidate = Shift(tenor, _rule, _endOfMonth, seed, k)) < upper; k++)
                found.Add(candidate);
            var hasStub = _nextToLastDate is null && candidate > _termination;
            if (hasStub && _stub == StubPolicy.Long && found.Count > 0)
                found.RemoveAt(found.Count - 1);
            return found;
        }
    }
}
