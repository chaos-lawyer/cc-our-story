// Copyright (c) 2026 Keeleycenc.
// Licensed under the MIT License.

using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Core.Models;
using OurStory.Services.Cycles;
using OurStory.Web.Infrastructure;
using Xunit;

namespace OurStory.Tests;

public sealed class CyclePrivacyTests {
    private static readonly DateOnly Today = TestDoubles.Clock().Today;

    [Fact]
    public async Task 主动开启首页状态后预测仍只在花信页展示() {
        await using var harness = SqliteHarness.Create();
        var (_, girl) = await harness.SeedCoupleAsync();
        var service = Service(harness);
        for (var i = 3; i >= 0; i--) {
            var start = Today.AddDays(-5 - 28 * i);
            Assert.True((await service.CreateAsync(girl, Record(start, start.AddDays(4), CycleVisibility.Private))).IsSuccess);
        }
        Assert.True((await service.SetHomeAsync(girl, true)).IsSuccess);
        Assert.NotNull((await Dashboard(service, girl)).Statistics.NextPrediction);
        Assert.Equal("查看花信记录", await service.GetHomeStatusAsync(girl));
    }

    [Fact]
    public async Task 私密日期和补充不会进入对方任何投影或通知且首页需分别开启() {
        await using var harness = SqliteHarness.Create();
        var (boy, girl) = await harness.SeedCoupleAsync();
        var queue = TestDoubles.Notifications();
        var service = Service(harness, queue: queue);

        var start = Today.AddDays(-9);
        Assert.True((await service.CreateAsync(girl, Record(start, null, CycleVisibility.Private))).IsSuccess);
        Assert.True((await service.SaveDayAsync(girl, Day(CycleVisibility.Private))).IsSuccess);
        Assert.Empty(queue.Sent);
        Assert.Empty(await service.GetDueRemindersAsync(boy));
        Assert.Empty(await service.GetDueRemindersAsync(girl));
        var partner = await Dashboard(service, boy);
        Assert.Empty(partner.Requests);
        Assert.Empty(partner.History.Items);
        Assert.Equal(0, partner.Statistics.TotalRecords);
        Assert.False(partner.Current.IsActive);
        Assert.All(partner.Calendar.Days, day => {
            Assert.Null(day.Record);
            Assert.Empty(day.Logs);
        });
        var mine = await Dashboard(service, girl);
        Assert.Equal(10, mine.Current.ActiveDay);
        Assert.Single(mine.History.Items);
        Assert.Equal(1, mine.History.Items[0].LogCount);
        Assert.True(Assert.Single(mine.Calendar.Days.SelectMany(item => item.Logs)).Mine);
        Assert.Equal("点击查看", await service.GetHomeStatusAsync(girl));
        Assert.True((await service.SetHomeAsync(girl, true)).IsSuccess);
        Assert.Contains("10 天", await service.GetHomeStatusAsync(girl), StringComparison.Ordinal);
        Assert.Equal("点击查看", await service.GetHomeStatusAsync(boy));
        Assert.True((await service.SetHomeAsync(boy, true)).IsSuccess);
        Assert.DoesNotContain("10 天", await service.GetHomeStatusAsync(boy), StringComparison.Ordinal);
        Assert.True((await service.SetHomeAsync(girl, false)).IsSuccess);
        Assert.Equal("点击查看", await service.GetHomeStatusAsync(girl));

        // 另一方不能结束这条记录，也不会因为它存在而无法独立开始。
        Assert.Equal(CycleWriteStatus.Conflict, (await service.EndAsync(boy)).Status);
        Assert.True((await service.CreateAsync(boy, Record(Today, null, CycleVisibility.Shared))).IsSuccess);
        Assert.True((await service.EndAsync(girl, mine.Current.ActiveRecordId, mine.Current.Revision)).IsSuccess);
        Assert.Single(queue.Sent);
        Assert.True((await Dashboard(service, boy)).Current.IsActive);
    }

