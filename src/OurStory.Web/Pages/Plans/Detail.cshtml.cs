// Licensed under the MIT License.
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Core.Models;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Services.Anniversaries;
using OurStory.Services.Notifications;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages.Plans;

public sealed class DetailModel(OurStoryDbContext db, MemoryBook book, Mailbox box, SiteClock clock,
    TogetherService together, INotificationQueue queue, IAnniversaryService dates) : PageModel {
    public DateOnly? CalendarDate { get; private set; }
    public int Me => User.UserId()!.Value;
    public int Partner { get; private set; }
    public DateOnly Today => clock.Today;
    public SharedPlan? Project { get; private set; }
    public DateOnly? Target => Project == null ? null : PlanBook.Date(Project);
    public bool Archived => Project?.Archived == true;
    public IReadOnlyList<SharedPlan> Destinations { get; private set; } = [];
    public IReadOnlyList<ChecklistItem> Wishes { get; private set; } = [];
    public IReadOnlyList<WeddingPlan> Plans { get; private set; } = [];
    public IReadOnlyList<MemoryEntry> Stories { get; private set; } = [];
    public List<LoveNote> Notes { get; private set; } = [];
    public Dictionary<string, string> Photos { get; } = [];
    public string? Quote { get; private set; }
    [TempData] public string? Notice { get; set; }

    private async Task LoadPhotos(CancellationToken ct) {
        var entries = await book.EntriesAsync(Me, null, null, ct, groupPhotos: false);
        foreach (var e in entries)
            for (var i = 0; i < e.Images.Count; i++)
                Photos.TryAdd(e.Images[i].Url, $"{e.Date:yy.MM.dd} · {e.Title} · 第 {i + 1} 张");
        Stories = entries.Where(e => e.Date == Target).ToArray();
    }

    public async Task<IActionResult> OnGetAsync(int? project, int? day, int? comment, CancellationToken ct) {
        if (await together.PairAsync(Me, ct) is not { } pair) return Forbid();
        if (!ModelState.IsValid || day < 0 || (project.HasValue && day.HasValue)) return BadRequest();
        CalendarDate = CalendarLinks.FromQuery(Request);
        Partner = pair.Other(Me);
        var projects = db.SharedPlans.AsNoTracking().Where(p => p.RelationshipId == pair.Id);
        if (day > 0) {
            var occurrence = await dates.GetOccurrenceAsync(day.Value, true, ct);
            if (occurrence == null) return NotFound();
            var ordinal = PlanBook.NextOrdinal(occurrence);
            var linked = await projects.SingleOrDefaultAsync(
                p => p.AnniversaryId == day && p.AnniversaryOrdinal == ordinal, ct);
            if (linked == null) return RedirectToPage("New", new { day, ordinal });
            return RedirectToPage("Detail", new { project = linked.Id, comment });
        }
        if (project.HasValue) {
            Project = await projects.Include(p => p.Anniversary).SingleOrDefaultAsync(p => p.Id == project, ct);
            if (Project == null) return NotFound();
            Wishes = await PlanBook.Wishes(db, pair.Id).AsNoTracking().Where(l => l.SharedPlanId == project)
                .OrderBy(l => l.Item.SortOrder).ThenBy(l => l.ChecklistItemId).Select(l => l.Item).ToListAsync(ct);
        } else {
            Destinations = await projects.Where(p => !p.Archived).OrderByDescending(p => p.Id).ToListAsync(ct);
        }
        Plans = await PlanBook.Items(db, pair).AsNoTracking().Where(p => p.SharedPlanId == project)
            .OrderBy(p => p.Done).ThenBy(p => p.Due).ThenBy(p => p.Id).ToListAsync(ct);
        await LoadPhotos(ct);
        if (Target is {} date)
            Notes = await box.Shared(Me, Partner).Where(n => n.OpenOn == date).OrderBy(n => n.SentAt).ToListAsync(ct);
        if (comment.HasValue) {
            var published = book.Published(Me);
            Quote = await db.Comments.Where(c => c.Id == comment && c.IsApproved &&
                (c.AuthorId == Me || c.AuthorId == Partner) && published.Any(m => m.Id == c.MomentId))
                .Select(c => c.Content).SingleOrDefaultAsync(ct);
            if (Quote is null) return NotFound();
        }
        return Page();
    }

    public async Task<IActionResult> OnPostWishAsync(int project, int item, int version, string action,
        CancellationToken ct) {
        if (!ModelState.IsValid || action is not ("complete" or "unlink")) return BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await together.PairAsync(Me, ct) is not { } pair) return Forbid();
        var link = await PlanBook.Wishes(db, pair.Id).Include(l => l.Item).SingleOrDefaultAsync(
            l => l.SharedPlanId == project && l.ChecklistItemId == item, ct);
        if (link == null) return NotFound();
        var wish = link.Item;
        if (wish.Version != version) return Back(project, "清单刚有更新，请再看一眼。");
        if (action == "unlink") {
            db.ChecklistPlans.Remove(link);
        } else {
            // 筹备和实现心愿是两件事。重复提交只会确认完成，不能反向取消或覆盖原日期。
            if (wish.Done) return Back(project, "这条心愿已经实现了。");
            wish.Done = true;
            wish.CompletedOn = Today;
        }
        wish.Version++;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Back(project, action == "unlink" ? "已解除关联，计划和心愿都还在。" : "已在恋爱清单里打勾，记下了今天。");
    }

    public async Task<IActionResult> OnPostProjectAsync(int project, int version, string action, string? kind,
        string? title, DateOnly? date, CancellationToken ct, bool remember = false, DateOnly? returnDate = null) {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await together.PairAsync(Me, ct) is not { } pair) return Forbid();
        var plan = await db.SharedPlans.Include(p => p.Anniversary)
            .SingleOrDefaultAsync(p => p.Id == project && p.RelationshipId == pair.Id, ct);
        if (plan == null) return NotFound();
        if (!ModelState.IsValid) return BadRequest();
        if (plan.Version != version) return Back(project, "对方刚改过计划，请看一眼再调整。");
        switch (action) {
            case "archive" when !plan.Archived:
                plan.Archived = true;
                break;
            case "restore" when plan.Archived:
                plan.Archived = false;
                break;
            case "save" when !plan.Archived:
                if (title?.Trim() is not { Length: > 0 and <= 80 } name || date?.Year is < 1902 or > 2099 ||
                    PlanBook.Find(kind) is not { } template)
                    return Back(project, "请检查计划名称、类型和日期。");
                var departure = plan.AnniversaryId == null ? date : PlanBook.Date(plan);
                if (template.Key != "travel") returnDate = null;
                if (PlanBook.TravelReturnError(departure, returnDate) is { } error) return Back(project, error);
                if (plan.AnniversaryId == null) {
                    if (remember) {
                        if (date == null) return Back(project, "想记入纪念日，请先定好目标日。");
                        var day = await PlanBook.RememberAsync(dates, template, name, date.Value, Me, ct);
                        plan.AnniversaryId = day.Id;
                        plan.AnniversaryOrdinal = 0;
                        await PlanBook.Items(db, pair).Where(p => p.SharedPlanId == project)
                            .ExecuteUpdateAsync(s => s.SetProperty(p => p.AnniversaryId, day.Id), ct);
                    }
                    plan.TargetDate = date;
                }
                plan.Title = name;
                plan.Kind = template.Key;
                plan.ReturnDate = returnDate;
                break;
            default: return BadRequest();
        }
        plan.Version++;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Back(project, "计划已更新，请重新确认。"); }
        await tx.CommitAsync(ct);
        if (!plan.Archived) return Back(project, action == "restore" ? "计划已恢复。" :
            remember ? "计划已更新，这一天也记入了纪念日。" : "计划已更新。");
        Notice = "已归档，计划中的事项暂停提醒。随时可以恢复。";
        return RedirectToPage("Index");
    }

    public async Task<IActionResult> OnPostAddAsync(int? project, string? title, DateOnly? due, int? assigned,
        bool remind, string? memo, string? a, string? b, string? photoA, string? photoB, CancellationToken ct, bool fromCalendar = false) {
        if (await together.PairAsync(Me, ct) is not { } pair) return Forbid();
        var partner = pair.Other(Me);
        var decision = a != null || b != null || photoA != null || photoB != null;
        if (!ModelState.IsValid || title?.Trim() is not { Length: > 0 and <= 80 } text ||
            due?.Year is not (>= 1902 and <= 2099) || (assigned.HasValue && assigned != Me && assigned != partner) ||
            memo?.Length > 2000 ||
            (decision && (a?.Trim() is not { Length: > 0 and <= 80 } || b?.Trim() is not { Length: > 0 and <= 80 })))
            return Back(project, "请写下事项和日期。想一起选时，两个选项都要填写。");
        if (photoA != null || photoB != null) {
            await LoadPhotos(ct);
            if ((photoA != null && !Photos.ContainsKey(photoA)) || (photoB != null && !Photos.ContainsKey(photoB)))
                return Back(project, "有照片不再可见，请重新选。");
        }
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var group = project == null ? null : await db.SharedPlans.SingleOrDefaultAsync(
            p => p.Id == project && p.RelationshipId == pair.Id && !p.Archived, ct);
        if (project.HasValue && group == null) return NotFound();
        var item = new WeddingPlan { AuthorId = Me, AssignedTo = assigned, Due = due.Value, Title = text,
            Memo = memo?.Trim() ?? "", SharedPlanId = project, AnniversaryId = group?.AnniversaryId,
            RemindWeek = remind && due.Value >= Today.AddDays(7), IsDecision = decision, OptionA = a?.Trim() ?? "", OptionB = b?.Trim() ?? "",
            PhotoA = photoA, PhotoB = photoB };
        db.Add(item);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        Notify(partner, project, item.Id, "有一件事想和你一起准备");
        if (fromCalendar) return LocalRedirect(CalendarLinks.Day(item.Due));
        return Back(project, remind && !item.RemindWeek ? "已记下这件事。已过提前一周的提醒时间。" : "已记下这件事。");
    }

    public async Task<IActionResult> OnPostChangeAsync(int id, int version, string action, DateOnly? due,
        string? choice, string? reason, int? destination, CancellationToken ct, bool? remind = null) {
        if (await together.PairAsync(Me, ct) is not { } pair) return Forbid();
        if (!ModelState.IsValid) return BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var plan = await PlanBook.ActiveItems(db, pair).SingleOrDefaultAsync(p => p.Id == id, ct);
        if (plan == null) return NotFound();
        if (plan.Version != version) return Back(plan.SharedPlanId, "对方刚更新了事项。看看新内容，再确认一次吧。");
        var news = "我们的计划有了新进展";
        switch (action) {
            case "group" when destination != null && plan.SharedPlanId == null:
                var project = await db.SharedPlans.SingleOrDefaultAsync(
                    p => p.RelationshipId == pair.Id && p.Id == destination && !p.Archived, ct);
                if (project == null) return NotFound();
                plan.SharedPlanId = project.Id;
                plan.AnniversaryId = project.AnniversaryId;
                break;
            case "choose" when plan.IsDecision && !plan.Done && choice is "A" or "B" && reason?.Length is not > 300:
                if (User.Role() == UserRole.Boy) {
                    plan.BoyChoice = choice;
                    plan.BoyReason = reason?.Trim() ?? "";
                } else {
                    plan.GirlChoice = choice;
                    plan.GirlReason = reason?.Trim() ?? "";
                }
                plan.Done = plan.BoyChoice == plan.GirlChoice;
                break;
            case "move" when due?.Year is >= 1902 and <= 2099 && !plan.Done:
                plan.Due = due.Value;
                plan.RemindWeek = (remind ?? plan.RemindWeek) && due.Value >= Today.AddDays(7);
                news = "约好的事换了一天";
                break;
            case "toggle" when !plan.IsDecision:
                plan.Done = !plan.Done;
                break;
            case "reopen" when plan.Done && plan.IsDecision:
                if (User.Role() == UserRole.Boy) plan.BoyChoice = null;
                else plan.GirlChoice = null;
                plan.Done = false;
                break;
            case "claim" when !plan.Done:
                plan.AssignedTo = plan.AssignedTo == Me ? null : Me;
                break;
            case "remove" when plan.AuthorId == Me && plan.BoyChoice == null && plan.GirlChoice == null && !plan.Done:
                db.Remove(plan);
                break;
            default: return BadRequest();
        }
        plan.Version++;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Back(plan.SharedPlanId, "事项已更新，请再确认一次。"); }
        await tx.CommitAsync(ct);
        Notify(pair.Other(Me), plan.SharedPlanId, action == "remove" ? null : plan.Id, news);
        return Back(plan.SharedPlanId, plan.Done && action is "toggle" or "choose" ? "我们做到了。" : "事项已更新。");
    }

    private void Notify(int partner, int? project, int? item, string text) =>
        queue.Enqueue(NotificationRequest.ToUser(NotificationTopic.Anniversary, partner,
            new PushMessage(text, "回小窝一起看看。", PlanBook.Link(project, item), "plans")));

    private LocalRedirectResult Back(int? project, string text) {
        Notice = text;
        return LocalRedirect(PlanBook.Link(project));
    }
}
