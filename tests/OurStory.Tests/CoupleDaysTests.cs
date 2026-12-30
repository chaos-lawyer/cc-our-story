// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Configuration;
using OurStory.Core.Entities;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Web.Infrastructure;
using OurStory.Web.Synology;
using Xunit;

namespace OurStory.Tests;

public sealed class CoupleDaysTests {
    private static CoupleDays Service(OurStoryDbContext db) {
        var config = new OurStoryConfiguration();
        config.Site.TimeZone = "Asia/Shanghai";
        var clock = new SiteClock(new ActiveConfiguration(new ConfigurationStore("."), config));
        // 这两个查询只依赖本地数据库，测试不配置照片库。
        return new CoupleDays(db, clock, new MemoryBook(db, clock, null!, new SynologyOptions(null)));
    }

    [Fact]
    public void RingsFollowTheLocalAnniversaryIncludingLeapDay() {
        var first = new DateTime(2024, 2, 29);
        Assert.Equal(0, CoupleDays.Rings(default, new(2025, 2, 28)));
        Assert.Equal(0, CoupleDays.Rings(first, new(2024, 2, 28)));
        Assert.Equal(0, CoupleDays.Rings(first, new(2025, 2, 27)));
        Assert.Equal(1, CoupleDays.Rings(first, new(2025, 2, 28)));
        Assert.Equal(3, CoupleDays.Rings(first, new(2028, 2, 28)));
        Assert.Equal(4, CoupleDays.Rings(first, new(2028, 2, 29)));
    }

    [Fact]
    public async Task TreeCountsSharedActivityByLocalMonthAndRechecksVisibility() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var db = h.Db;
        var pair = await db.CoupleRelationships.SingleAsync();
        var service = Service(db);
        var month = new DateOnly(2024, 2, 1);
        var end = new DateTimeOffset(2024, 2, 29, 16, 0, 0, TimeSpan.Zero);
        Moment Diary(string slug, MomentStatus status) => new() {
            AuthorId = b, Title = slug, Slug = slug, MomentDate = end.AddMinutes(-1), Status = status
        };
        AffinityDailyQuestion Daily(string date) => new() {
            Day = date, Type = AffinityQuestionType.OpenEnded,
            Answers = { new() { UserId = a, Role = UserRole.Boy, TextAnswer = "甲" },
                new() { UserId = b, Role = UserRole.Girl, TextAnswer = "乙" } }
        };
        var story = Diary("flower", MomentStatus.Published);
        var march = Diary("march", MomentStatus.Published);
        march.MomentDate = end;
        var invitation = Daily("2024-02-28");
        invitation.IsInvitation = true;
        var pending = Daily("2024-02-27");
        pending.Answers.Remove(pending.Answers.Last());
        var fruit = new ChecklistItem { RelationshipId = pair.Id, Done = true, CompletedOn = month, Title = "星空" };
        db.AddRange(story, march, Diary("draft", MomentStatus.Draft), Diary("deleted", MomentStatus.Trashed),
            new Heartbeat { Role = UserRole.Boy, UserId = a, ClickDay = "2024-02-29" },
            new Heartbeat { Role = UserRole.Girl, UserId = b, ClickDay = "2024-03-01" },
            new Heartbeat { Role = UserRole.Guest, ClickDay = "2024-02-29" },
            invitation, pending, Daily("2024-02-29"), Daily("2024-03-01"), fruit,
            new ChecklistItem { RelationshipId = pair.Id, Done = true, Title = "未注明日期" },
            new ChecklistItem { RelationshipId = pair.Id, Done = true, CompletedOn = month, RemovedAt = end });
        await db.SaveChangesAsync();