    [Fact]
    public async Task 只分享照顾无需附带日期详情且只有另一人能回应无需新建身体记录() {
        await using var harness = SqliteHarness.Create();
        var (boy, girl) = await harness.SeedCoupleAsync();
        var queue = TestDoubles.Notifications();
        var service = Service(harness, queue: queue);
        var submission = Day(CycleVisibility.RequestOnly);
        Assert.Equal(CycleWriteStatus.Invalid, (await service.SaveDayAsync(girl, submission with { CareRequest = " " })).Status);
        Assert.True((await service.SaveDayAsync(girl, submission)).IsSuccess);
        var care = Assert.Single((await Dashboard(service, boy)).Requests);
        Assert.False(care.Mine);
        Assert.Equal(submission.CareRequest, care.Request);
        var payload = CycleCalendarPayload.From(await service.GetCalendarAsync(boy, Today.Year, Today.Month));
        Assert.Empty(payload.Days.SelectMany(day => day.Logs));
        Assert.Equal("打开小窝查看。", Assert.Single(queue.Sent).Message.Body);

        var edit = submission with { EditId = care.Id, Revision = care.Revision };
        Assert.Equal(CycleWriteStatus.Forbidden, (await service.SaveDayAsync(boy, edit)).Status);
        Assert.Equal(CycleWriteStatus.Forbidden, (await service.WithdrawAsync(boy, true, care.Id, care.Revision)).Status);
        Assert.Equal(CycleWriteStatus.Forbidden, (await service.ReplyAsync(girl, care.Id, care.Revision, false, "我在")).Status);
        foreach (var invalid in new[] { null, "   ", new string('字', 121) }) {
            Assert.Equal(CycleWriteStatus.Invalid, (await service.ReplyAsync(boy, care.Id, care.Revision, false, invalid)).Status);
        }
        Assert.True((await service.ReplyAsync(boy, care.Id, care.Revision, false, "好，今晚我来")).IsSuccess);
        Assert.Equal(CycleWriteStatus.Conflict, (await service.ReplyAsync(boy, care.Id, care.Revision, false, "我在")).Status);
        Assert.Equal(1, await harness.Db.CycleDailyLogs.CountAsync());
        var answered = Assert.Single((await Dashboard(service, girl)).Requests);
        Assert.Equal("好，今晚我来", answered.Reply);
        Assert.True((await service.ReplyAsync(boy, answered.Id, answered.Revision, true, null)).IsSuccess);
        Assert.Equal(CycleWriteStatus.Conflict, (await service.SaveDayAsync(girl, edit)).Status);
        var updated = Assert.Single((await Dashboard(service, girl)).Requests);
        Assert.Empty(updated.Reply);
        Assert.Equal(2, queue.Sent.Count);
        Assert.True((await service.ReplyAsync(boy, updated.Id, updated.Revision, false, " 帮你热好牛奶了 ")).IsSuccess);
        updated = Assert.Single((await Dashboard(service, girl)).Requests);
        Assert.Equal("帮你热好牛奶了", updated.Reply);
        Assert.Equal(3, queue.Sent.Count);
        Assert.All(queue.Sent, item => {
            Assert.Equal("打开小窝查看。", item.Message.Body);
            Assert.DoesNotContain("牛奶", item.Message.ToString());
        });

        Assert.True((await service.SaveDayAsync(girl, edit with {
            Visibility = CycleVisibility.Shared, Revision = updated.Revision, Note = "主动分享的备注"
        })).IsSuccess);
        var visible = Assert.Single((await Dashboard(service, boy)).Calendar.Days.SelectMany(item => item.Logs));
        Assert.False(visible.Mine);
        Assert.Equal("主动分享的备注", visible.Note);
        Assert.True((await service.WithdrawAsync(girl, true, visible.Id, visible.Revision)).IsSuccess);
        Assert.Empty((await Dashboard(service, boy)).Requests);
        Assert.Empty((await Dashboard(service, girl)).Calendar.Days.SelectMany(item => item.Logs));
    }

    [Fact]
    public async Task 只有原记录人能更正或撤回日期且不会连带删除每日补充() {
        await using var harness = SqliteHarness.Create();
        var (boy, girl) = await harness.SeedCoupleAsync();
        var service = Service(harness);
        var shared = Record(Today.AddDays(-3), Today, CycleVisibility.Shared);
        Assert.True((await service.CreateAsync(girl, shared)).IsSuccess);
        Assert.True((await service.SaveDayAsync(boy, Day(CycleVisibility.Shared))).IsSuccess);
        var item = Assert.Single((await Dashboard(service, boy)).History.Items);
        var edit = shared with { EditId = item.Id, Revision = item.Revision, Visibility = CycleVisibility.Private, Note = "修订后" };
        Assert.Equal(CycleWriteStatus.Forbidden, (await service.CreateAsync(boy, edit)).Status);
        Assert.Equal(CycleWriteStatus.Forbidden, (await service.WithdrawAsync(boy, false, item.Id, item.Revision)).Status);
        Assert.True((await service.CreateAsync(girl, edit)).IsSuccess);
        Assert.Empty((await Dashboard(service, boy)).History.Items);
        Assert.Equal(CycleWriteStatus.Conflict, (await service.WithdrawAsync(girl, false, item.Id, item.Revision)).Status);
        var updated = Assert.Single((await Dashboard(service, girl)).History.Items);
        Assert.Equal("修订后", updated.Note);
        Assert.True((await service.WithdrawAsync(girl, false, item.Id, updated.Revision)).IsSuccess);
        Assert.Empty((await Dashboard(service, girl)).History.Items);
        Assert.Single((await Dashboard(service, girl)).Calendar.Days.SelectMany(day => day.Logs));
    }

