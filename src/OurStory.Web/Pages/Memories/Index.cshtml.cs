// Licensed under the MIT License.
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Core.Models;
using OurStory.Core.Time;
using OurStory.Services.Settings;
using OurStory.Web.Infrastructure;
using OurStory.Web.Synology;

namespace OurStory.Web.Pages.Memories;

public sealed class IndexModel(MemoryBook book, MemoryLocations locations, SiteClock clock, ISettingsService settings,
    SynologyLibrary library, SynologyOptions synology) : PageModel {
    public static readonly (string Key, string Label, string Icon)[] Tabs = [
        ("album", "共同相册", "image"), ("timeline", "照片时间轴", "history"),
        ("calendar", "日记日历", "calendar-days"), ("today", "那年今日", "clock"),
        ("map", "回忆地图", "map-pin"), ("year", "年度回顾", "sparkles")
    ];

    private const int PageSize = 36;
    public bool SynologyEnabled => synology.Enabled;
    public PickerState? Binding { get; private set; }
    public string Section { get; private set; } = "album";
    public string Label => Tabs.Single(t => t.Key == Section).Label;
    public string PathFor(string key) => key == "album" ? "/memories" : "/memories/" + key;
    public DateOnly Today { get; private set; }
    public DateOnly MonthStart { get; private set; }
    public int? Year { get; private set; }
    public IReadOnlyList<int> Years { get; private set; } = [];
    public int PageNumber { get; private set; }
    public int PageCount => (PhotoCount + PageSize - 1) / PageSize;
    public int PhotoCount { get; private set; }
    public SiteSettings Site { get; private set; } = new();
    public IReadOnlyList<MemoryEntry> Entries { get; private set; } = [];
    public IReadOnlyList<MemoryPhoto> Photos { get; private set; } = [];
    public IReadOnlyList<MemoryPlace> Places { get; private set; } = [];
    public IReadOnlyList<MemoryAnniversary> Anniversaries { get; private set; } = [];

    public string PageUrl(int page) => PathFor(Section) + "?p=" + page + (Year.HasValue ? "&year=" + Year : "");
    public static string CalendarUrl(DateOnly month) => $"/memories/calendar?year={month.Year}&month={month.Month}";

    public async Task<IActionResult> OnGetAsync([FromRoute] string? view, [FromQuery] int? year, [FromQuery] int? month,
        CancellationToken ct) {
        if (User.UserId() is not { } me) return NotFound();
        Section = view?.ToLowerInvariant() ?? "album";
        if (!Tabs.Any(t => t.Key == Section)) return NotFound();
        if (!ModelState.IsValid || year is < 2 or > 9998 || month is < 1 or > 12) return BadRequest();
        if (Section == "calendar" && Request.Query.TryGetValue("period", out var monthText)) {
            if (!DateOnly.TryParseExact(monthText + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var picked) || picked.Year is < 2 or > 9998) return BadRequest();
            year = picked.Year;
            month = picked.Month;
        }
        Today = clock.Today;
        Year = year ?? (Section is "calendar" or "year" ? Today.Year : null);
        Site = await settings.GetAsync(ct);
        if (Section == "today") {
            Entries = await book.OnThisDayAsync(me, Today, ct);
            return Page();
        }
        Years = (await book.YearsAsync(me, ct)).Append(Year ?? Today.Year)
            .Where(y => y is >= 2 and <= 9998).Distinct().OrderDescending().ToArray();
        if (Section == "map") {
            Places = await locations.PlacesAsync(me, Year, ct);
            return Page();
        }

        MonthStart = new DateOnly(Year ?? Today.Year, month ?? Today.Month, 1);
        Entries = await book.EntriesAsync(me, Year, Section == "calendar" ? MonthStart.Month : null, ct,
            groupPhotos: Section != "calendar");
        if (Section == "calendar") return Page();

        // 相册按同一来源合并。时间轴按月合并，跨月使用的照片在对应月份各保留一次。
        var photos = Section == "timeline"
            ? Entries.GroupBy(e => (e.Date.Year, e.Date.Month)).SelectMany(g => MemoryBook.Album(g)).ToArray()
            : MemoryBook.Album(Entries);
        PhotoCount = photos.Count;
        if (Section == "year") {
            Photos = photos.Take(5).ToArray();
            Anniversaries = await book.AnniversariesAsync(Year!.Value, ct);
        } else {
            if (PhotoCount == 0 && synology.Enabled && Year == null) {
                Binding = await library.PickerStateAsync(me, ct);
            }
            PageNumber = Math.Min(Request.PageNumber("p"), Math.Max(1, PageCount));
            Photos = photos.Skip((PageNumber - 1) * PageSize).Take(PageSize).ToArray();
        }
        return Page();
    }
}