        var feb = await service.TreeAsync(a, month, default);
        Assert.NotNull(feb);
        Assert.Equal((1, 1, 1, 1), (feb.Water, feb.Leaves, feb.Flowers, feb.Fruits));
        Assert.Equal(new GardenMemory(new(2024, 2, 29), "flower", "/moments/flower"), Assert.Single(feb.Blossoms));
        Assert.Equal($"/checklist?focus={fruit.Id}#item-{fruit.Id}", Assert.Single(feb.Harvest).Url);
        var all = await service.TreeAsync(b, null, default);
        Assert.NotNull(all);
        Assert.Equal((2, 2, 2, 2), (all.Water, all.Leaves, all.Flowers, all.Fruits));
        Assert.Equal("march", all.Blossoms.First().Title);
        fruit.Done = false;
        story.Status = MomentStatus.Draft;
        await db.SaveChangesAsync();
        var changed = await service.TreeAsync(a, month, default);
        Assert.NotNull(changed);
        Assert.Empty(changed.Blossoms);
        Assert.Empty(changed.Harvest);
        pair.IsActive = false;
        await db.SaveChangesAsync();
        Assert.False(await service.AllowedAsync(a, default));
        Assert.Null(await service.TreeAsync(b, null, default));
        Assert.Empty(await service.CalendarAsync(a, month, default));
    }

    [Fact]
    public async Task CalendarKeepsOnlySharedDatesAndDoesNotRevealTentativeChoices() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var db = h.Db;
        var pair = (await db.CoupleRelationships.SingleAsync()).Id;
        var first = new DateOnly(2025, 1, 1);
        var last = first.AddDays(30);
        var done = new ChecklistItem { Title = "落日", Done = true, CompletedOn = last, RelationshipId = pair };
        var plan = new WeddingPlan { AuthorId = a, Due = first, Title = "试礼服" };
        var agreed = new ShopItem { BuyerId = a, SellerId = b, Status = ShopItemStatus.Redeemed,
            Title = "看展", AgreedDate = first, DateProposal = last };
        db.AddRange(done, plan, agreed,
            new Anniversary { Title = "春节", AnniversaryDate = new(2024, 2, 10), CalendarType = AnniversaryCalendarType.Lunar },
            new Anniversary { Title = "去年", AnniversaryDate = new(2024, 1, 1), RepeatYearly = false },
            new ShopItem { SellerId = a, BuyerId = b, DateProposal = last, Status = ShopItemStatus.Redeemed },
            new ShopItem { SellerId = a, BuyerId = b, AgreedDate = last, Status = ShopItemStatus.PendingConfirm,
                ExpiresAt = DateTimeOffset.UtcNow.AddDays(-1) },
            new WeddingPlan { AuthorId = b, Due = last.AddDays(1) },
            new ChecklistItem { CompletedOn = last, Done = true, RemovedAt = DateTimeOffset.UtcNow, RelationshipId = pair },
            new CoupleHabit { RelationshipId = pair, Title = "散步", Target = 1, StartedOn = first,
                Marks = { new() { UserId = b, Day = first, Count = 1 } } },
            new WeekendRound { RelationshipId = pair, BoyId = a, GirlId = b, Saturday = first.AddDays(3), BoyChoices = 14 });
        await db.SaveChangesAsync();

        var service = Service(db);
        var events = await service.CalendarAsync(a, first, default);
        Assert.Equal(6, events.Count);
        Assert.Contains(events, e => e.Date == first && e.Kind == "分工" && e.Title == plan.Title &&
            e.Url == $"/plans/detail#plan-{plan.Id}" && e.Detail!.StartsWith("一起"));
        Assert.Contains(new CoupleEvent(first, "约会", agreed.Title, $"/shop/warehouse?focus={agreed.Id}#wish-{agreed.Id}"), events);
        Assert.Contains(events, e => e.Title == "散步 · 对方已打卡" && e.Date == first);
        Assert.Contains(new CoupleEvent(first.AddDays(3), "周末", "周末默契", "/weekend?date=2025-01-04") { Group = "pending" }, events);
        Assert.Contains(events, e => e.Kind == "农历纪念日" && e.Date == new DateOnly(2025, 1, 29));
        Assert.Contains(new CoupleEvent(last, "清单完成", done.Title, $"/checklist?focus={done.Id}#item-{done.Id}") { Group = "memory" }, events);
        Assert.Empty(await service.CalendarAsync(-1, first, default));
    }

    [Fact]
    public async Task RelatedDatesShareOneCardAcrossTheYearAndKeepBothDestinations() {
        await using var h = SqliteHarness.Create();
        var (me, other) = await h.SeedCoupleAsync();
        var db = h.Db;
        var pair = (await db.CoupleRelationships.SingleAsync()).Id;
        var first = new DateOnly(2026, 12, 31);
        var end = first.AddDays(2);
        var start = first.AddYears(-2);
        var anniversary = new Anniversary { Title = "在一起啦", Kind = AnniversaryKind.Love, AnniversaryDate = start };
        var travel = new SharedPlan { Title = "去海边", RelationshipId = pair, Kind = "travel", TargetDate = first,
            ReturnDate = end, Anniversary = anniversary, AnniversaryOrdinal = 2 };
        var done = new ChecklistItem { Title = "看海", CompletedOn = first, Done = true, RelationshipId = pair };
        db.AddRange(new ChecklistPlan { Item = done, Plan = travel },
            new WeddingPlan { Title = travel.Title, AuthorId = me, AssignedTo = me, Due = first, SharedPlan = travel });
        await db.SaveChangesAsync();
        var service = Service(db);
        var events = await service.RangeAsync(me, first, end, default, start);
        Assert.Equal(3, events.Count);
        var combined = Assert.Single(events, e => e.Kind == "纪念日");
        Assert.True(combined.Matches("plan") && combined.Matches("memory") && combined.Matches("important"));
        Assert.Contains(combined.Links, x => x.Url == PlanBook.Link(travel.Id));
        Assert.Contains(combined.Links, x => x.Url == PlanBook.WishLink(done.Id));
        Assert.Equal("返程", Assert.Single(events, e => e.Date == end).Kind);
        Assert.StartsWith("我负责", Assert.Single(events, e => e.Kind == "分工").Detail);
        var mine = await service.RangeAsync(other, first, end, default, start);
        Assert.StartsWith("对方负责", Assert.Single(mine, e => e.Kind == "分工").Detail);
        done.Done = false;
        travel.Archived = true;
        await db.SaveChangesAsync();
        var remaining = Assert.Single(await service.RangeAsync(me, first, end, default, start));
        Assert.Equal("第 2 周年", remaining.Detail);
        Assert.Equal(CalendarLinks.Day(start), Assert.Single(remaining.Links).Url);
    }

    [Fact]
    public async Task WeekendProposalAndActualUseHaveOneEntryAndChangesRespectConfirmation() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var db = h.Db;
        var pair = (await db.CoupleRelationships.SingleAsync()).Id;
        var sat = new DateOnly(2027, 1, 2);
        var sun = sat.AddDays(1);
        var item = new ShopItem { BuyerId = b, SellerId = a, Status = ShopItemStatus.Redeemed,
            Title = "小城散步", DateProposal = sun, ProposedById = a };
        db.Add(item);
        await db.SaveChangesAsync();
        var round = new WeekendRound { RelationshipId = pair, BoyId = a, GirlId = b, Saturday = sat, ShopItemId = item.Id };
        db.Add(round);
        await db.SaveChangesAsync();
        var service = Service(db);
        var first = Assert.Single(await service.RangeAsync(b, sat, sun, default));
        Assert.Equal("pending", first.Group);
        Assert.Equal(sun, first.Date);
        Assert.Equal("等我回应", first.Detail);
        Assert.Equal("/weekend?date=2027-01-02", Assert.Single(first.Links).Url);
        Assert.Empty(await service.RangeAsync(a, sat, sat, default));

        item.AgreedDate = sat;
        await db.SaveChangesAsync();
        var changing = await service.RangeAsync(b, sat, sun, default);
        Assert.Equal(2, changing.Count);
        Assert.Equal(sat, Assert.Single(changing, e => e.Kind == "约会").Date);
        Assert.Equal(sun, Assert.Single(changing, e => e.Kind == "改期提议").Date);
        item.DateProposal = null;
        item.ProposedById = null;
        item.Status = ShopItemStatus.Used;
        item.UsedAt = new DateTimeOffset(2027, 1, 2, 16, 10, 0, TimeSpan.Zero);
        var done = new ChecklistItem { RelationshipId = pair, Title = item.Title, Done = true, CompletedOn = sun };
        db.Add(done);
        await db.SaveChangesAsync();
        round.ChecklistItemId = done.Id;
        await db.SaveChangesAsync();
        var kept = Assert.Single(await service.RangeAsync(b, sat, sun, default));
        Assert.Equal("约会完成", kept.Kind);
        Assert.Equal(sun, kept.Date);
        Assert.Equal(2, kept.Links.Count);
        Assert.Empty(await service.RangeAsync(a, sat, sat, default));
        Assert.Single(await service.RangeAsync(a, sun, sun, default));
    }
}
