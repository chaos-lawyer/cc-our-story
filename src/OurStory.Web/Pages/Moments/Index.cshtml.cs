// Copyright (c) 2026 Keeleycenc.
// Licensed under the MIT License.
// See LICENSE file in the project root for full license information.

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

namespace OurStory.Web.Pages.Moments;

/// <summary>
/// 表示 IndexModel
/// </summary>
public class IndexModel(
    ISettingsService settingsService,
    IMomentService moments,
    MomentUnlockStore unlockStore,
    SiteClock clock, OurStoryDbContext db) : PageModel {
    /// <summary>
    /// 获取或设置 PageNumber
    /// </summary>
    /// <remarks>页码由 <see cref="PageNumbers.PageNumber"/> 从查询串里取，不走模型绑定。</remarks>
    public int PageNumber { get; private set; } = 1;
    public string? FromMemory { get; private set; }
    public string AlbumUrl => (FromMemory == "timeline" ? "/memories/timeline" : "/memories")
        + (Year is int year ? $"?year={year}" : "");
    public string? Author { get; private set; }
    public string? Search { get; private set; }
    public bool Filtered => Year != null || Author != null || Search != null;
    public int? Year { get; private set; }
    public string? Tag { get; private set; }
    public DateOnly? SelectedDate { get; private set; }
    public DateOnly Today { get; private set; }
    public DateOnly Focus { get; private set; }
    public DateOnly FirstDay { get; private set; }
    public DateOnly LastDay { get; private set; }
    public CalendarDisplay Display { get; private set; } = new();
    public IReadOnlyDictionary<DateOnly, int> Counts { get; private set; } = new Dictionary<DateOnly, int>();
    public string? PreviousUrl { get; private set; }
    public string? NextUrl { get; private set; }

    // 翻周仅移动日历，不改变列表当前选中的日期。改变筛选条件才重置页码。
    private DateOnly? _focus;
    public string ListUrl => TagUrl(Tag);
    public string TagUrl(string? tag) => BuildUrl(SelectedDate, tag, _focus);
    public string DayUrl(DateOnly? day) => BuildUrl(day, Tag, day.HasValue ? null : Focus);
    public string ToggleUrl {
        get {
            var focus = SelectedDate is { } day && day >= FirstDay && day <= LastDay ? day : Focus;
            var url = CalendarLinks.Month(focus) + $"&day={focus.Day}&scope=diary";
            return QueryHelpers.AddQueryString(url, "week", BuildUrl(SelectedDate, Tag, Focus, PageNumber));
        }
    }
    public string WriteUrl => "/admin/moments/edit?from=moments" + DateSuffix;
    public string QuickUrl => "/admin/moments/edit?quick=true&from=moments" + DateSuffix;
    private string DateSuffix => SelectedDate.HasValue ? "&date=" + Iso(SelectedDate) : "";

    private string CalendarUrl(DateOnly focus) =>
        BuildUrl(SelectedDate, Tag, focus, PageNumber);

    private string BuildUrl(DateOnly? date, string? tag, DateOnly? focus, int page = 1) =>
        QueryHelpers.AddQueryString("/moments", new Dictionary<string, string?> {
            ["q"] = Search, ["author"] = Author, ["from"] = FromMemory,
            ["year"] = date.HasValue && date.Value.Year != Year ? null : Year?.ToString(CultureInfo.InvariantCulture),
            ["date"] = Iso(date), ["tag"] = tag, ["focus"] = Iso(focus),
            [PageNumbers.Key] = page > 1 ? page.ToString(CultureInfo.InvariantCulture) : null
        });

    public static string? Iso(DateOnly? day) => day?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private DateOnly? ParseDate(string key) =>
        DateOnly.TryParseExact(Request.Query[key], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
        && day.Year is >= 2 and <= 9998 && (Year == null || Year == day.Year) ? day : null;

    /// <summary>
    /// 执行 Site 操作
    /// </summary>
    public SiteSettings Site { get; private set; } = new();

    /// <summary>
    /// 执行 Items 操作
    /// </summary>
    public PagedList<MomentCard> Items { get; private set; } = PagedList<MomentCard>.Empty(10);

    /// <summary>标题下面那两个小标签用的数字。</summary>
    public int TotalCount => Items.TotalCount;

    /// <summary>
    /// 获取或设置 LoveDays
    /// </summary>
    public int LoveDays { get; private set; }

    /// <summary>
    /// 处理 GET 请求
    /// </summary>
    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) {
        Site = await settingsService.GetAsync(cancellationToken);
        PageNumber = Request.PageNumber();

        var viewer = new MomentViewer(User.IsOwner(), unlockStore.UnlockedIds(), User.UserId());
        // 跨日刷新只取周历。核对打开页面时的账号，不重新读取正文和留言。
        var weekOnly = Request.Headers.TryGetValue("X-Week-Viewer", out var owner);
        if (weekOnly) {
            Response.Headers.CacheControl = "private, no-store";
            if (!viewer.IsOwner || viewer.UserId is not { } member ||
                owner != member.ToString(CultureInfo.InvariantCulture)) return NotFound();
        }
        var by = Request.Query["author"].ToString();
        Author = by is "boy" or "girl" ? by : null;
        Year = int.TryParse(Request.Query["year"], out var year) && year is >= 2 and <= 9998 ? year : null;
        UserRole? role = Author switch { "boy" => UserRole.Boy, "girl" => UserRole.Girl, _ => null };
        if (viewer.IsOwner) {
            var source = Request.Query["from"].ToString();
            FromMemory = source is "album" or "timeline" ? source : null;
            var query = Request.Query["q"].ToString().Trim();
            if (query.Length > 0) Search = query[..Math.Min(query.Length, 100)];
            var tag = Request.Query["tag"].ToString().Trim().TrimStart('#', '＃');
            if (tag.Length is > 0 and <= 256) Tag = tag;
            SelectedDate = ParseDate("date");
            _focus = ParseDate("focus");
        }
        if (!weekOnly)
            Items = await moments.GetPageAsync(PageNumber, viewer, cancellationToken, role, Year, Search, SelectedDate, Tag);
        if (viewer.IsOwner) {
            Today = clock.Today;
            Focus = _focus ?? SelectedDate ?? (Year is { } y && y != Today.Year
                ? Items.Items.Count > 0 ? DateOnly.FromDateTime(Items.Items[0].MomentDate) : new DateOnly(y, 1, 1)
                : Today);
            SetCalendarRange();
            // 兼容收藏的旧整月视图。所有月历均由双人日历展示。
            if (Request.Query["view"] == "month") return LocalRedirect(ToggleUrl);
            if (viewer.UserId is { } me) Display = await CalendarDisplay.ReadAsync(db, me, cancellationToken);
            Counts = await moments.GetCalendarAsync(FirstDay, LastDay, viewer, role, Year, Search, Tag, cancellationToken);
            if (weekOnly) return Partial("_MomentCalendar", this);
        }

        LoveDays = LoveTimeline.DayNumber(clock.LocalNow, Site.LoveStartedAt);
        return Page();
    }

    private void SetCalendarRange() {
        // 周一为第一列。按年份筛选时，跨年周中不属于该年的日期不参与计数。
        var min = new DateOnly(Year ?? 2, 1, 1);
        var max = new DateOnly(Year ?? 9998, 12, 31);
        var start = Focus.AddDays(-(((int)Focus.DayOfWeek + 6) % 7));
        var end = start.AddDays(6);
        FirstDay = start < min ? min : start;
        LastDay = end > max ? max : end;
        if (FirstDay > min) {
            var previous = Focus.AddDays(-7);
            PreviousUrl = CalendarUrl(previous < min ? min : previous);
        }
        if (LastDay < max) {
            var next = Focus.AddDays(7);
            NextUrl = CalendarUrl(next > max ? max : next);
        }
    }
}
