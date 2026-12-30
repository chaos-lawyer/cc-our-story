// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using OurStory.Core;
using OurStory.Core.Configuration;
using OurStory.Core.Entities;
using OurStory.Core.Models;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Services.Cycles;
using OurStory.Services.Settings;
using OurStory.Web.Infrastructure;
using OurStory.Web.Synology;
using Xunit;

namespace OurStory.Tests;

public sealed class CalendarPersonalTests {
    private static SiteClock Shanghai() {
        var config = new OurStoryConfiguration();
        config.Site.TimeZone = "Asia/Shanghai";
        return new SiteClock(new ActiveConfiguration(new ConfigurationStore("."), config));
    }

    private static CoupleDays Days(OurStoryDbContext db, SiteClock clock, ICycleService? cycles = null) =>
        new(db, clock, new MemoryBook(db, clock, null!, new SynologyOptions(null)), cycles);

    private static DateOnly Month(DateOnly date) => new(date.Year, date.Month, 1);

    [Fact]
    public async Task 公约按共同签署日生效且只为首次签署过周年() {
        await using var h = SqliteHarness.Create();
        var (boy, girl) = await h.SeedCoupleAsync();
        var days = Days(h.Db, Shanghai());
        var first = new DateTimeOffset(2024, 2, 28, 16, 0, 0, TimeSpan.Zero);
        var pact = new LovePact {
            BoyId = boy, GirlId = girl, RelationshipId = (await h.Db.CoupleRelationships.SingleAsync()).Id,
            Revisions = {
                new() { Number = 1, Title = "互相倾听", CoSignedAt = first },
                new() { Number = 2, Title = "先听完再说", CoSignedAt = first.AddDays(1) },
                new() { Number = 3, Title = "尚未签署", SignedAt = first }
            }
        };
        h.Db.Add(pact);
        await h.Db.SaveChangesAsync();

        var signed = Assert.Single(await days.CalendarAsync(boy, new(2024, 2, 1), default), e => e.Kind == "公约");
        Assert.Equal(new(2024, 2, 29), signed.Date);
        Assert.Equal("互相倾听", signed.Title);
        Assert.Equal("memory", signed.Group);
        var anniversary = Assert.Single(await days.CalendarAsync(girl, new(2025, 2, 1), default), e => e.Kind == "公约周年");
        Assert.Equal(new(2025, 2, 28), anniversary.Date);
        Assert.Equal("important", anniversary.Group);
        Assert.DoesNotContain(await days.CalendarAsync(girl, new(2025, 3, 1), default), e => e.Kind == "公约周年");
        var leap = Assert.Single(await days.CalendarAsync(girl, new(2028, 2, 1), default), e => e.Kind == "公约周年");
        Assert.Equal(new(2028, 2, 29), leap.Date);
    }

