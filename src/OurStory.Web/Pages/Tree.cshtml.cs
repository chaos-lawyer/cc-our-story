// Licensed under the MIT License.
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Services.Heartbeats;
using OurStory.Services.Settings;
using OurStory.Web.Infrastructure;
using System.Globalization;

namespace OurStory.Web.Pages;

[Authorize]
public sealed class TreeModel(OurStoryDbContext db, SiteClock clock, MemoryBook book, ISettingsService settings,
    VisitorIdentityAccessor visitors, IHeartbeatService heartbeats) : PageModel {
    private readonly CoupleDays _days = new(db, clock, book);
    public Garden Garden { get; private set; } = new(0, 0, 0, 0, [], []);
    public int Rings { get; private set; }
    public int LoveDay { get; private set; }
    public DateOnly? Month { get; private set; }
    public DateOnly Today => clock.Today;
    public string MonthKey => (Month ?? Today).ToString("yyyy-MM", CultureInfo.InvariantCulture);
    [TempData] public string? Notice { get; set; }

    public async Task<IActionResult> OnGetAsync(string? period, CancellationToken ct) {
        if (!User.IsOwner() || User.UserId() is not { } me) return NotFound();
        Response.Headers.CacheControl = "private, no-store";
        if (!string.IsNullOrEmpty(period)) {
            if (!DateOnly.TryParseExact(period + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var month) || month.Year is < 2 or > 9998) return BadRequest();
            Month = month;
        }
        var garden = await _days.TreeAsync(me, Month, ct);
        if (garden == null) return NotFound();
        Garden = garden;
        var start = (await settings.GetAsync(ct)).LoveStartedAt;
        Rings = CoupleDays.Rings(start, Today);
        LoveDay = LoveTimeline.DayNumber(clock.LocalNow, start);
        return Page();
    }

    public async Task<IActionResult> OnPostWaterAsync(CancellationToken ct) {
        if (!User.IsOwner() || User.UserId() is not { } me || !await _days.AllowedAsync(me, ct)) return NotFound();
        // 复用首页限额、积分和通知，只有主动点击才记一次。
        var result = await heartbeats.RecordAsync(await visitors.GetAsync(ct), [0], ct);
        Notice = result.Accepted == 1 ? "浇好啦。今天又想了你一次。" : "今天的想念已经记满，明天再来吧。";
        return RedirectToPage();
    }
}
