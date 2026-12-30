// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Time;
using OurStory.Data;
using System.Globalization;

namespace OurStory.Web.Infrastructure;

public sealed record CoupleEvent(DateOnly Date, string Kind, string Title, string Url);
public sealed record GardenMemory(DateOnly? Date, string Title, string Url);
public sealed record Garden(int Water, int Leaves, int Flowers, int Fruits,
    IReadOnlyList<GardenMemory> Blossoms, IReadOnlyList<GardenMemory> Harvest);

/// <summary>把已有记录投影为两人的日历和爱情树。每次读取都重新检查，不保存派生副本。</summary>
public sealed class CoupleDays(OurStoryDbContext db, SiteClock clock, MemoryBook book) {
    private readonly TogetherService _together = new(db, clock);
    public async Task<bool> AllowedAsync(int me, CancellationToken ct) => await _together.PairAsync(me, ct) != null;

    private static string ChecklistUrl(int id) => $"/checklist?focus={id}#item-{id}";

    public async Task<IReadOnlyList<CoupleEvent>> CalendarAsync(int me, DateOnly first, CancellationToken ct) {
        if (await _together.PairAsync(me, ct) is not { } pair) return [];
        var partner = pair.Other(me);
        var last = first.AddMonths(1).AddDays(-1);
        var events = new List<CoupleEvent>();
        foreach (var a in await book.AnniversariesAsync(first.Year, ct)) {
            if (a.Date >= first && a.Date <= last)
                events.Add(new(a.Date, a.IsLunar ? "农历纪念日" : "纪念日", a.Title, $"/anniversaries/{a.Id}"));
        }
        var done = await db.ChecklistItems.Where(c => c.RelationshipId == pair.Id && c.RemovedAt == null &&
                c.Done && c.CompletedOn >= first && c.CompletedOn <= last)
            .OrderBy(c => c.Id).Select(c => new { c.Id, c.Title, c.CompletedOn }).ToListAsync(ct);
        foreach (var c in done) events.Add(new(c.CompletedOn!.Value, "清单完成", c.Title, ChecklistUrl(c.Id)));

        // 已关联的目标日在纪念日中展示一次，独立目标日只进入双人日历。
        var targets = await db.SharedPlans.Where(p => p.RelationshipId == pair.Id && !p.Archived &&
                p.AnniversaryId == null && p.TargetDate >= first && p.TargetDate <= last)
            .OrderBy(p => p.Id).Select(p => new { p.Id, p.Title, p.TargetDate }).ToListAsync(ct);
        foreach (var p in targets) events.Add(new(p.TargetDate!.Value, "计划", p.Title, PlanBook.Link(p.Id)));
        var plans = await PlanBook.ActiveItems(db, pair).Where(p => p.Due >= first && p.Due <= last)
            .OrderBy(p => p.Id).Select(p => new { p.Due, p.Id, p.Title, p.Done, p.SharedPlanId }).ToListAsync(ct);
        foreach (var p in plans) events.Add(new(p.Due, p.Done ? "约定完成" : "约定", p.Title,
            PlanBook.Link(p.SharedPlanId, p.Id)));

        // 改期前仍展示原约会，不把单方提议计为共同安排。
        var now = DateTimeOffset.UtcNow;
        var dates = await db.ShopItems.Where(i => i.AgreedDate >= first && i.AgreedDate <= last &&
                (i.Status == ShopItemStatus.Used || ((i.Status == ShopItemStatus.Redeemed || i.Status == ShopItemStatus.PendingConfirm) &&
                    (i.ExpiresAt == null || i.ExpiresAt > now))) &&
                ((i.BuyerId == me && i.SellerId == partner) || (i.BuyerId == partner && i.SellerId == me)))
            .OrderBy(i => i.Id).Select(i => new { i.Id, i.Title, i.AgreedDate, i.Status }).ToListAsync(ct);
        foreach (var d in dates) events.Add(new(d.AgreedDate!.Value, d.Status == ShopItemStatus.Used ? "约会完成" : "约会",
            d.Title, $"/shop/warehouse?focus={d.Id}#wish-{d.Id}"));
        foreach (var item in await _together.CalendarAsync(pair, me, first, last, ct))
            events.Add(new(item.Date, item.Weekend ? "周末" : "打卡", item.Title, item.Url));
        return events.OrderBy(e => e.Date).ToArray();
    }

    // 按站点当地日期，闰日周年在平年落到二月最后一天。
    public static int Rings(DateTime start, DateOnly today) {
        var first = DateOnly.FromDateTime(start);
        if (start == default || today < first) return 0;
        var years = today.Year - first.Year;
        return first.AddYears(years) > today ? years - 1 : years;
    }

    public async Task<Garden?> TreeAsync(int me, DateOnly? month, CancellationToken ct) {
        if (await _together.PairAsync(me, ct) is not { } pair) return null;
        var water = db.Heartbeats.Where(h => (h.UserId == pair.Boy && h.Role == UserRole.Boy) ||
            (h.UserId == pair.Girl && h.Role == UserRole.Girl));
        var leaves = db.AffinityDailyQuestions.Where(q => !q.IsInvitation && !q.IsDeferred &&
            q.Answers.Any(a => a.UserId == pair.Boy) && q.Answers.Any(a => a.UserId == pair.Girl));
        var blooms = book.Published(me);
        var fruits = db.ChecklistItems.Where(c => c.RelationshipId == pair.Id && c.Done && c.RemovedAt == null);
        if (month is { } first) {
            var until = first.AddMonths(1);
            var localStart = clock.ToUtc(first.ToDateTime(TimeOnly.MinValue));
            var localEnd = clock.ToUtc(until.ToDateTime(TimeOnly.MinValue));
            var key = first.ToString("yyyy-MM-", CultureInfo.InvariantCulture);
            water = water.Where(h => h.ClickDay.StartsWith(key));
            leaves = leaves.Where(q => q.Day.StartsWith(key));
            blooms = blooms.Where(m => m.MomentDate >= localStart && m.MomentDate < localEnd);
            fruits = fruits.Where(c => c.CompletedOn >= first && c.CompletedOn < until);
        }

        var drops = await water.CountAsync(ct);
        var green = await leaves.CountAsync(ct);
        var flowers = await blooms.CountAsync(ct);
        var harvest = await fruits.CountAsync(ct);
        // 只取树上能展示的条目，不加载日记正文、题目答案或照片。
        var stories = await blooms.OrderByDescending(m => m.MomentDate).ThenByDescending(m => m.Id)
            .Take(4).Select(m => new { m.Title, m.MomentDate, m.Slug }).ToListAsync(ct);
        var wishes = await fruits.OrderByDescending(c => c.CompletedOn).ThenByDescending(c => c.Id)
            .Take(4).Select(c => new { c.Title, c.CompletedOn, c.Id }).ToListAsync(ct);
        return new Garden(drops, green, flowers, harvest,
            stories.Select(m => new GardenMemory(DateOnly.FromDateTime(clock.ToLocal(m.MomentDate)), m.Title, "/moments/" + m.Slug)).ToArray(),
            wishes.Select(c => new GardenMemory(c.CompletedOn, c.Title, ChecklistUrl(c.Id))).ToArray());
    }
}