    [Fact]
    public async Task 仅双人同意后可发共享上下文且撤回换服务后停止() {
        await using var harness = SqliteHarness.Create();
        var (boy, girl) = await harness.SeedCoupleAsync();
        var model = new CycleInsightStub("共享小结");
        var service = Service(harness, model);
        var scope = model.ConsentScope;
        Assert.True((await service.CreateAsync(girl, Record(Today.AddDays(-34), Today.AddDays(-30), CycleVisibility.Private))).IsSuccess);
        Assert.True((await service.CreateAsync(girl, Record(Today.AddDays(-3), Today, CycleVisibility.Shared))).IsSuccess);
        Assert.True((await service.SaveDayAsync(girl, Day(CycleVisibility.Private))).IsSuccess);
        Assert.True((await service.SaveDayAsync(girl, Day(CycleVisibility.RequestOnly))).IsSuccess);
        Assert.True((await service.SaveDayAsync(girl, Day(CycleVisibility.Shared) with { Note = "共享的心情" })).IsSuccess);

        Assert.True((await service.SaveDayAsync(girl, new CycleDaySubmission(Today.AddDays(-2),
            CycleFlow.Unset, CycleMood.Unset, 0, CycleSymptom.None, "", IsIntimate: true,
            Visibility: CycleVisibility.Shared, CareRequest: "只说照顾"))).IsSuccess);

        Assert.Equal(0, await service.RefreshSummariesAsync(5));
        Assert.Equal(CycleWriteStatus.Forbidden, (await service.SetConsentAsync(9999, scope, true)).Status);
        Assert.True((await service.SetConsentAsync(boy, scope, true)).IsSuccess);
        Assert.True((await service.SetConsentAsync(boy, scope, true)).IsSuccess);
        Assert.False((await service.GetConsentAsync(girl)).Mine);
        Assert.True((await service.GetConsentAsync(girl)).Partner);
        Assert.Equal(0, await service.RefreshSummariesAsync(5));
        Assert.Empty(model.Contexts);
        Assert.True((await service.SetConsentAsync(girl, scope, true)).IsSuccess);
        Assert.Equal(1, await service.RefreshSummariesAsync(5));
        var context = Assert.Single(model.Contexts);
        Assert.Empty(context.History);
        Assert.Equal(1, context.Ordinal);
        Assert.Equal("共享的心情", Assert.Single(context.Days).Note);
        Assert.DoesNotContain("碗", CycleNarrative.Input(context), StringComparison.Ordinal);
        var projected = Assert.Single((await Dashboard(service, boy)).History.Items);
        Assert.True(projected.Summary.FromModel);
        Assert.Equal(2, projected.LogCount);

        model.ConsentScope = "another-model";
        Assert.False((await service.GetConsentAsync(girl)).Partner);
        Assert.Equal(CycleWriteStatus.Conflict, (await service.SetConsentAsync(boy, scope, true)).Status);
        Assert.False(Assert.Single((await Dashboard(service, boy)).History.Items).Summary.FromModel);
        Assert.Equal(0, await service.RefreshSummariesAsync(5));
        Assert.True((await service.SetConsentAsync(girl, model.ConsentScope, true)).IsSuccess);
        Assert.True((await service.SetConsentAsync(boy, model.ConsentScope, true)).IsSuccess);
        Assert.Equal(1, await service.RefreshSummariesAsync(5));
        Assert.True((await service.SetConsentAsync(girl, model.ConsentScope, false)).IsSuccess);
        Assert.Equal(0, await service.RefreshSummariesAsync(5));
        Assert.Equal(2, model.Calls);
        Assert.False(await harness.Db.CycleRecords.AnyAsync(record => record.Summary != ""));
    }

    private static Task<CycleDashboard> Dashboard(CycleService service, int user) =>
        service.GetDashboardAsync(user, 1, 10, Today.Year, Today.Month);

    private static CycleRecordSubmission Record(DateOnly start, DateOnly? end, CycleVisibility visibility) =>
        new(start, end, "日期备注", Guid.NewGuid().ToString(), Visibility: visibility);

    private static CycleDaySubmission Day(CycleVisibility visibility) =>
        new(Today, CycleFlow.Heavy, CycleMood.Low, 2, CycleSymptom.Cramps, "隐私备注", true, CycleIntimacyProtection.Condom,
            CycleIntimacyOutcome.External, Visibility: visibility, CareRequest: "碗交给你好吗");

    private static CycleService Service(SqliteHarness harness, CycleInsightStub? model = null, NotificationQueueSpy? queue = null) {
        var options = new CycleAnalysisOptions();
        return new CycleService(harness.Db, TestDoubles.Clock(), new SettingsStub(), new RuleBasedCycleAnalysisService(options),
            model ?? new CycleInsightStub(), options, new CycleWriteCoordinator(), queue ?? TestDoubles.Notifications());
    }
}