    [Fact]
    public async Task 待寄仅本人可见且投递后只在收信人当地日期显示通用信封() {
        await using var h = SqliteHarness.Create();
        var (boy, girl) = await h.SeedCoupleAsync();
        var days = Days(h.Db, Shanghai());
        var note = new LoveNote {
            SenderId = boy, RecipientId = girl, Body = "这是一份惊喜", OpenOn = new(2024, 12, 31), AutoSend = true
        };
        h.Db.Add(note);
        await h.Db.SaveChangesAsync();
        var dec = Month(note.OpenOn);
        var pending = Assert.Single(await days.CalendarAsync(boy, dec, default), e => e.Kind == "待寄信");
        Assert.True(pending.Private);
        Assert.Equal($"/letters#sealed-{note.Id}", pending.Url);
        Assert.DoesNotContain(note.Body, pending.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(await days.CalendarAsync(girl, dec, default), e => e.Kind is "收信" or "待寄信");

        note.SentAt = new DateTimeOffset(2024, 12, 31, 16, 0, 0, TimeSpan.Zero);
        await h.Db.SaveChangesAsync();
        Assert.DoesNotContain(await days.CalendarAsync(boy, dec, default), e => e.Kind == "待寄信");
        Assert.DoesNotContain(await days.CalendarAsync(girl, dec, default), e => e.Kind == "收信");
        var jan = dec.AddMonths(1);
        var envelope = Assert.Single(await days.CalendarAsync(girl, jan, default), e => e.Kind == "收信");
        Assert.Equal(jan, envelope.Date);
        Assert.Equal($"/letters?focus={note.Id}#note-{note.Id}", envelope.Url);
        Assert.DoesNotContain(note.Body, envelope.ToString(), StringComparison.Ordinal);
        Assert.False((await h.Db.LoveNotes.AsNoTracking().SingleAsync()).Seen);
        Assert.DoesNotContain(await days.CalendarAsync(boy, jan, default), e => e.Kind == "收信");
    }

    [Fact]
    public async Task 指定话题不提前启封且单方作答不流露答题进度() {
        await using var h = SqliteHarness.Create();
        var (boy, girl) = await h.SeedCoupleAsync();
        var clock = Shanghai();
        var days = Days(h.Db, clock);
        var today = clock.Today;
        var question = new AffinityQuestion { CreatedByUserId = boy, Text = "保密题目", OpenOn = today.AddDays(1) };
        h.Db.Add(question);
        await h.Db.SaveChangesAsync();
        var next = Month(today.AddDays(1));
        var planned = Assert.Single(await days.CalendarAsync(boy, next, default), e => e.Kind == "话题");
        Assert.True(planned.Private);
        Assert.DoesNotContain(question.Text, planned.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(await days.CalendarAsync(girl, next, default), e => e.Kind == "话题");
        Assert.Empty(await h.Db.AffinityDailyQuestions.ToListAsync());

        question.OpenOn = today;
        await h.Db.SaveChangesAsync();
        var initial = Assert.Single(await days.CalendarAsync(girl, Month(today), default), e => e.Kind == "话题");
        Assert.Equal($"/affinity?talk={question.Id}", initial.Url);
        var noon = clock.ToUtc(today.ToDateTime(new TimeOnly(12, 0)));
        var daily = new AffinityDailyQuestion { Day = today.ToString("yyyy-MM-dd"), IsInvitation = true, Question = question };
        daily.Answers.Add(new() { UserId = boy, Role = UserRole.Boy, TextAnswer = "保密答案", AnsweredAt = noon });
        h.Db.Add(daily);
        await h.Db.SaveChangesAsync();
        var waiting = await days.CalendarAsync(girl, Month(today), default);
        Assert.Equal(initial, Assert.Single(waiting, e => e.Kind == "话题"));
        Assert.DoesNotContain(waiting, e => e.Kind == "问答");

        daily.Answers.Add(new() { UserId = girl, Role = UserRole.Girl, TextAnswer = "另一个答案", AnsweredAt = noon.AddHours(1) });
        await h.Db.SaveChangesAsync();
        var reveal = Assert.Single(await days.CalendarAsync(boy, Month(today), default), e => e.Kind is "话题" or "问答");
        Assert.Equal("问答", reveal.Kind);
        Assert.Equal($"/affinity?page=1#affinity-history-{daily.Id}", reveal.Url);
        Assert.DoesNotContain("保密答案", reveal.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("另一个答案", reveal.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task 跨月作答记在揭晓日且足迹页码按出题顺序定位() {
        await using var h = SqliteHarness.Create();
        var (boy, girl) = await h.SeedCoupleAsync();
        var days = Days(h.Db, Shanghai());
        var first = new DateTimeOffset(2024, 1, 31, 15, 59, 0, TimeSpan.Zero);
        for (var i = 0; i <= PageNumbers.AffinityHistoryPageSize; i++) {
            h.Db.Add(new AffinityDailyQuestion {
                Day = first.AddDays(i).ToString("yyyy-MM-dd"),
                Answers = {
                    new() { UserId = boy, Role = UserRole.Boy, AnsweredAt = first.AddDays(i), TextAnswer = "保密" },
                    new() { UserId = girl, Role = UserRole.Girl, AnsweredAt = first.AddDays(i).AddMinutes(1), TextAnswer = "保密" }
                }
            });
        }
        await h.Db.SaveChangesAsync();
        Assert.DoesNotContain(await days.CalendarAsync(girl, new(2024, 1, 1), default), e => e.Kind == "问答");
        var feb = new DateOnly(2024, 2, 1);
        var revealed = Assert.Single(await days.CalendarAsync(girl, feb, default), e => e.Date == feb && e.Kind == "问答");
        Assert.StartsWith("/affinity?page=2#", revealed.Url, StringComparison.Ordinal);
        Assert.DoesNotContain("保密", revealed.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task 花信自动显示但仅分享照顾不暴露日期和私密预测() {
        await using var h = SqliteHarness.Create();
        var (boy, girl) = await h.SeedCoupleAsync();
        var clock = Shanghai();
        var options = new CycleAnalysisOptions();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var settings = new SettingsService(h.Db, cache);
        var cycles = new CycleService(h.Db, clock, settings, new RuleBasedCycleAnalysisService(options),
            new CycleInsightStub(), options, new CycleWriteCoordinator(), TestDoubles.Notifications());
        var days = Days(h.Db, clock, cycles);
        var today = clock.Today;
        for (var i = 3; i >= 0; i--) {
            var start = today.AddDays(-5 - 28 * i);
            Assert.True((await cycles.CreateAsync(girl, new(start, start.AddDays(4), "私密备注",
                Guid.NewGuid().ToString(), Visibility: CycleVisibility.Private))).IsSuccess);
        }
        Assert.True((await cycles.SaveDayAsync(girl, new(today, CycleFlow.Heavy, CycleMood.Low, 2, CycleSymptom.Cramps,
            "私密详情", false, CycleIntimacyProtection.Unset, CycleIntimacyOutcome.Unset,
            Visibility: CycleVisibility.RequestOnly, CareRequest: "私密请求"))).IsSuccess);
        static bool Flower(CoupleEvent e) => e.Group == "cycle";
        Assert.Empty(await cycles.GetCalendarMarksAsync(-1, today, today));
        var mine = await days.CalendarAsync(girl, Month(today), default);
        var care = Assert.Single(mine, e => e.Kind == "照顾");
        Assert.True(care.Private);
        Assert.DoesNotContain("私密", care.ToString(), StringComparison.Ordinal);
        var startDay = today.AddDays(-5);
        Assert.Contains(await days.CalendarAsync(girl, Month(startDay), default),
            e => e.Date == startDay && e.Kind == "花信" && e.Private);
        var next = (await cycles.GetDashboardAsync(girl, 1, 10, today.Year, today.Month)).Statistics.NextPrediction!.ExpectedStart;
        Assert.Contains(await days.CalendarAsync(girl, Month(next), default),
            e => e.Date == next && e.Kind == "花信预测" && e.Private);
        foreach (var day in new[] { today, startDay, next })
            Assert.DoesNotContain(await days.CalendarAsync(boy, Month(day), default), Flower);

        // 不在经期的共享补充也只有一个日期标记，撤回后两边都消失。
        var shared = Month(today).AddMonths(-4).AddDays(-1);
        Assert.True((await cycles.SaveDayAsync(girl, new(shared, CycleFlow.Unset, CycleMood.Low, 0, CycleSymptom.None,
            "共享备注", false, CycleIntimacyProtection.Unset, CycleIntimacyOutcome.Unset,
            Visibility: CycleVisibility.Shared))).IsSuccess);
        foreach (var viewer in new[] { boy, girl }) {
            var visible = Assert.Single(await days.RangeAsync(viewer, shared, shared, default), Flower);
            Assert.Equal(shared, visible.Date);
            Assert.False(visible.Private);
            Assert.DoesNotContain("共享备注", visible.ToString(), StringComparison.Ordinal);
        }
        var log = await h.Db.CycleDailyLogs.SingleAsync(x => x.Date == shared);
        Assert.True((await cycles.WithdrawAsync(girl, true, log.Id, log.Revision)).IsSuccess);
        foreach (var viewer in new[] { boy, girl })
            Assert.DoesNotContain(await days.RangeAsync(viewer, shared, shared, default), Flower);
    }

    [Fact]
    public async Task 共享的花信起止和预测自动进入双方日历且不含备注() {
        await using var h = SqliteHarness.Create();
        var (boy, girl) = await h.SeedCoupleAsync();
        var clock = Shanghai();
        var options = new CycleAnalysisOptions();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var settings = new SettingsService(h.Db, cache);
        var cycles = new CycleService(h.Db, clock, settings, new RuleBasedCycleAnalysisService(options),
            new CycleInsightStub(), options, new CycleWriteCoordinator(), TestDoubles.Notifications());
        var days = Days(h.Db, clock, cycles);
        var today = clock.Today;
        var start = today.AddDays(-5);
        for (var i = 3; i >= 0; i--) {
            var date = start.AddDays(-28 * i);
            Assert.True((await cycles.CreateAsync(girl, new(date, date.AddDays(4), "不进日历的备注",
                Guid.NewGuid().ToString(), Visibility: CycleVisibility.Shared))).IsSuccess);
        }
        var expected = (await cycles.GetDashboardAsync(girl, 1, 10, today.Year, today.Month)).Statistics.NextPrediction!.ExpectedStart;
        foreach (var viewer in new[] { boy, girl }) {
            var events = (await days.RangeAsync(viewer, start, expected, default)).Where(e => e.Matches("cycle")).ToArray();
            Assert.Equal(6, events.Length);
            Assert.All(events, item => {
                Assert.False(item.Matches("personal"));
                Assert.DoesNotContain("不进日历的备注", item.ToString(), StringComparison.Ordinal);
            });
            Assert.Contains(events, e => e.Date == start && e.Title == "花信开始");
            Assert.Contains(events, e => e.Date == start.AddDays(4) && e.Title == "花信结束");
            Assert.Contains(events, e => e.Date == expected && e.Kind == "花信预测" && !e.Completed);
        }
    }
}
