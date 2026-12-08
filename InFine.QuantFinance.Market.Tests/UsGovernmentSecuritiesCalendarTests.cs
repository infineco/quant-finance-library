using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace InFine.QuantFinance.Market.Tests;

public class UsGovernmentSecuritiesCalendarTests
{
    private static readonly DateOnly First = new(1990, 1, 1);
    private static readonly DateOnly Last = new(2070, 12, 31);

    private static HashSet<DateOnly> Closings(string[] perYear) =>
        perYear.SelectMany(line =>
        {
            var parts = line.Split(':');
            var year = int.Parse(parts[0]);
            return parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(md => new DateOnly(year, int.Parse(md[..2]), int.Parse(md[2..])));
        }).ToHashSet();

    private static IEnumerable<DateOnly> AllDays()
    {
        for (var d = First; d <= Last; d = d.AddDays(1)) yield return d;
    }

    // QuantLib 1.44 UnitedStates(GovernmentBond), every day from 1990 to 2070 (29,500 days), compared one by one.
    [Fact]
    public void GovernmentSecuritiesMatchesQuantLibOnEveryDay1990To2070()
    {
        var closings = Closings(UsGovernmentSecuritiesReferenceData.GovernmentBondClosings);
        Assert.Equal(903, closings.Count);
        var calendar = UsGovernmentSecuritiesCalendar.Instance;
        var wrong = AllDays()
            .Where(d => calendar.IsBusinessDay(d) != (d.IsWeekday() && !closings.Contains(d))
                || calendar.IsHoliday(d) != closings.Contains(d))
            .Select(d => d.ToString("yyyy-MM-dd"))
            .ToArray();
        Assert.Empty(wrong);
    }

    // QuantLib 1.44 UnitedStates(SOFR): the bond-market closings plus every Good Friday that the bond market keeps open.
    [Fact]
    public void SofrMatchesQuantLibOnEveryDay1990To2070()
    {
        var closings = Closings(UsGovernmentSecuritiesReferenceData.GovernmentBondClosings);
        var extra = UsGovernmentSecuritiesReferenceData.SofrExtraClosings.Select(D.Of).ToArray();
        Assert.Equal(17, extra.Length);
        closings.UnionWith(extra);
        var calendar = UsGovernmentSecuritiesCalendar.Sofr;
        var wrong = AllDays()
            .Where(d => calendar.IsBusinessDay(d) != (d.IsWeekday() && !closings.Contains(d))
                || calendar.IsHoliday(d) != closings.Contains(d))
            .Select(d => d.ToString("yyyy-MM-dd"))
            .ToArray();
        Assert.Empty(wrong);
        Assert.All(extra, d => Assert.True(d.Year is 1999 or 2007 || DateRules.EasterSunday(d.Year).AddDays(-2) == d));
    }

    [Theory]
    [InlineData("2022-06-17", true)]   // Juneteenth did not exist yet: Friday 17 June 2022 open
    [InlineData("2022-06-20", false)]  // 19 June 2022 is a Sunday: observed Monday
    [InlineData("2021-06-18", true)]   // not a holiday before 2022
    [InlineData("2027-06-18", false)]  // 19 June 2027 is a Saturday: observed Friday
    [InlineData("2020-10-12", false)]  // Columbus Day
    [InlineData("2020-11-11", false)]  // Veterans Day (Wednesday)
    [InlineData("2023-11-10", true)]   // 11 Nov 2023 is a Saturday: no Friday observance (QuantLib: Sunday -> Monday only)
    [InlineData("2021-01-18", false)]  // Martin Luther King Jr. Day
    [InlineData("2021-12-31", true)]   // 1 Jan 2022 is a Saturday: no Friday observance
    [InlineData("2022-01-03", true)]   // ... nor Monday
    [InlineData("2023-01-02", false)]  // 1 Jan 2023 is a Sunday: Monday
    [InlineData("2004-06-11", false)]  // President Reagan's funeral
    [InlineData("2012-10-30", false)]  // Hurricane Sandy
    [InlineData("2018-12-05", false)]  // President Bush's funeral
    [InlineData("2025-11-28", true)]   // day after Thanksgiving: open (early close only)
    public void ObservanceEdgeCases(string iso, bool open)
    {
        Assert.Equal(open, UsGovernmentSecuritiesCalendar.Instance.IsBusinessDay(D.Of(iso)));
    }

    [Theory]
    [InlineData("2023-04-07", true, false)]   // Good Friday = first Friday of April, jobs report: bonds open, no SOFR
    [InlineData("2024-03-29", false, false)]  // ordinary Good Friday
    [InlineData("2024-04-01", true, true)]    // Easter Monday: open in the US
    [InlineData("2026-04-03", true, false)]
    [InlineData("2025-04-18", false, false)]
    [InlineData("2021-04-02", true, false)]
    public void GoodFridayInTheTwoCalendars(string iso, bool bondOpen, bool sofrOpen)
    {
        Assert.Equal(bondOpen, UsGovernmentSecuritiesCalendar.Instance.IsBusinessDay(D.Of(iso)));
        Assert.Equal(sofrOpen, UsGovernmentSecuritiesCalendar.Sofr.IsBusinessDay(D.Of(iso)));
    }

    [Fact]
    public void NamesAreDistinct()
    {
        Assert.NotEqual(UsGovernmentSecuritiesCalendar.Instance.Name, UsGovernmentSecuritiesCalendar.Sofr.Name);
    }
}
