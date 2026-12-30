// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Services.Cycles;
using System.Globalization;

namespace OurStory.Web.Infrastructure;

public sealed record DayLink(string Label, string Url, string Group);
public sealed record CoupleEvent(DateOnly Date, string Kind, string Title, string Url) {
    public string Group { get; init; } = "plan";
    public string? Detail { get; init; }
    public bool Private { get; init; }
    public bool Completed { get; init; }
    public int Order { get; init; } = 1;
    public IReadOnlyList<DayLink> Links { get; init; } = [];
    public bool Matches(string scope) => scope == "" || Group == scope || (Private && scope == "personal") ||
        Links.Any(link => link.Group == scope);
}
public sealed record GardenMemory(DateOnly? Date, string Title, string Url);
public sealed record Garden(int Water, int Leaves, int Flowers, int Fruits,
    IReadOnlyList<GardenMemory> Blossoms, IReadOnlyList<GardenMemory> Harvest);

/// <summary>把已有记录投影为两人的日历和爱情树。每次读取都重新检查，不保存派生副本。</summary>
public sealed partial class CoupleDays(OurStoryDbContext db, SiteClock clock, MemoryBook book, ICycleService? cycles = null) {
    private readonly TogetherService _together = new(db, clock);
    public async Task<bool> AllowedAsync(int me, CancellationToken ct) => await _together.PairAsync(me, ct) != null;

    private static string ChecklistUrl(int id) => $"/checklist?focus={id}#item-{id}";

    public Task<IReadOnlyList<CoupleEvent>> CalendarAsync(int me, DateOnly first, CancellationToken ct) =>
        RangeAsync(me, first, first.AddMonths(1).AddDays(-1), ct);

    public async Task<IReadOnlyList<CoupleEvent>> RangeAsync(int me, DateOnly first, DateOnly last,
        CancellationToken ct, DateOnly? togetherSince = null) {
        if (first > last || first.Year < 2 || last.Year > 9998 || last.DayNumber - first.DayNumber > 92 ||
            await _together.PairAsync(me, ct) is not { } pair) return [];
        var events = new List<CoupleEvent>();
        var dates = new Dictionary<(int Id, DateOnly Date), int>();
        for (int year = first.Year; year <= last.Year; year++) {
            var anniversaries = await book.AnniversariesAsync(year, ct);
            foreach (var a in anniversaries) {
                if (a.Date < first || a.Date > last) continue;
                dates[(a.Id, a.Date)] = events.Count;
                events.Add(new(a.Date, a.IsLunar ? "农历纪念日" : "纪念日", a.Title, $"/anniversaries/{a.Id}") {
                    Group = "important", Detail = a.Years > 0 ? $"第 {a.Years} 周年" : null,
                    Links = a.Years > 0 ? [new($"回到 {a.Origin:yyyy 年 M 月 d 日}", CalendarLinks.Day(a.Origin), "important")] : []
                });
            }
            if (togetherSince is { } start && year >= start.Year) {
                var date = start.AddYears(year - start.Year);
                if (date >= first && date <= last && !anniversaries.Any(a => a.Date == date && a.IsLove && a.Origin == start)) {
                    events.Add(new(date, "相恋", year == start.Year ? "在一起的第一天" : $"在一起 {year - start.Year} 周年", "/tree") {
                        Group = "important", Links = date == start ? [] :
                            [new($"回到 {start:yyyy 年 M 月 d 日}", CalendarLinks.Day(start), "important")]
                    });
                }
            }
        }
        var weekend = await AddDatesAsync(events, pair, me, first, last, ct);
        await AddPlansAsync(events, dates, weekend, pair, me, first, last, ct);
        await AddPersonalAsync(events, pair, me, first, last, ct);
        return events.OrderBy(e => e.Date).ThenBy(e => e.Order).ToArray();
    }

