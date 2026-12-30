// Licensed under the MIT License.
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Core.Models;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Services.Settings;
using OurStory.Web.Infrastructure;
using OurStory.Web.Synology;

namespace OurStory.Web.Pages.Memories;

public sealed class IndexModel(MemoryBook book, MemoryLocations locations, SiteClock clock, ISettingsService settings,
    SynologyLibrary library, SynologyOptions synology, OurStoryDbContext db) : PageModel {
    private readonly KeepsakeBook _keepsakes = new(db, book);
    public YearPage Front { get; private set; } = new([], []);
    public IReadOnlyDictionary<string, PhotoNote[]> Notes { get; private set; } = new Dictionary<string, PhotoNote[]>();
    public IReadOnlyList<MemoryEntry> LatestDay => Entries.Count == 0 ? [] : Entries.TakeWhile(e => e.Date == Entries[0].Date).ToArray();

    public static readonly (string Key, string Label, string Icon, string Description)[] Tabs = [
        ("album", "共同相册", "image", "翻看日记里的照片"),
        ("timeline", "照片时间轴", "history", "按月份浏览照片"),
        ("calendar", "双人日历", "calendar-days", SiteNavigation.Get("calendar").Description),
        ("today", "那年今日", "clock", "读一读往年今天的日记"),
        ("map", "回忆地图", "map-pin", "看看一起走过的地方"),
        ("year", "年度回顾", "sparkles", "回看这一年，制作纪念册")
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
    public IReadOnlyList<CoupleEvent> Events { get; private set; } = [];

    public string PageUrl(int page) => PathFor(Section) + "?p=" + page + (Year.HasValue ? "&year=" + Year : "");
    public static string CalendarUrl(DateOnly month) => $"/memories/calendar?year={month.Year}&month={month.Month}";

    public async Task<IActionResult> OnGetAsync([FromRoute] string? view, [FromQuery] int? year, [FromQuery] int? month,
        CancellationToken ct) {
        if (!User.IsOwner() || User.UserId() is not { } me) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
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
        if (Section == "calendar") {
            MonthStart = new DateOnly(Year!.Value, month ?? Today.Month, 1);
            Entries = await book.EntriesAsync(me, Year, MonthStart.Month, ct, groupPhotos: false);
            Events = await new CoupleDays(db, clock, book).CalendarAsync(me, MonthStart, ct);
            return Page();
        }

        Years = (await book.YearsAsync(me, ct)).Append(Year ?? Today.Year)
            .Where(y => y is >= 2 and <= 9998).Distinct().OrderDescending().ToArray();
        if (Section == "map") {
            Places = await locations.PlacesAsync(me, Year, ct);
            return Page();
        }

        Entries = await book.EntriesAsync(me, Year, null, ct);

        // 相册按同一来源合并。时间轴按月合并，跨月使用的照片在对应月份各保留一次。
        var photos = Section == "timeline"
            ? Entries.GroupBy(e => (e.Date.Year, e.Date.Month)).SelectMany(g => MemoryBook.Album(g)).ToArray()
            : MemoryBook.Album(Entries);
        PhotoCount = photos.Count;
        if (Section == "year") {
            Photos = photos.Take(5).ToArray();
            Anniversaries = await book.AnniversariesAsync(Year!.Value, ct);
            Front = await _keepsakes.FrontAsync(me, Year.Value, Entries, ct);
        } else {
            if (PhotoCount == 0 && synology.Enabled && Year == null) {
                Binding = await library.PickerStateAsync(me, ct);
            }
            PageNumber = Math.Min(Request.PageNumber("p"), Math.Max(1, PageCount));
            Photos = photos.Skip((PageNumber - 1) * PageSize).Take(PageSize).ToArray();
            Notes = await _keepsakes.CaptionsAsync(me, Photos, ct);
        }
        return Page();
    }

    public async Task<IActionResult> OnPostCaptionAsync([FromRoute] string? view, [FromForm] int? year, [FromForm] int p,
        [FromForm] int card, [FromForm] string photo, [FromForm] string? caption, CancellationToken ct) {
        if (!User.IsOwner() || User.UserId() is not { } me) return NotFound();
        Section = view ?? "album";
        if (!ModelState.IsValid || Section is not ("album" or "timeline") || year is < 2 or > 9998 ||
            p < 1 || card is < 1 or > PageSize || caption?.Length > 180) return BadRequest();
        Year = year;
        var saved = await _keepsakes.CaptionAsync(me, year, photo, caption, ct);
        TempData["MemoryMessage"] = saved
            ? (string.IsNullOrWhiteSpace(caption) ? "已移除我的照片注解。" : "已保存我的照片注解。")
            : "这张照片已不在可见的日记里，未保存注解。";
        if (saved) TempData["MemoryCard"] = card;
        return Redirect(PageUrl(p) + (saved ? $"#photo-{card}" : ""));
    }

    public async Task<IActionResult> OnPostSignatureAsync([FromRoute] string? view, [FromForm] int year,
        [FromForm] string? words, [FromForm] string? photo, CancellationToken ct) {
        if (!User.IsOwner() || User.UserId() is not { } me) return NotFound();
        if (!ModelState.IsValid || view != "year" || year is < 2 or > 9998 || words?.Length > 240) return BadRequest();
        var saved = await _keepsakes.SignAsync(me, year, words, photo, ct);
        TempData["MemoryMessage"] = saved ? "已更新我在扉页上留下的回忆。" : "照片已不可用，请从自己这一年已发布的日记里重新挑选。";
        return Redirect($"/memories/year?year={year}#front");
    }
}
