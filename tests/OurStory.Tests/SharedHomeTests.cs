// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Core.Models;
using OurStory.Core.Time;
using OurStory.Services.Moments;
using OurStory.Services.Settings;
using OurStory.Services.Storage;
using OurStory.Web.Infrastructure;
using Xunit;

namespace OurStory.Tests;

public sealed class SharedHomeTests {
    [Theory]
    [InlineData(0, "今天", "/calendar", "看今天")]
    [InlineData(1, "明天", "/calendar?year=2027&month=1#day-1", "看明天")]
    [InlineData(2, "1 月 2 日", "/calendar?year=2027&month=1#day-2", "看日历")]
    [InlineData(-1, "12 月 30 日", "/calendar?year=2026&month=12#day-30", "看日历")]
    public void HomeReminderFollowsSiteDateAcrossNewYear(int offset, string title, string url, string linkText) {
        var today = new DateOnly(2026, 12, 31);
        var heading = Web.Pages.IndexModel.ReminderHeading.ForDate(today.AddDays(offset), today);
        Assert.Equal(title, heading.Title);
        Assert.Equal(url, heading.Url);
        Assert.Equal(linkText, heading.LinkText);
    }

    [Fact]
    public async Task UpgradePreservesDiaryCommentAndExistingStart() {
        await using var harness = SqliteHarness.Create(createSchema: false);
        var db = harness.Db;
        await db.Database.MigrateAsync("20261229152703_DefaultUploadAlbum");
        var (boy, girl) = await harness.SeedCoupleAsync();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var settings = new SettingsService(db, cache);
        await settings.SetRawAsync(SettingKeys.LoveStartedAt, "2021-05-04 20:10:00");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO moments (Id,Title,Slug,Content,ContentHtml,IsTrip,MomentDate,Status,AllowComment,
                ViewCount,AuthorId,CreatedAt,UpdatedAt)
                VALUES (99,'试婚纱','shoes','走得更远','走得更远',0,1,1,1,0,{girl},1,1);
            """);
        db.Comments.Add(new Comment { AuthorId = boy, MomentId = 99, Content = "那双鞋" });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await db.Database.MigrateAsync();
        var diary = await db.Moments.Include(m => m.Comments).SingleAsync();
        Assert.Null(diary.PairedMomentId);
        Assert.Equal(girl, diary.AuthorId);
        Assert.Equal("那双鞋", Assert.Single(diary.Comments).Content);
        Assert.Equal(new DateTime(2021, 5, 4, 20, 10, 0), (await settings.GetAsync()).LoveStartedAt);
        Assert.Null(await settings.GetRawAsync("home.new"));
        Assert.Empty(await db.Database.SqlQueryRaw<string>("SELECT [table] AS Value FROM pragma_foreign_key_check").ToListAsync());
    }

    [Fact]
    public async Task BlankStartIsDistinctFromLegacyAndSurvivesSettingsSave() {
        await using var harness = SqliteHarness.Create();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var settings = new SettingsService(harness.Db, cache);
        Assert.Equal(new DateTime(2024, 5, 20, 20, 0, 0), (await settings.GetAsync()).LoveStartedAt);
        await settings.SetRawAsync(SettingKeys.LoveStartedAt, "");
        await settings.SaveAsync(await settings.GetAsync());
        var start = (await settings.GetAsync()).LoveStartedAt;
        Assert.Equal(default, start);
        Assert.Equal(0, LoveTimeline.DayNumber(DateTime.Today, start));
        Assert.Equal(0, LoveTimeline.ElapsedDays(DateTime.Today, start));
    }

    [Fact]
    public async Task SchedulerOnlySendsAutomaticDueMailOnceWithNoPreview() {
        await using var harness = SqliteHarness.Create();
        var (boy, girl) = await harness.SeedCoupleAsync();
        var queue = TestDoubles.Notifications();
        var clock = TestDoubles.Clock();
        var db = harness.Db;
        var box = new Mailbox(db, clock, queue);
        LoveNote New(string text, int offset, bool auto) => new() {
            SenderId = girl, RecipientId = boy, Body = text, AutoSend = auto, OpenOn = clock.Today.AddDays(offset)
        };
        var auto = New("跳了两下", -2, true);
        db.AddRange(auto, New("亲手寄", 0, false), New("未来", 1, true));
        await db.SaveChangesAsync();
        Assert.Empty(await box.Shared(boy, girl).ToArrayAsync());
        Assert.Empty(await box.Sealed(boy).ToArrayAsync());
        Assert.Equal(3, await box.Sealed(girl).CountAsync());
        await box.DeliverDueAsync(default);
        await box.DeliverDueAsync(default);
        var delivered = await box.Shared(boy, girl).SingleAsync();
        Assert.Equal(auto.Id, delivered.Id);
        Assert.False(delivered.Seen);
        var notification = Assert.Single(queue.Sent);
        Assert.Equal(boy, notification.TargetUserId);
        Assert.DoesNotContain(auto.Body, notification.Message.ToString());
        db.Remove(auto); // 投递前打开的旧窗口不能撤掉已经寄出的信
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task InactivePartnerDoesNotReceiveAnOtherwiseDueNote() {
        await using var harness = SqliteHarness.Create();
        var (boy, girl) = await harness.SeedCoupleAsync();
        var db = harness.Db;
        (await db.Users.SingleAsync(u => u.Id == girl)).IsActive = false;
        db.Add(new LoveNote { SenderId = boy, RecipientId = girl, Body = "明信片", AutoSend = true, OpenOn = TestDoubles.Clock().Today });
        await db.SaveChangesAsync();
        var queue = TestDoubles.Notifications();
        var box = new Mailbox(db, TestDoubles.Clock(), queue);
        await box.DeliverDueAsync(default);
        Assert.Empty(queue.Sent);
        Assert.Null((await db.LoveNotes.AsNoTracking().SingleAsync()).SentAt);
    }

    [Fact]
    public async Task PublicAccessRequiresAnotherAccountAndUnchangedPreview() {
        await using var harness = SqliteHarness.Create();
        var (boy, girl) = await harness.SeedCoupleAsync();
        var db = harness.Db;
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var settings = new SettingsService(db, cache);
        var moments = new MomentService(db, settings, TestDoubles.Markdown(), TestDoubles.NoPoints(),
            TestDoubles.Notifications(), TestDoubles.Atmosphere(), TestDoubles.Clock());
        var box = new Mailbox(db, TestDoubles.Clock(), TestDoubles.Notifications());
        var temp = Directory.CreateTempSubdirectory();
        try {
            var visitors = new VisitorPreview(db, new StoragePaths(temp.FullName, temp.FullName, "/uploads"), settings, box, moments);
            var before = await visitors.InventoryAsync(default);
            await visitors.ApplyAsync(boy, false, before.Version, null, default);
            var first = await visitors.CurrentAsync(before.Version, default);
            Assert.NotNull(first);
            await visitors.ApplyAsync(boy, false, before.Version, first.Id, default);
            Assert.True(await SiteAccess.IsPrivateAsync(settings, default));
            await File.WriteAllTextAsync(Path.Combine(temp.FullName, "late.txt"), "changed");
            await visitors.ApplyAsync(girl, false, before.Version, first.Id, default);
            Assert.True(await SiteAccess.IsPrivateAsync(settings, default));
            var after = await visitors.InventoryAsync(default);
            Assert.Null(await visitors.CurrentAsync(after.Version, default));
            await visitors.ApplyAsync(girl, false, after.Version, null, default);
            var second = await visitors.CurrentAsync(after.Version, default);
            Assert.NotNull(second);
            await visitors.ApplyAsync(boy, false, after.Version, second.Id, default);
            Assert.False(await SiteAccess.IsPrivateAsync(settings, default));
            await visitors.ApplyAsync(girl, true, null, null, default);
            Assert.True(await SiteAccess.IsPrivateAsync(settings, default));
        } finally {
            temp.Delete(recursive: true);
        }
    }
}