    // 用来源编号和发生日关联，保留一张卡片和每个原始入口。分工与目标同日也各自独立。
    private async Task AddPlansAsync(List<CoupleEvent> events, Dictionary<(int, DateOnly), int> dates,
        Dictionary<(int, DateOnly), int> weekend, TogetherService.Pair pair, int me, DateOnly first, DateOnly last, CancellationToken ct) {
        void Attach(int index, string label, string url, string group) {
            var item = events[index];
            events[index] = item with { Links = [.. item.Links, new(label, url, group)] };
        }
        var targets = await db.SharedPlans.Where(p => p.RelationshipId == pair.Id && !p.Archived &&
                ((p.TargetDate >= first && p.TargetDate <= last) || (p.ReturnDate >= first && p.ReturnDate <= last)))
            .OrderBy(p => p.Id).Select(p => new { p.Id, p.Title, p.Kind, p.TargetDate, p.ReturnDate, p.AnniversaryId }).ToListAsync(ct);
        var scheduled = new Dictionary<(int, DateOnly), int>();
        foreach (var p in targets) {
            if (p.TargetDate is not { } start) continue;
            var travel = p.Kind == "travel";
            var label = travel ? (start == p.ReturnDate ? "当日往返" : "出发") : "计划";
            var url = PlanBook.Link(p.Id);
            if (start >= first && start <= last) {
                if (p.AnniversaryId is { } id && dates.TryGetValue((id, start), out var index)) {
                    scheduled[(p.Id, start)] = index;
                    Attach(index, $"{label} · {p.Title}", url, "plan");
                } else {
                    scheduled[(p.Id, start)] = events.Count;
                    events.Add(new(start, label, p.Title, url));
                }
            }
            if (travel && p.ReturnDate is { } end && end > start && end >= first && end <= last) {
                scheduled[(p.Id, end)] = events.Count;
                events.Add(new(end, "返程", p.Title, url));
            }
        }
        var done = await (from c in db.ChecklistItems
            where c.RelationshipId == pair.Id && c.RemovedAt == null && c.Done && c.CompletedOn >= first && c.CompletedOn <= last
            orderby c.Id
            select new { c.Id, c.Title, c.CompletedOn, PlanId = db.ChecklistPlans.Where(l => l.ChecklistItemId == c.Id)
                .Select(l => (int?)l.SharedPlanId).FirstOrDefault() }).ToListAsync(ct);
        foreach (var c in done) {
            var date = c.CompletedOn!.Value;
            if ((c.PlanId is { } id && scheduled.TryGetValue((id, date), out var index)) ||
                weekend.TryGetValue((c.Id, date), out index))
                Attach(index, $"清单完成 · {c.Title}", ChecklistUrl(c.Id), "memory");
            else events.Add(new(date, "清单完成", c.Title, ChecklistUrl(c.Id)) { Group = "memory" });
        }
        var plans = await PlanBook.ActiveItems(db, pair).Where(p => p.Due >= first && p.Due <= last)
            .OrderBy(p => p.Id).Select(p => new { p.Due, p.Id, p.Title, p.Done, p.SharedPlanId, p.AssignedTo,
                Plan = p.SharedPlan == null ? null : p.SharedPlan.Title }).ToListAsync(ct);
        foreach (var p in plans) {
            var mine = p.AssignedTo == me;
            var who = mine ? "我负责" : p.AssignedTo == null ? "一起" : "对方负责";
            events.Add(new(p.Due, "分工", p.Title, PlanBook.Link(p.SharedPlanId, p.Id)) {
                Detail = who + (p.Plan == null ? "" : " · " + p.Plan) +
                    (p.Done ? " · 已完成" : p.Due < clock.Today ? " · 待改期" : p.Due == clock.Today ? " · 今天截止" : " · 当天截止"),
                Order = p.Done ? 3 : mine ? 0 : p.AssignedTo == null ? 1 : 2, Completed = p.Done
            });
        }
    }

