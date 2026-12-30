// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Web.Infrastructure;
using Xunit;

namespace OurStory.Tests;

public sealed class PactCareTests {
    private static async Task<(int Me, int Partner, int Id, int Revision, PactCare Care, NotificationQueueSpy Push)> SetupAsync(
        SqliteHarness harness, bool fun = true) {
        var db = harness.Db;
        var (me, partner) = await harness.SeedCoupleAsync();
        var pacts = new CouplePacts(db, new SettingsStub());
        var push = TestDoubles.Notifications();
        var clock = TestDoubles.Clock();
        var care = new PactCare(db, pacts, new Mailbox(db, clock, push), clock, push);
        var input = fun ? new PactInput("fun", "最后一颗糖", "给对方留着", "", "一起买两颗糖")
            : new PactInput("trust", "照片不能公开", "先征求我的意见");
        var id = (await pacts.ChangeAsync(me, 0, 0, "propose", input, null, default)).Id!.Value;
        Assert.Null(await care.FormAsync(partner, id, default));
        Assert.True((await pacts.ChangeAsync(partner, id, 1, "sign", null, null, default)).Saved);
        var revision = (await care.FormAsync(me, id, default))!.Revision.Id;
        return (me, partner, id, revision, care, push);
    }

    [Theory]
    [InlineData("hug", "抱抱你")]
    [InlineData("sorry", "对不起")]
    [InlineData("rest", "我需要冷静一下")]
    [InlineData("talk", "我们聊聊")]
    [InlineData("write", "等我回家")]
    public async Task RepliesArePrivateBoundToTheOriginalAndCanOnlyBeSentOnce(string action, string reply) {
        await using var h = SqliteHarness.Create();
        var (a, b, id, rev, care, push) = await SetupAsync(h, false);
        Assert.False((await care.StartAsync(a, id, rev, 0, true, null, default)).Saved);
        Assert.False((await care.StartAsync(a, id, 0, 0, false, null, default)).Saved);
        Assert.False((await care.StartAsync(a, id, rev, 0, false, new string('字', 501), default)).Saved);
        Assert.True((await care.StartAsync(a, id, rev, 0, false, "有点难过", default)).Saved);
        Assert.False((await care.StartAsync(a, id, rev, 0, false, "有点难过", default)).Saved);
        var sent = await h.Db.LoveNotes.AsNoTracking().SingleAsync();
        Assert.Equal(b, sent.RecipientId);
        Assert.Contains("照片不能公开", sent.Body);
        Assert.Contains("有点难过", sent.Body);
        Assert.Equal(0, await care.PendingAsync(a, default));
        Assert.Equal(1, await care.PendingAsync(b, default));
        var row = Assert.Single(await care.RowsAsync(b, default));
        Assert.Equal(sent.Id, row.LetterId);
        Assert.Null(row.Letter);
        Assert.False((await care.RespondAsync(b, row.Id, row.Version, action, "等我回家", default)).Saved);
        var box = new Mailbox(h.Db, TestDoubles.Clock(), push);
        Assert.True(await box.OpenAsync(b, a, sent.Id, default));
        Assert.True(await box.SetLaterAsync(b, a, sent.Id, sent.Version, true, default));
        h.Db.ChangeTracker.Clear();
        Assert.Equal(sent.Body, Assert.Single(await care.RowsAsync(b, default)).Letter);
        Assert.False((await care.RespondAsync(a, row.Id, row.Version, action, "等我回家", default)).Saved);
        Assert.True((await care.RespondAsync(b, row.Id, row.Version, action, "等我回家", default)).Saved);
        Assert.False((await care.RespondAsync(b, row.Id, row.Version, action, "等我回家", default)).Saved);
        Assert.Empty(await care.RowsAsync(a, default));
        Assert.True(await h.Db.LoveNotes.AnyAsync(n => n.Id == sent.Id && n.Seen && !n.ReplyLater));
        var note = await h.Db.LoveNotes.AsNoTracking().SingleAsync(n => n.ReplyTo == sent.Id);
        Assert.Equal(a, note.RecipientId);
        Assert.StartsWith(PactCare.LetterLead, note.Body);
        Assert.EndsWith(reply, note.Body);
        Assert.Equal(2, push.Sent.Count);
        Assert.All(push.Sent, n => {
            Assert.Equal("/letters", n.Message.Url);
            Assert.DoesNotContain("难过", n.Message.ToString());
            Assert.DoesNotContain("照片", n.Message.ToString());
            Assert.DoesNotContain(reply, n.Message.ToString());
        });
        Assert.False((await care.StartAsync(a, id, rev, 0, false, "重放", default)).Saved);
        var form = await care.FormAsync(a, id, default);
        Assert.True((await care.StartAsync(a, id, rev, form!.ReminderVersion, false, null, default)).Saved);
        var next = Assert.Single(await care.RowsAsync(b, default));
        Assert.True(await box.OpenAsync(b, a, next.LetterId!.Value, default));
        h.Db.ChangeTracker.Clear();
        Assert.True((await care.RespondAsync(b, next.Id, next.Version, "dismiss", null, default)).Saved);
        Assert.Equal(3, push.Sent.Count);
    }

