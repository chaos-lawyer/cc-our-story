// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Entities;
using OurStory.Core.Time;
using OurStory.Web.Infrastructure;
using Xunit;

namespace OurStory.Tests;

public sealed class MailboxTests {
    [Fact]
    public async Task OnlyRecipientCanOpenAndMarkOneDeliveredNote() {
        await using var h = SqliteHarness.Create();
        var (boy, girl) = await h.SeedCoupleAsync();
        var clock = TestDoubles.Clock();
        var queue = TestDoubles.Notifications();
        var box = new Mailbox(h.Db, clock, queue);
        var sent = new LoveNote { SenderId = boy, RecipientId = girl, OpenOn = clock.Today, SentAt = SiteClock.UtcNow };
        var second = new LoveNote { SenderId = boy, RecipientId = girl, OpenOn = clock.Today, SentAt = sent.SentAt };
        var draft = new LoveNote { SenderId = boy, RecipientId = girl, OpenOn = clock.Today };
        h.Db.AddRange(sent, second, draft);
        await h.Db.SaveChangesAsync();
        Assert.False(await box.OpenAsync(boy, girl, sent.Id, default));
        Assert.False(await box.OpenAsync(girl, boy, draft.Id, default));
        Assert.False(await box.SetLaterAsync(girl, boy, sent.Id, sent.Version, true, default));
        Assert.True(await box.OpenAsync(girl, boy, sent.Id, default));
        Assert.True(await box.OpenAsync(girl, boy, sent.Id, default));
        Assert.False(await box.SetLaterAsync(boy, girl, sent.Id, sent.Version, true, default));
        Assert.True(await box.SetLaterAsync(girl, boy, sent.Id, sent.Version, true, default));
        Assert.False(await box.SetLaterAsync(girl, boy, sent.Id, sent.Version, false, default));
        var opened = await box.Received(girl, boy).SingleAsync(n => n.Seen);
        Assert.Equal(sent.Id, opened.Id);
        Assert.True(opened.ReplyLater);
        Assert.Equal(second.Id, (await box.Received(girl, boy).SingleAsync(n => !n.Seen)).Id);
        Assert.False(await h.Db.LoveNotes.AnyAsync(n => n.Id == draft.Id && (n.Seen || n.ReplyLater)));
        Assert.True(await box.SetLaterAsync(girl, boy, sent.Id, opened.Version, false, default));
        Assert.False(await h.Db.LoveNotes.AnyAsync(n => n.ReplyLater));
        Assert.Empty(queue.Sent);
    }

    [Fact]
    public async Task ScheduledReplyClearsOnlyItsOwnReminderOnDelivery() {
        await using var h = SqliteHarness.Create();
        var (boy, girl) = await h.SeedCoupleAsync();
        var clock = TestDoubles.Clock();
        var queue = TestDoubles.Notifications();
        var box = new Mailbox(h.Db, clock, queue);
        LoveNote Later() => new() {
            SenderId = boy, RecipientId = girl, Seen = true, ReplyLater = true, OpenOn = clock.Today, SentAt = SiteClock.UtcNow
        };
        var first = Later();
        var second = Later();
        h.Db.AddRange(first, second);
        await h.Db.SaveChangesAsync();
        var reply = new LoveNote {
            SenderId = girl, RecipientId = boy, ReplyTo = first.Id, Body = "海边的晚霞",
            OpenOn = clock.Today.AddDays(1), AutoSend = true
        };
        h.Db.Add(reply);
        await h.Db.SaveChangesAsync();
        await box.DeliverDueAsync(default);
        Assert.Empty(queue.Sent);
        Assert.Equal(2, await box.Received(girl, boy).CountAsync(n => n.ReplyLater));
        reply.OpenOn = clock.Today;
        await h.Db.SaveChangesAsync();
        await box.DeliverDueAsync(default);
        await box.DeliverDueAsync(default);
        Assert.Equal(second.Id, (await box.Received(girl, boy).SingleAsync(n => n.ReplyLater)).Id);
        Assert.False(await box.SetLaterAsync(girl, boy, first.Id, first.Version, true, default));
        Assert.False((await box.Received(boy, girl).SingleAsync()).Seen);
        Assert.DoesNotContain(reply.Body, Assert.Single(queue.Sent).Message.ToString());
    }
}