    private async Task<Dictionary<(int, DateOnly), int>> AddDatesAsync(List<CoupleEvent> events, TogetherService.Pair pair, int me, DateOnly first,
        DateOnly last, CancellationToken ct) {
        var now = DateTimeOffset.UtcNow;
        var partner = pair.Other(me);
        var from = clock.ToUtc(first.ToDateTime(TimeOnly.MinValue));
        var until = clock.ToUtc(last.AddDays(1).ToDateTime(TimeOnly.MinValue));
        var weekend = new Dictionary<(int, DateOnly), int>();
        var dates = await db.ShopItems.Where(i =>
                ((i.AgreedDate >= first && i.AgreedDate <= last) || (i.DateProposal >= first && i.DateProposal <= last)
                    || (i.AgreedDate != null && i.UsedAt >= from && i.UsedAt < until)) &&
                (i.Status == ShopItemStatus.Used || ((i.Status == ShopItemStatus.Redeemed || i.Status == ShopItemStatus.PendingConfirm) &&
                    (i.ExpiresAt == null || i.ExpiresAt > now))) &&
                ((i.BuyerId == me && i.SellerId == partner) || (i.BuyerId == partner && i.SellerId == me)))
            .OrderBy(i => i.Id).Select(i => new { i.Id, i.Title, i.AgreedDate, i.Status, i.UsedAt, i.DateProposal, i.ProposedById }).ToListAsync(ct);
        var ids = dates.Select(d => d.Id).ToArray();
        var rounds = await db.WeekendRounds.Where(r => r.RelationshipId == pair.Id && r.BoyId == pair.Boy &&
                r.GirlId == pair.Girl && r.ShopItemId != null && ids.Contains(r.ShopItemId.Value))
            .Select(r => new { r.ShopItemId, r.Saturday, r.ChecklistItemId }).ToDictionaryAsync(r => r.ShopItemId!.Value, ct);
        foreach (var d in dates) {
            var url = $"/shop/warehouse?focus={d.Id}#wish-{d.Id}";
            var used = d.Status == ShopItemStatus.Used;
            var round = rounds.GetValueOrDefault(d.Id);
            IReadOnlyList<DayLink> links = round == null ? [] :
                [new("周末默契", $"/weekend?date={round.Saturday:yyyy-MM-dd}", used ? "memory" : "plan")];
            var occurred = used && d.UsedAt is { } instant ? DateOnly.FromDateTime(clock.ToLocal(instant)) : d.AgreedDate;
            if (occurred is { } day && day >= first && day <= last) {
                if (used && round?.ChecklistItemId is { } item) weekend[(item, day)] = events.Count;
                events.Add(new(day, used ? "约会完成" : "约会", d.Title, url) {
                    Completed = used, Group = used ? "memory" : "plan", Links = links,
                    Detail = used && day != d.AgreedDate && d.AgreedDate is { } agreed ? $"原约 {agreed:M 月 d 日}" :
                        !used && d.DateProposal is { } next && next != day &&
                        (d.ProposedById == me || d.ProposedById == partner) ? $"想改到 {next:M 月 d 日}，还没确认" : null
                });
            }
            if (!used && d.DateProposal is { } proposed && proposed != d.AgreedDate && proposed >= first && proposed <= last &&
                (d.ProposedById == me || d.ProposedById == partner))
                events.Add(new(proposed, d.AgreedDate == null ? "约会邀请" : "改期提议", d.Title, url) {
                    Group = "pending", Links = round == null ? [] :
                        [new("周末默契", $"/weekend?date={round.Saturday:yyyy-MM-dd}", "pending")],
                    Detail = (d.ProposedById == me ? "等对方回应" : "等我回应") +
                        (d.AgreedDate is { } old ? $" · 原约 {old:M 月 d 日} 仍保留" : "")
                });
        }
        foreach (var item in await _together.CalendarAsync(pair, me, first, last, ct, showInvitations: true))
            events.Add(new(item.Date, item.Weekend ? "周末" : "打卡", item.Title, item.Url) {
                Group = item.Weekend ? "pending" : "trace"
            });
        return weekend;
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
