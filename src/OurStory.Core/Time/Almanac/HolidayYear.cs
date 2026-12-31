// Licensed under the MIT License.
namespace OurStory.Core.Time;

public sealed record HolidayMark(string Name, bool IsWorkday);
public sealed record HolidayRange(string Name, DateOnly First, DateOnly Last, params DateOnly[] Workdays);

/// <summary>年度通知的起止日均包含在内。跨年的安排拆成各自所属年份的日期。</summary>
public sealed record HolidayPlan(int Year, int Revision, string Document, string Source,
    HolidayRange[] Holidays, int[] SolarTermDays);

public sealed record HolidayYear(int Revision, IReadOnlyDictionary<DateOnly, HolidayMark> Days,
    IReadOnlyDictionary<DateOnly, string> Terms) {
    private static readonly string[] TermNames = [
        "小寒", "大寒", "立春", "雨水", "惊蛰", "春分", "清明", "谷雨", "立夏", "小满", "芒种", "夏至",
        "小暑", "大暑", "立秋", "处暑", "白露", "秋分", "寒露", "霜降", "立冬", "小雪", "大雪", "冬至"
    ];

    // 每年独立校验。修订时保留旧版，只有完整且版本更高的通知才替换它，不发布半份放假表。
    public static IReadOnlyDictionary<int, HolidayYear> Compile(IEnumerable<HolidayPlan> plans) {
        var years = new Dictionary<int, HolidayYear>();
        foreach (var plan in plans) {
            if (plan.Revision <= (years.GetValueOrDefault(plan.Year)?.Revision ?? 0)) continue;
            if (Expand(plan) is { } year) years[plan.Year] = year;
        }
        return years.AsReadOnly();
    }

    private static HolidayYear? Expand(HolidayPlan plan) {
        if (plan.Year is < 1 or > 9999 || plan.Holidays.Length == 0 || string.IsNullOrWhiteSpace(plan.Document)
            || !Uri.TryCreate(plan.Source, UriKind.Absolute, out var source) || source.Scheme != Uri.UriSchemeHttps) return null;
        var days = new Dictionary<DateOnly, HolidayMark>();
        foreach (var range in plan.Holidays) {
            if (range.First.Year != plan.Year || range.Last.Year != plan.Year || range.First > range.Last
                || string.IsNullOrWhiteSpace(range.Name)) return null;
            var rest = new HolidayMark(range.Name, false);
            for (var i = 0; i <= range.Last.DayNumber - range.First.DayNumber; i++)
                if (!days.TryAdd(range.First.AddDays(i), rest)) return null;
            foreach (var day in range.Workdays)
                if (day.Year != plan.Year || !days.TryAdd(day, new(range.Name, true))) return null;
        }
        var terms = new Dictionary<DateOnly, string>();
        if (plan.SolarTermDays.Length != 0 && plan.SolarTermDays.Length != TermNames.Length) return null;
        for (var i = 0; i < plan.SolarTermDays.Length; i++) {
            var month = i / 2 + 1;
            var day = plan.SolarTermDays[i];
            if (day < 1 || day > DateTime.DaysInMonth(plan.Year, month) ||
                (i % 2 == 1 && day <= plan.SolarTermDays[i - 1])) return null;
            terms.Add(new DateOnly(plan.Year, month, day), TermNames[i]);
        }
        return new(plan.Revision, days.AsReadOnly(), terms.AsReadOnly());
    }
}
