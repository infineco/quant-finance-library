using System;

namespace InFine.QuantFinance.Market
{
    /// <summary>
    /// The US government securities (bond market) calendar, following the SIFMA recommended full closings: New Year's Day,
    /// Martin Luther King Jr. Day (third Monday of January, from 1983), Washington's Birthday (third Monday of February),
    /// Good Friday, Memorial Day (last Monday of May, from 1971), Juneteenth (from 2022), Independence Day, Labor Day
    /// (first Monday of September), Columbus Day (second Monday of October, from 1971), Veterans Day, Thanksgiving (fourth
    /// Thursday of November) and Christmas Day.
    /// <para>
    /// Observance: Independence Day, Juneteenth and Christmas move to the preceding Friday when they fall on a Saturday and
    /// to the following Monday when they fall on a Sunday. New Year's Day and Veterans Day move to the following Monday
    /// when they fall on a Sunday only: a Saturday 1 January or 11 November gives no Friday closing.
    /// </para>
    /// <para>
    /// Two shared instances exist, differing only on Good Friday. <see cref="Instance"/> is the bond-market calendar: Good
    /// Friday is a closing except when it is the first Friday of April (1 to 7 April), the day of the US employment report,
    /// on which SIFMA recommends an early close rather than a full one (1996, 1999, 2007, 2010, 2012, 2015, 2021, 2023, 2026...).
    /// The rule starts in 1995: QuantLib keeps the 1 April 1994 Good Friday closed.
    /// <see cref="Sofr"/> is the calendar of the Secured Overnight Financing Rate: every Good Friday is a closing, i.e. no
    /// SOFR is fixed for it, as in QuantLib's <c>UnitedStates(SOFR)</c>. Use <see cref="Sofr"/> for SOFR coupons and swaps.
    /// </para>
    /// <para>
    /// Special closings modelled: 11 June 2004 (President Reagan's funeral), 30 October 2012 (Hurricane Sandy) and
    /// 5 December 2018 (President Bush's funeral). Not modelled: 9 January 2025 (national day of mourning for President
    /// Carter, a SIFMA recommended closing); neither is it in QuantLib 1.44.
    /// </para>
    /// <para>
    /// Both instances agree day for day with QuantLib 1.44 <c>UnitedStates(GovernmentBond)</c> and <c>UnitedStates(SOFR)</c>
    /// over 1990 to 2070 (checked on every day by the test suite). The Good Friday treatment of the two instances is
    /// QuantLib's: it was checked against QuantLib only, not against the SIFMA and Federal Reserve Bank of New York
    /// publications of every year.
    /// </para>
    /// </summary>
    public sealed class UsGovernmentSecuritiesCalendar : HolidayCalendar
    {
        /// <summary>The bond-market calendar of SIFMA full closings (QuantLib <c>UnitedStates(GovernmentBond)</c>).</summary>
        public static readonly UsGovernmentSecuritiesCalendar Instance = new(sofr: false);

        /// <summary>The SOFR calendar (QuantLib <c>UnitedStates(SOFR)</c>), the fixing calendar of SOFR: every Good Friday closed.</summary>
        public static readonly UsGovernmentSecuritiesCalendar Sofr = new(sofr: true);

        private readonly bool _sofr;

        private UsGovernmentSecuritiesCalendar(bool sofr) => _sofr = sofr;

        /// <inheritdoc />
        public override string Name => _sofr ? "US SOFR" : "US Government Securities";

        /// <inheritdoc />
        protected override bool IsClosedWeekday(DateOnly date)
        {
            var (y, m, d) = (date.Year, date.Month, date.Day);
            var w = date.DayOfWeek;
            switch (m)
            {
                case 1:
                    return d == 1 || (d == 2 && w == DayOfWeek.Monday)
                        || (y >= 1983 && w == DayOfWeek.Monday && d is >= 15 and <= 21);
                case 2:
                    return w == DayOfWeek.Monday && d is >= 15 and <= 21;
                case 3:
                case 4:
                    return IsGoodFriday(date);
                case 5:
                    return y >= 1971 && w == DayOfWeek.Monday && d >= 25;
                case 6:
                    return (y >= 2022 && (d == 19 || (d == 20 && w == DayOfWeek.Monday) || (d == 18 && w == DayOfWeek.Friday)))
                        || (y == 2004 && d == 11);
                case 7:
                    return d == 4 || (d == 5 && w == DayOfWeek.Monday) || (d == 3 && w == DayOfWeek.Friday);
                case 9:
                    return w == DayOfWeek.Monday && d <= 7;
                case 10:
                    return (y >= 1971 && w == DayOfWeek.Monday && d is >= 8 and <= 14) || (y == 2012 && d == 30);
                case 11:
                    return d == 11 || (d == 12 && w == DayOfWeek.Monday) || (w == DayOfWeek.Thursday && d is >= 22 and <= 28);
                case 12:
                    return d == 25 || (d == 26 && w == DayOfWeek.Monday) || (d == 24 && w == DayOfWeek.Friday)
                        || (y == 2018 && d == 5);
                default:
                    return false;
            }
        }

        private bool IsGoodFriday(DateOnly date)
        {
            if (date != DateRules.EasterSunday(date.Year).AddDays(-2)) return false;
            return _sofr || date.Month == 3 || date.Day > 7 || date.Year < 1995;
        }
    }
}
