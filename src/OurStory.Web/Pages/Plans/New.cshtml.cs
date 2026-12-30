// Licensed under the MIT License.
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Entities;
using OurStory.Core.Models;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Services.Anniversaries;
using OurStory.Web.Infrastructure;
using System.Globalization;

namespace OurStory.Web.Pages.Plans;

public sealed class NewModel(OurStoryDbContext db, TogetherService together, IAnniversaryService dates) : PageModel {
    public PlanKind Kind { get; private set; } = null!;
    public AnniversaryOccurrence? Day { get; private set; }
    public int Ordinal { get; private set; }
    public ChecklistItem? Wish { get; private set; }
    public IReadOnlyList<SharedPlan> Destinations { get; private set; } = [];
    public string? Title { get; private set; }
    public DateOnly? Date { get; private set; }
    public DateOnly? ReturnDate { get; private set; }
    public bool Remember { get; private set; }
    [TempData] public string? Notice { get; set; }
    [TempData(Key = "ChecklistNotice")] public string? ChecklistNotice { get; set; }

    // 清单允许 100 字。只缩短建议名称，保留原文，不截断复合表情。
    private static string SuggestedTitle(string text) {
        if (text.Length <= 80) return text;
        var end = StringInfo.ParseCombiningCharacters(text).Last(i => i < 80);
        return text[..end].TrimEnd() + "…";
    }

    private async Task<IActionResult?> Prepare(int relationship, string? kind, int? day, int? item, CancellationToken ct,
        int? ordinal = null) {
        if ((day.HasValue && item.HasValue) || (ordinal.HasValue && !day.HasValue)) return BadRequest();
        if (day.HasValue) {
            Day = await dates.GetOccurrenceAsync(day.Value, true, ct);
            if (Day == null) return NotFound();
            // 表单携带本次序号，跨过午夜再提交也不会误建下一年的计划。
            var next = PlanBook.NextOrdinal(Day);
            Ordinal = ordinal ?? next;
            if (Ordinal < 0 || Ordinal > next) return BadRequest();
            var existing = await db.SharedPlans.AsNoTracking().SingleOrDefaultAsync(
                p => p.RelationshipId == relationship && p.AnniversaryId == day && p.AnniversaryOrdinal == Ordinal, ct);
            if (existing != null) return LocalRedirect(PlanBook.Link(existing.Id));
            Date = AnniversaryTimeline.DateAt(Day, Ordinal);
            kind ??= PlanBook.SuggestedKind(Day.Kind);
            Title = SuggestedTitle(Ordinal > 0 ? $"{Day.Title} · {Ordinal} 周年" : Day.Title);
        }
        if (item.HasValue) {
            Wish = await db.ChecklistItems.SingleOrDefaultAsync(
                i => i.Id == item && i.RelationshipId == relationship && i.RemovedAt == null, ct);
            if (Wish == null) return NotFound();
            var link = await db.ChecklistPlans.Where(l => l.ChecklistItemId == item)
                .Select(l => new { l.SharedPlanId, l.Plan.RelationshipId }).SingleOrDefaultAsync(ct);
            if (link != null) {
                if (link.RelationshipId != relationship) return NotFound();
                Notice = "这条心愿已经有计划了，来看看进展吧。";
                return LocalRedirect(PlanBook.Link(link.SharedPlanId));
            }
            if (Wish.Done) {
                ChecklistNotice = "这条心愿已经实现了。";
                return LocalRedirect(PlanBook.WishLink(Wish.Id));
            }
            kind ??= PlanBook.SuggestedKind(Wish.IdeaId, Wish.Title);
            Title = SuggestedTitle(Wish.Title);
        }
        if (PlanBook.Find(kind ?? "custom") is not { } template) return BadRequest();
        Kind = template;
        return null;
    }

    private async Task<PageResult> ShowAsync(CancellationToken ct) {
        if (Wish != null) {
            Destinations = await db.SharedPlans.AsNoTracking()
                .Where(p => p.RelationshipId == Wish.RelationshipId && !p.Archived)
                .OrderByDescending(p => p.Kind == Kind.Key).ThenByDescending(p => p.Id).ToListAsync(ct);
        }
        return Page();
    }

    public async Task<IActionResult> OnGetAsync(string? kind, int? day, CancellationToken ct, int? item = null, int? ordinal = null) {
        if (await together.PairAsync(User.UserId()!.Value, ct) is not { } pair) return Forbid();
        if (!ModelState.IsValid) return BadRequest();
        return await Prepare(pair.Id, kind, day, item, ct, ordinal) ?? await ShowAsync(ct);
    }

    public async Task<IActionResult> OnPostAsync(string? kind, string? title, DateOnly? date, bool remember,
        int? day, CancellationToken ct, int? item = null, int? version = null, int? ordinal = null,
        DateOnly? returnDate = null) {
        var me = User.UserId()!.Value;
        // SQLite 写事务内先检查关联，避免两人同时提交时产生重复计划、纪念日和提醒。
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await together.PairAsync(me, ct) is not { } pair) return Forbid();
        if (await Prepare(pair.Id, kind, day, item, ct, ordinal) is { } result) return result;
        Title = title?.Trim();
        if (Day == null) Date = date;
        ReturnDate = Kind.Key == "travel" ? returnDate : null;
        if (PlanBook.TravelReturnError(Date, ReturnDate) is { } error)
            ModelState.AddModelError("", error);
        Remember = remember;
        if (Wish != null && Wish.Version != version)
            ModelState.AddModelError("", "清单刚有更新，请对照现在的心愿，再确认计划名称。");
        if (Title is not { Length: > 0 and <= 80 })
            ModelState.AddModelError("", "给计划起个名字，最多 80 个字。");
        if (Date?.Year is < 1902 or > 2099 || (remember && Date == null))
            ModelState.AddModelError("", "记入纪念日需要先定好日期，请选 1902 至 2099 年之间的一天。");
        if (!ModelState.IsValid) return await ShowAsync(ct);

        var anniversaryId = Day?.Id;
        if (Day == null && remember)
            anniversaryId = (await PlanBook.RememberAsync(dates, Kind, Title!, Date!.Value, me, ct)).Id;
        var project = new SharedPlan { RelationshipId = pair.Id, Title = Title!, Kind = Kind.Key,
            TargetDate = Date, ReturnDate = ReturnDate, AnniversaryId = anniversaryId, AnniversaryOrdinal = Ordinal };
        db.SharedPlans.Add(project);
        if (Wish != null) LinkWish(project);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return LocalRedirect(PlanBook.Link(project.Id));
    }

    public async Task<IActionResult> OnPostLinkAsync(int item, int version, int project, CancellationToken ct) {
        if (!ModelState.IsValid) return BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await together.PairAsync(User.UserId()!.Value, ct) is not { } pair) return Forbid();
        if (await Prepare(pair.Id, null, null, item, ct) is { } result) return result;
        if (Wish!.Version != version) {
            ModelState.AddModelError("", "清单刚有更新，请重新确认要关联的心愿。");
            return await ShowAsync(ct);
        }
        var target = await db.SharedPlans.SingleOrDefaultAsync(
            p => p.Id == project && p.RelationshipId == pair.Id && !p.Archived, ct);
        if (target == null) return NotFound();
        LinkWish(target);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return LocalRedirect(PlanBook.Link(target.Id));
    }

    private void LinkWish(SharedPlan project) {
        Wish!.Version++;
        db.ChecklistPlans.Add(new ChecklistPlan { Item = Wish, Plan = project });
    }
}
