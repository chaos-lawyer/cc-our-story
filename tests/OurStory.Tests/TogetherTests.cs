// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Services.Shop;
using OurStory.Web.Infrastructure;
using Xunit;

namespace OurStory.Tests;

public sealed class TogetherTests {
    private static ShopService Shop(SqliteHarness h) =>
        new(h.Db, new SettingsStub(), TestDoubles.NoPoints(), TestDoubles.Notifications(), TestDoubles.Clock());

    [Fact]
    public async Task TwoIndependentCountersUseSameDayMinimumAndRejectStaleUndo() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var svc = new TogetherService(h.Db, TestDoubles.Clock());
        var today = TestDoubles.Clock().Today;
        var yesterday = today.AddDays(-1);
        var id = (await svc.AddHabitAsync(a, "站起来活动", HabitPeriod.Day, 2, yesterday, default)).Id!.Value;
        Assert.False((await svc.AddHabitAsync(b, "站起来活动", HabitPeriod.Day, 2, today, default)).Saved);
        Assert.False((await svc.HabitAsync(a, id, 1, today.AddDays(1), "mark", 0, default)).Saved);
        Assert.False((await svc.HabitAsync(a, id, 1, today.AddDays(-2), "mark", 0, default)).Saved);
        Assert.True((await svc.HabitAsync(a, id, 1, today, "mark", 0, default)).Saved);
        Assert.False((await svc.HabitAsync(a, id, 1, today, "mark", 0, default)).Saved);
        Assert.True((await svc.HabitAsync(b, id, 1, yesterday, "mark", 0, default)).Saved);
        Assert.Equal(0, Assert.Single((await svc.HabitsAsync(a, default))!).Total);
        Assert.True((await svc.HabitAsync(b, id, 1, today, "mark", 0, default)).Saved);
        Assert.True((await svc.HabitAsync(a, id, 1, today, "mark", 1, default)).Saved);
        Assert.Equal(0, (await svc.TodayAsync(a, default)).RemainingHabits);
        Assert.Equal(1, (await svc.TodayAsync(b, default)).RemainingHabits);
        var shared = Assert.Single(await svc.CalendarAsync(a, today, today, default));
        Assert.Contains("一起完成 1 次", shared.Title);
        Assert.Equal(2, (await svc.CalendarAsync(a, yesterday, today, default)).Count);
        Assert.True((await svc.HabitAsync(b, id, 1, today, "mark", 1, default)).Saved);
        Assert.Equal(1, Assert.Single((await svc.HabitsAsync(a, default))!).Streak);
        Assert.False((await svc.HabitAsync(b, id, 1, today, "undo", 1, default)).Saved);
        Assert.True((await svc.HabitAsync(b, id, 1, today, "undo", 2, default)).Saved);
        Assert.Equal(new HabitDay(2, 1), Assert.Single((await svc.HabitsAsync(a, default))!).At(today));
    }

    [Fact]
    public async Task PauseProtectsExistingHistoryAndRequiresFreshVersion() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var svc = new TogetherService(h.Db, TestDoubles.Clock());
        var day = TestDoubles.Clock().Today;
        Assert.False((await svc.AddHabitAsync(a, "散步", HabitPeriod.Week, 8, day, default)).Saved);
        var id = (await svc.AddHabitAsync(a, "散步", HabitPeriod.Week, 2, day, default)).Id!.Value;
        Assert.True((await svc.HabitAsync(b, id, 1, day, "mark", 0, default)).Saved);
        Assert.True((await svc.HabitAsync(a, id, 1, day, "pause", 0, default)).Saved);
        Assert.Equal(0, (await svc.TodayAsync(a, default)).ActiveHabits);
        Assert.False((await svc.HabitAsync(a, id, 2, day, "mark", 0, default)).Saved);
        Assert.False((await svc.HabitAsync(b, id, 1, day, "resume", 0, default)).Saved);
        Assert.True((await svc.HabitAsync(b, id, 2, day, "resume", 0, default)).Saved);
        Assert.True((await svc.HabitAsync(a, id, 3, day, "mark", 0, default)).Saved);
        Assert.Equal(1, Assert.Single((await svc.HabitsAsync(b, default))!).Completed);
    }

    [Fact]
    public void StreakAcrossLeapMonthAndFullPauseIgnoresOpenPeriod() {
        var start = new DateOnly(2023, 12, 31);
        var habit = new CoupleHabit { StartedOn = start, Period = HabitPeriod.Month, Target = 1 };
        habit.Pauses.Add(new() { From = new(2024, 1, 1), ResumedOn = new(2024, 2, 1) });
        foreach (var day in new[] { start, new DateOnly(2024, 2, 29) })
            foreach (var me in new[] { 1, 2 }) habit.Marks.Add(new() { UserId = me, Count = 1, Day = day });
        var march = TogetherService.Progress(habit, 1, 2, new(2024, 3, 1));
        Assert.Equal(2, march.Streak);
        Assert.Equal(0, march.Completed);
        Assert.Equal(0, TogetherService.Progress(habit, 1, 2, new(2024, 4, 1)).Streak);
        Assert.False(march.CanMark(new(2024, 1, 1)));
        Assert.Equal(new DateOnly(2024, 12, 30), TogetherService.Start(new(2025, 1, 5), HabitPeriod.Week));
    }

    [Fact]
    public async Task WeekendLocksThreeChoicesAndOnlyRevealsAfterBothVote() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var svc = new TogetherService(h.Db, TestDoubles.Clock());
        var date = TogetherService.Saturday(TestDoubles.Clock().Today);
        Assert.False((await svc.VoteAsync(a, date, [1, 2, 2], default)).Saved);
        Assert.False((await svc.VoteAsync(a, date, [1, 2, 99], default)).Saved);
        Assert.False((await svc.VoteAsync(a, date.AddDays(-7), [1, 2, 3], default)).Saved);
        Assert.True((await svc.VoteAsync(a, date, [1, 2, 3], default)).Saved);
        Assert.False((await svc.VoteAsync(a, date, [1, 2, 4], default)).Saved);
        var before = (await svc.WeekendAsync(b, date, default))!;
        Assert.True(before.PartnerSubmitted);
        Assert.Empty(before.Theirs);
        Assert.Empty(before.Matches);
        Assert.Equal("周末默契", Assert.Single(await svc.CalendarAsync(b, date, date, default)).Title);
        Assert.False((await svc.PlanAsync(b, date, 1, date.AddDays(1), Shop(h), default)).Saved);
        Assert.True((await svc.VoteAsync(b, date, [4, 5, 6], default)).Saved);
        var after = (await svc.WeekendAsync(b, date, default))!;
        Assert.True(after.Revealed);
        Assert.Equal([1, 2, 3], after.Theirs.Select(i => i.Id));
        Assert.Empty(after.Matches);
        Assert.False((await svc.PlanAsync(a, date, 4, date.AddDays(1), Shop(h), default)).Saved);
        Assert.Empty(h.Db.ShopItems);
    }

    [Fact]
    public async Task MatchBecomesOneFreeGiftAndOneCompletedChecklistEntry() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var svc = new TogetherService(h.Db, TestDoubles.Clock());
        var shop = Shop(h);
        var date = TogetherService.Saturday(TestDoubles.Clock().Today);
        var when = date.AddDays(1);
        await svc.VoteAsync(a, date, [1, 3, 5], default);
        await svc.VoteAsync(b, date, [2, 4, 5], default);
        Assert.Equal(5, Assert.Single((await svc.WeekendAsync(a, date, default))!.Matches).Id);
        Assert.False((await svc.PlanAsync(a, date, 4, when, shop, default)).Saved);
        Assert.False((await svc.PlanAsync(a, date, 5, when.AddDays(1), shop, default)).Saved);
        Assert.True((await svc.PlanAsync(a, date, 5, when, shop, default)).Saved);
        Assert.False((await svc.PlanAsync(b, date, 5, when, shop, default)).Saved);
        var item = await h.Db.ShopItems.SingleAsync();
        Assert.True(item.IsPrivate);
        Assert.Equal(0, item.Price);
        Assert.Null(item.ExpiresAt);
        Assert.Equal(b, item.BuyerId);
        Assert.Equal(when, item.DateProposal);
        Assert.Null(item.AgreedDate);
        Assert.Equal(date, (await svc.WeekendDatesAsync(a, default))[item.Id]);
        Assert.Equal("周末默契", Assert.Single(await svc.CalendarAsync(b, date, date, default)).Title);
        Assert.False((await svc.KeepAsync(a, date, default)).Saved);
        Assert.True((await shop.ChangeAsync(item.Id, b, item.Revision, "accept", null, default)).Success);
        Assert.Equal(when, (await svc.WeekendAsync(a, date, default))!.Plan!.Agreed);
        Assert.Empty(await svc.CalendarAsync(b, date, date, default));
        Assert.True((await shop.RequestRedeemAsync(item.Id, b)).Success);
        var kept = await svc.KeepAsync(a, date, default);
        Assert.True(kept.Saved);
        Assert.Equal(kept.Id, (await svc.KeepAsync(b, date, default)).Id);
        var row = await h.Db.ChecklistItems.SingleAsync();
        Assert.True(row.Done);
        Assert.Equal(TestDoubles.Clock().Today, row.CompletedOn);
        Assert.Empty(h.Db.HeartPointEntries);
    }

    [Fact]
    public async Task InactivePairCannotReadOrModifyHabitsVotesOrSendCoupons() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var svc = new TogetherService(h.Db, TestDoubles.Clock());
        var day = TestDoubles.Clock().Today;
        var date = TogetherService.Saturday(day);
        var id = (await svc.AddHabitAsync(a, "整理照片", HabitPeriod.Month, 2, day, default)).Id!.Value;
        await svc.VoteAsync(a, date, [1, 2, 3], default);
        (await h.Db.CoupleRelationships.SingleAsync()).IsActive = false;
        await h.Db.SaveChangesAsync();
        Assert.Null(await svc.HabitsAsync(a, default));
        Assert.False((await svc.HabitAsync(a, id, 1, day, "mark", 0, default)).Saved);
        Assert.Null(await svc.WeekendAsync(b, date, default));
        Assert.False((await svc.VoteAsync(b, date, [1, 2, 3], default)).Saved);
        Assert.Empty(await svc.CalendarAsync(a, date, date, default));
        Assert.False((await Shop(h).PublishAsync(new() { Gift = true, Title = CoupleCoupon.All[0].Title }, a)).Success);
    }
}
