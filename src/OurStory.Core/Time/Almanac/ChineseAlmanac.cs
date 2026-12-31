// Licensed under the MIT License.
using System.Collections.Concurrent;

namespace OurStory.Core.Time;

/// <summary>公开的日期资料，不依赖查看人、日记、纪念日或日历显示偏好。</summary>
public sealed record AlmanacDay(ChineseLunarDate? Lunar, IReadOnlyList<string> FestivalIds,
    string? SolarTerm, HolidayMark? Schedule);

public static partial class ChineseAlmanac {
    // 这份顺序也用于同日多节的默认排序。装扮可以另设优先级。
    public static IReadOnlyDictionary<string, string> FestivalNames { get; } = new Dictionary<string, string> {
        ["valentine"] = "情人节", ["love-520"] = "520", ["qixi"] = "七夕",
        ["lunar-eve"] = "除夕", ["spring-festival"] = "春节", ["lantern"] = "元宵节",
        ["qingming"] = "清明节", ["dragon-boat"] = "端午节", ["mid-autumn"] = "中秋节",
        ["double-ninth"] = "重阳节", ["new-year"] = "元旦", ["labour-day"] = "劳动节",
        ["national-day"] = "国庆节", ["halloween"] = "万圣节", ["christmas-eve"] = "平安夜",
        ["christmas"] = "圣诞节"
    }.AsReadOnly();

    private static readonly IReadOnlyDictionary<int, HolidayYear> Years = HolidayYear.Compile([Plan2026(), Plan2027()]);
    private static readonly int FirstYear = ChineseLunarCalendar.MinimumYear;
    private static readonly int LastYear = ChineseLunarCalendar.MaximumYear + 1;
    private static readonly ConcurrentDictionary<(int Year, int Revision), AlmanacDay[]> Cache = new();
    private static readonly AlmanacDay SolarOnly = new(null, [], null, null);

    public static bool HasSchedule(int year) => Years.ContainsKey(year);

    public static IReadOnlyList<string> FestivalIds(DateOnly day) => For(day).FestivalIds;

    public static AlmanacDay For(DateOnly day) {
        // 双人日历允许查看第 2 到 9998 年。只缓存历法本身覆盖的年份，边界年逐日检查。
        if (day.Year < FirstYear || day.Year > LastYear) return SolarOnly;
        var annual = Years.GetValueOrDefault(day.Year);
        return Cache.GetOrAdd((day.Year, annual?.Revision ?? 0), static (key, plan) => {
            var first = new DateOnly(key.Year, 1, 1);
            var result = new AlmanacDay[DateTime.IsLeapYear(key.Year) ? 366 : 365];
            for (var i = 0; i < result.Length; i++) result[i] = Calculate(first.AddDays(i), plan);
            return result;
        }, annual)[day.DayOfYear - 1];
    }

    private static AlmanacDay Calculate(DateOnly day, HolidayYear? plan) {
        if (!ChineseLunarCalendar.TryFromSolar(day, out var lunar)) return SolarOnly;
        var term = plan?.Terms.GetValueOrDefault(day);
        var solar = (day.Month, day.Day) switch {
            (1, 1) => "new-year", (2, 14) => "valentine", (5, 1) => "labour-day",
            (5, 20) => "love-520", (10, 1) => "national-day", (10, 31) => "halloween",
            (12, 24) => "christmas-eve", (12, 25) => "christmas", _ => null
        };
        var traditional = lunar.IsLeapMonth ? null : (lunar.Month, lunar.Day) switch {
            (1, 1) => "spring-festival", (1, 15) => "lantern", (5, 5) => "dragon-boat",
            (7, 7) => "qixi", (8, 15) => "mid-autumn", (9, 9) => "double-ninth", _ => null
        };
        if (lunar.Month == 12 && lunar.Day >= 29 && ChineseLunarCalendar.TryFromSolar(day.AddDays(1), out var next)
            && next is { Month: 1, Day: 1, IsLeapMonth: false }) traditional = "lunar-eve";

        var festivals = solar == null && traditional == null && term != "清明"
            ? Array.Empty<string>()
            : FestivalNames.Keys.Where(id => id == solar || id == traditional || (id == "qingming" && term == "清明")).ToArray();
        return new(lunar, Array.AsReadOnly(festivals), term, plan?.Days.GetValueOrDefault(day));
    }
}
