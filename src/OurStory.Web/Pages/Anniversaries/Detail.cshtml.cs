// Copyright (c) 2026 Keeleycenc.
// Licensed under the MIT License.
// See LICENSE file in the project root for full license information.

using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Entities;
using OurStory.Core.Models;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Services.Anniversaries;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages.Anniversaries;

/// <summary>
/// 纪念日完整故事页面
/// </summary>
public class DetailModel(IAnniversaryService anniversaries, ArticleMedia articleMedia, SiteClock clock,
    OurStoryDbContext db, TogetherService together, MemoryBook book) : PageModel {
    public sealed record Diary(string Slug, string Title);
    public sealed record YearEntry(int Ordinal, DateOnly Date, SharedPlan? Plan, IReadOnlyList<Diary> Diaries);
    public IReadOnlyList<YearEntry> History { get; private set; } = [];
    public SharedPlan? CurrentPlan { get; private set; }

    /// <summary>
    /// 获取当前纪念日
    /// </summary>
    public AnniversaryOccurrence Item { get; private set; } = null!;

    /// <summary>
    /// 获取改写过图片的故事正文，小图先显示、点开才去取原图
    /// </summary>
    public IHtmlContent Story { get; private set; } = HtmlString.Empty;

    /// <summary>
    /// 获取当前排序中的上一篇纪念日
    /// </summary>
    public AnniversaryOccurrence? Previous { get; private set; }

    /// <summary>
    /// 获取当前排序中的下一篇纪念日
    /// </summary>
    public AnniversaryOccurrence? Next { get; private set; }

    /// <summary>
    /// 获取站点时区下的今天
    /// </summary>
    public DateOnly Today => clock.Today;

    /// <summary>
    /// 读取公开内容，或向已登录的情侣双方开放私密内容
    /// </summary>
    public async Task<IActionResult> OnGetAsync(int id, CancellationToken cancellationToken) {
        var sequence = (await anniversaries.GetForViewerAsync(User.IsOwner(), cancellationToken))
            .OrderByDescending(item => item.OriginalDate)
            .ThenByDescending(item => item.Id)
            .ToArray();
        var index = Array.FindIndex(sequence, item => item.Id == id);
        if (index < 0) {
            return NotFound();
        }

        Item = sequence[index];
        Story = await articleMedia.RenderAsync(Item.NoteHtml, $"anniversary-{Item.Id}", cancellationToken);
        Previous = index > 0 ? sequence[index - 1] : null;
        Next = index + 1 < sequence.Length ? sequence[index + 1] : null;
        if (User.IsOwner() && User.UserId() is int me && await together.PairAsync(me, cancellationToken) is { } pair)
            await LoadHistoryAsync(me, pair.Id, cancellationToken);
        return Page();
    }

    private async Task LoadHistoryAsync(int me, int relationship, CancellationToken ct) {
        var plans = await db.SharedPlans.AsNoTracking()
            .Where(p => p.AnniversaryId == Item.Id && p.RelationshipId == relationship)
            .ToDictionaryAsync(p => p.AnniversaryOrdinal, ct);
        var next = PlanBook.NextOrdinal(Item);
        CurrentPlan = plans.GetValueOrDefault(next);
        // 停止每年重复后，已建好的周年计划仍能回看。历史以当时约定的日期为准。
        var days = Enumerable.Range(0, next + 1).Union(plans.Keys)
            .Select(i => (Ordinal: i, Plan: plans.GetValueOrDefault(i)))
            .Select(row => (row.Ordinal, row.Plan, Date: row.Plan?.TargetDate ?? AnniversaryTimeline.DateAt(Item, row.Ordinal)))
            .OrderByDescending(row => row.Date).ToArray();
        var dates = days.Select(row => row.Date).ToHashSet();
        var from = clock.ToUtc(dates.Min().ToDateTime(TimeOnly.MinValue));
        var until = clock.ToUtc(dates.Max().AddDays(1).ToDateTime(TimeOnly.MinValue));
        var published = book.Published(me).Where(m => m.MomentDate >= from && m.MomentDate < until);
        // 先按站点时区筛出当天的日记，避免为多年纪念日加载期间所有日记的标题。
        var index = await published.Select(m => new { m.Id, m.MomentDate }).ToListAsync(ct);
        var ids = index.Where(m => dates.Contains(DateOnly.FromDateTime(clock.ToLocal(m.MomentDate))))
            .Select(m => m.Id).ToArray();
        var stories = await published.Where(m => ids.Contains(m.Id))
            .OrderByDescending(m => m.MomentDate).ThenByDescending(m => m.Id)
            .Select(m => new { m.MomentDate, m.Slug, m.Title }).ToListAsync(ct);
        var byDay = stories.ToLookup(m => DateOnly.FromDateTime(clock.ToLocal(m.MomentDate)),
            m => new Diary(m.Slug, m.Title));
        History = days.Where(row => (Item.RepeatYearly && row.Date <= Today) ||
                (row.Ordinal > 0 && row.Plan != null) || byDay.Contains(row.Date))
            .Select(row => new YearEntry(row.Ordinal, row.Date, row.Plan, byDay[row.Date].ToArray())).ToArray();
    }
}
