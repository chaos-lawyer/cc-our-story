// Licensed under the MIT License.
using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;
using OurStory.Core;
using OurStory.Core.Models;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Services.Moments;
using OurStory.Services.Settings;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages;

public sealed class CalendarModel(CoupleDays days, SiteClock clock, MemoryBook book, ISettingsService settings,
    IMomentService moments, OurStoryDbContext db) : PageModel {
    public SiteSettings Site { get; private set; } = new();
    public CalendarDisplay Display { get; private set; } = new();
    public DateOnly Today => clock.Today;
    public DateOnly First { get; private set; }
    public DateOnly Last { get; private set; }
    public DateOnly Selected { get; private set; }
    public bool Upcoming { get; private set; }
    public string Scope { get; private set; } = "";
    public IReadOnlyList<MemoryEntry> Entries { get; private set; } = [];
    public IReadOnlyList<CoupleEvent> Events { get; private set; } = [];
    public IReadOnlyDictionary<DateOnly, int> Counts { get; private set; } = new Dictionary<DateOnly, int>();
    public static readonly (string Key, string Label)[] Groups = [
        ("important", "重要日子"), ("plan", "我们的安排"), ("pending", "待商量"),
        ("memory", "共同回忆"), ("trace", "当天足迹"), ("cycle", "花信如期"), ("personal", "仅自己")
    ];
    public IEnumerable<(string Key, string Label)> Filters => Upcoming
        ? Groups.Where(g => g.Key is not ("memory" or "trace")) : Groups.Append(("diary", "只看日记"));

    public bool FromWeek => Diary.Count > 0;
    private Dictionary<string, string?> Diary { get; } = [];
    public int? DiaryYear { get; private set; }
    public DateOnly Minimum => Upcoming ? Today : new(DiaryYear ?? 2, 1, 1);
    public DateOnly Maximum => new(DiaryYear ?? 9998, 12, 31);
    public string MonthUrl(DateOnly date) {
        var url = CalendarLinks.Month(date);
        if (Scope.Length > 0) url += "&scope=" + Scope;
        return FromWeek ? QueryHelpers.AddQueryString(url, "week", DiaryUrl(null)) : url;
    }
    public string DiaryUrl(DateOnly? date) {
        if (date is null) return QueryHelpers.AddQueryString("/moments", Diary);
        var query = new Dictionary<string, string?>(Diary) { ["date"] = Moments.IndexModel.Iso(date) };
        query.Remove("focus");
        query.Remove(PageNumbers.Key);
        return QueryHelpers.AddQueryString("/moments", query);
    }

    // 从日记展开时仅保留原列表允许的筛选。返回路径固定，日期改变后重置页码。
    private async Task ReadWeekAsync(string week, int me, CancellationToken ct) {
        var query = QueryHelpers.ParseQuery(week["/moments?".Length..]);
        string? Get(string name) => query.TryGetValue(name, out var value) && value.Count == 1 ? value[0] : null;
        if (Get("q") is { Length: > 0 and <= 100 } q) Diary["q"] = q;
        if (Get("tag") is { Length: > 0 and <= 256 } tag) Diary["tag"] = tag;
        if (Get("from") is "album" or "timeline") Diary["from"] = Get("from");
        if (Get("author") is "boy" or "girl") Diary["author"] = Get("author");
        if (int.TryParse(Get("year"), out var year) && year is >= 2 and <= 9998) {
            DiaryYear = year;
            Diary["year"] = year.ToString(CultureInfo.InvariantCulture);
        }
        if (int.TryParse(Get(PageNumbers.Key), out var page) && page > 1)
            Diary[PageNumbers.Key] = page.ToString(CultureInfo.InvariantCulture);
        foreach (var key in new[] { "date", "focus" }) {
            if (DateOnly.TryParseExact(Get(key), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                    && date.Year is >= 2 and <= 9998) Diary[key] = Get(key);
        }
        if (!FromWeek) Diary["focus"] = Moments.IndexModel.Iso(Selected);
        UserRole? role = Diary.GetValueOrDefault("author") switch {
            "boy" => UserRole.Boy, "girl" => UserRole.Girl, _ => null
        };
        Counts = await moments.GetCalendarAsync(First, Last, new MomentViewer(true, new HashSet<int>(), me),
            role, DiaryYear, Diary.GetValueOrDefault("q"), Diary.GetValueOrDefault("tag"), ct);
    }

    public async Task<IActionResult> OnPostDisplayAsync([FromForm] bool lunar, [FromForm] bool festivals,
        [FromForm] bool schedule, string returnMonth, int selected, CancellationToken ct) {
        if (!User.IsOwner() || User.UserId() is not { } me || !await days.AllowedAsync(me, ct)) return NotFound();
        if (!ModelState.IsValid || selected is < 1 or > 31 ||
            returnMonth?.StartsWith("/calendar?", StringComparison.Ordinal) != true || !Url.IsLocalUrl(returnMonth))
            return BadRequest();
        await new CalendarDisplay(lunar, festivals, schedule).SaveAsync(db, me, ct);
        return LocalRedirect(QueryHelpers.AddQueryString(returnMonth, "day", selected.ToString(CultureInfo.InvariantCulture)));
    }

    public async Task<IActionResult> OnGetAsync(int? year, int? month, int? day, string? period, string? scope,
        string? view, string? week, int? offset, CancellationToken ct) {
        if (!User.IsOwner() || User.UserId() is not { } me) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        if (!await days.AllowedAsync(me, ct)) return NotFound();
        if (!ModelState.IsValid || year is < 2 or > 9998 || month is < 1 or > 12 || offset is < 0 or > 1200)
            return BadRequest();
        Upcoming = view == "next";
        Scope = Filters.Any(g => g.Key == scope) ? scope! : "";
        Site = await settings.GetAsync(ct);
        if (Upcoming) {
            First = Today.AddMonths(offset ?? 0);
            Last = Today.AddMonths((offset ?? 0) + 3).AddDays(-1);
            Selected = First;
        } else {
            if (!string.IsNullOrEmpty(period)) {
                if (!DateOnly.TryParseExact(period + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var start) || start.Year is < 2 or > 9998) return BadRequest();
                First = start;
            } else First = new(year ?? Today.Year, month ?? Today.Month, 1);
            Last = First.AddMonths(1).AddDays(-1);
            Display = await CalendarDisplay.ReadAsync(db, me, ct);
            Selected = day is > 0 && day <= Last.Day ? First.AddDays(day.Value - 1)
                : Today >= First && Today <= Last ? Today : First;
            if (Scope == "diary" && week?.StartsWith("/moments?", StringComparison.Ordinal) == true) {
                await ReadWeekAsync(week, me, ct);
                if (DiaryYear != null && DiaryYear != First.Year) return BadRequest();
                return Page();
            }
            if (Scope is "" or "diary" or "memory") {
                Entries = await book.EntriesAsync(me, First.Year, First.Month, ct, groupPhotos: false);
                Counts = Entries.GroupBy(e => e.Date).ToDictionary(g => g.Key, g => g.Count());
            }
        }
        if (Scope != "diary") {
            var events = await days.RangeAsync(me, First, Last, ct, Site.LoveStartedAt == default ? null : DateOnly.FromDateTime(Site.LoveStartedAt));
            Events = events.Where(e => (!Upcoming || (!e.Completed && e.Group is not ("memory" or "trace"))) &&
                e.Matches(Scope)).Select(e => Scope is "" or "diary" ? e : e with { Group = Scope }).ToArray();
        }
        // 从相册或年度回顾打开别的月份，先展示本月第一天有内容的日期。
        if (!Upcoming && day == null && (Today < First || Today > Last)) {
            Selected = Counts.Keys.Concat(Events.Where(e => e.Group != "trace").Select(e => e.Date))
                .DefaultIfEmpty(Events.FirstOrDefault()?.Date ?? First).Min();
        }
        return Page();
    }
}
