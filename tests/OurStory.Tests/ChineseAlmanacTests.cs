// Licensed under the MIT License.
using OurStory.Core.Time;
using OurStory.Web.Infrastructure;
using Xunit;

namespace OurStory.Tests;

public sealed class ChineseAlmanacTests {
    [Theory]
    [InlineData(2026, 33, 6)]
    [InlineData(2027, 29, 5)]
    public void AnnualNoticesOnlyMarkListedDays(int year, int rest, int work) {
        var days = Enumerable.Range(0, 365).Select(i => ChineseAlmanac.For(new DateOnly(year, 1, 1).AddDays(i))).ToArray();
        Assert.True(ChineseAlmanac.HasSchedule(year));
        Assert.Equal(rest, days.Count(d => d.Schedule is { IsWorkday: false }));
        Assert.Equal(work, days.Count(d => d.Schedule is { IsWorkday: true }));
        Assert.Equal(24, days.Count(d => d.SolarTerm != null));
        Assert.Equal("立春", days[34].SolarTerm);
        Assert.Equal("清明", ChineseAlmanac.For(new(year, 4, 5)).SolarTerm);
        Assert.Equal(["qingming"], ChineseAlmanac.FestivalIds(new(year, 4, 5)));
        Assert.Equal(16, ChineseAlmanac.FestivalNames.Count);
        Assert.Equal(ChineseAlmanac.FestivalNames.Keys.Order(), days.SelectMany(d => d.FestivalIds).Order());
        Assert.Null(ChineseAlmanac.For(new(year, 1, 10)).Schedule);
    }

    [Theory]
    [InlineData(1, 31, null, "春节", true)]
    [InlineData(2, 5, "lunar-eve", "春节", false)]
    [InlineData(2, 6, "spring-festival", "春节", false)]
    [InlineData(2, 14, "valentine", "春节", true)]
    [InlineData(2, 20, "lantern", null, false)]
    [InlineData(6, 9, "dragon-boat", "端午节", false)]
    [InlineData(8, 8, "qixi", null, false)]
    [InlineData(9, 15, "mid-autumn", "中秋节", false)]
    [InlineData(9, 26, null, "国庆节", true)]
    [InlineData(10, 9, null, "国庆节", true)]
    public void FestivalsAreIndependentOfHolidaysAndMakeupWork(int month, int day, string? id, string? name, bool work) {
        var info = ChineseAlmanac.For(new(2027, month, day));
        Assert.Equal(id, info.FestivalIds.SingleOrDefault());
        Assert.Equal(name == null ? null : new HolidayMark(name, work), info.Schedule);
    }

    [Fact]
    public void LunarMonthLengthLeapMonthAndCoincidence() {
        Assert.Equal(new ChineseLunarDate(2026, 12, 29), ChineseAlmanac.For(new(2027, 2, 5)).Lunar);
        Assert.Equal(new ChineseLunarDate(2027, 1, 1), ChineseAlmanac.For(new(2027, 2, 6)).Lunar);
        Assert.Equal(new ChineseLunarDate(2027, 1, 9), ChineseAlmanac.For(new(2027, 2, 14)).Lunar);
        Assert.Equal(["lunar-eve"], ChineseAlmanac.FestivalIds(new(2024, 2, 9)));
        Assert.Equal(["valentine", "spring-festival"], ChineseAlmanac.FestivalIds(new(2010, 2, 14)));
        Assert.Equal(["mid-autumn", "national-day"], ChineseAlmanac.FestivalIds(new(2020, 10, 1)));
        var leap = ChineseLunarCalendar.ToSolar(new(2009, 5, 5, true));
        Assert.DoesNotContain("dragon-boat", ChineseAlmanac.FestivalIds(leap));
        Assert.Equal("闰六月", new CalendarDisplay().Describe(ChineseLunarCalendar.ToSolar(new(2025, 6, 1, true))).Text);
        Assert.Equal("正月", new CalendarDisplay(Festivals: false).Describe(new(2027, 2, 6)).Text);
    }

    [Fact]
    public void OutsideSupportedDatesAndMissingNoticesDegradeIndependently() {
        foreach (var day in new[] { new DateOnly(2, 1, 1), new(1901, 1, 1), new(2101, 12, 31), new(9998, 12, 31) }) {
            Assert.Null(ChineseAlmanac.For(day).Lunar);
            Assert.Empty(new CalendarDisplay().Describe(day).Details);
        }
        Assert.False(ChineseAlmanac.HasSchedule(2028));
        Assert.Null(ChineseAlmanac.For(new(2028, 4, 5)).SolarTerm);
        Assert.Null(ChineseAlmanac.For(new(2028, 2, 14)).Schedule);
        Assert.Equal(["valentine"], ChineseAlmanac.FestivalIds(new(2028, 2, 14)));
    }

    [Fact]
    public void InvalidUpdateKeepsWholePreviousRevision() {
        var first = new DateOnly(2027, 1, 1);
        var holiday = new HolidayRange("元旦", first, first.AddDays(2), first.AddDays(3));
        var valid = new HolidayPlan(2027, 1, "通知", "https://www.gov.cn/", [holiday], []);
        foreach (var invalid in new[] {
            valid with { Holidays = [holiday, holiday] },
            valid with { Holidays = [holiday with { First = first.AddDays(-1) }] },
            valid with { Holidays = [holiday with { Workdays = [first.AddDays(-1)] }] },
            valid with { Holidays = [holiday with { Workdays = [first] }] },
            valid with { Holidays = [holiday with { Workdays = [first.AddDays(3), first.AddDays(3)] }] },
            valid with { SolarTermDays = [5, 20] }
        }) {
            var years = HolidayYear.Compile([valid, invalid with { Revision = 2 }]);
            Assert.Equal(1, years[2027].Revision);
            Assert.Equal(4, years[2027].Days.Count);
        }
    }

    [Fact]
    public async Task DisplayIsPerAccountAndNeverChangesFestivalIds() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var date = new DateOnly(2027, 2, 14);
        Assert.Equal(new CalendarDisplay(), await CalendarDisplay.ReadAsync(h.Db, a, default));
        await new CalendarDisplay(false, false, false).SaveAsync(h.Db, a, default);
        await using var other = h.CreateContext();
        var hidden = (await CalendarDisplay.ReadAsync(other, a, default)).Describe(date);
        Assert.Equal(("", "", ""), (hidden.Text, hidden.Badge, hidden.Details));
        var visible = (await CalendarDisplay.ReadAsync(other, b, default)).Describe(date);
        Assert.Equal(("情人节", "班"), (visible.Text, visible.Badge));
        Assert.Contains("正月初九", visible.Accessible);
        Assert.Equal(["valentine"], ChineseAlmanac.FestivalIds(date));
    }
}