    [Fact]
    public async Task OnlyPartnerCanAcceptOrWaiveAndNeitherChoiceTouchesPoints() {
        await using var h = SqliteHarness.Create();
        var (a, b, id, rev, care, push) = await SetupAsync(h);
        Assert.True((await care.StartAsync(a, id, rev, 0, true, null, default)).Saved);
        var row = Assert.Single(await care.RowsAsync(b, default, gifts: true));
        Assert.True(row.NeedsMe);
        Assert.Equal("一起买两颗糖", row.Treat);
        foreach (var action in new[] { "accept", "waive", "finish", "hug" })
            Assert.False((await care.RespondAsync(a, row.Id, row.Version, action, null, default)).Saved);
        Assert.False((await care.RespondAsync(b, row.Id, row.Version, "finish", null, default)).Saved);
        Assert.True((await care.RespondAsync(b, row.Id, row.Version, "accept", null, default)).Saved);
        Assert.False((await care.RespondAsync(b, row.Id, row.Version, "waive", null, default)).Saved);
        Assert.Equal(1, await care.PendingAsync(a, default));
        Assert.Equal(0, await care.PendingAsync(b, default));
        var accepted = Assert.Single(await care.RowsAsync(a, default));
        Assert.True(accepted.Accepted);
        Assert.True((await care.RespondAsync(a, accepted.Id, accepted.Version, "finish", null, default)).Saved);
        Assert.Empty(await care.RowsAsync(b, default));
        Assert.False((await care.StartAsync(a, id, rev, 0, true, null, default)).Saved);
        var form = await care.FormAsync(a, id, default);
        Assert.True((await care.StartAsync(a, id, rev, form!.GiftVersion, true, null, default)).Saved);
        var second = Assert.Single(await care.RowsAsync(b, default));
        Assert.True((await care.RespondAsync(b, second.Id, second.Version, "waive", null, default)).Saved);
        Assert.Empty(await care.RowsAsync(a, default));
        Assert.False(await h.Db.HeartPointEntries.AnyAsync());
        Assert.False(await h.Db.ShopItems.AnyAsync());
        Assert.False(await h.Db.LoveNotes.AnyAsync());
        Assert.All(push.Sent, n => {
            Assert.Equal(NotificationTopic.Shop, n.Topic);
            Assert.DoesNotContain("糖", n.Message.ToString());
        });
    }

    [Fact]
    public async Task OldFormsCanNeverSendAfterPauseRevisionOrMembershipChange() {
        await using var h = SqliteHarness.Create();
        var (a, b, id, rev, care, _) = await SetupAsync(h);
        var db = h.Db;
        var pacts = new CouplePacts(db, new SettingsStub());
        Assert.True((await care.StartAsync(a, id, rev, 0, true, null, default)).Saved);
        var item = Assert.Single(await care.RowsAsync(b, default));
        var user = await db.Users.SingleAsync(u => u.Id == b);
        user.IsActive = false;
        await db.SaveChangesAsync();
        Assert.Empty(await care.RowsAsync(a, default));
        Assert.Null(await care.FormAsync(b, id, default));
        Assert.False((await care.RespondAsync(b, item.Id, item.Version, "accept", null, default)).Saved);
        Assert.False((await care.StartAsync(a, id, rev, 0, false, null, default)).Saved);
        user.IsActive = true;
        await db.SaveChangesAsync();
        Assert.True((await pacts.ChangeAsync(b, id, 2, "revise", new PactInput("daily", "新标题", ""), null, default)).Saved);
        Assert.Single(await care.RowsAsync(a, default));
        Assert.True((await pacts.ChangeAsync(a, id, 3, "sign", null, null, default)).Saved);
        Assert.Empty(await care.RowsAsync(a, default));
        Assert.False((await care.RespondAsync(b, item.Id, item.Version, "accept", null, default)).Saved);
        Assert.False((await care.StartAsync(b, id, rev, 0, false, null, default)).Saved);
        var current = (await care.FormAsync(b, id, default))!.Revision.Id;
        Assert.True((await care.StartAsync(b, id, current, 0, false, "想和你聊聊", default)).Saved);
        Assert.True((await pacts.ChangeAsync(a, id, 4, "pause", null, null, default)).Saved);
        Assert.Empty(await care.RowsAsync(a, default));
        Assert.False((await care.StartAsync(a, id, current, 0, false, null, default)).Saved);
    }
}
