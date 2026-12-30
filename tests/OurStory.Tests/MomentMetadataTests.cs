// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Configuration;
using OurStory.Core.Entities;
using OurStory.Core.Text;
using OurStory.Core.Time;
using OurStory.Services.Moments;
using Xunit;

namespace OurStory.Tests;

public sealed class MomentMetadataTests {
    private static MomentService Service(SqliteHarness harness) {
        var config = new OurStoryConfiguration();
        config.Site.TimeZone = "Asia/Shanghai";
        return new(harness.Db, new SettingsStub(), TestDoubles.Markdown(), TestDoubles.NoPoints(),
            TestDoubles.Notifications(), TestDoubles.Atmosphere(), new SiteClock(new ActiveConfiguration(new ConfigurationStore("."), config)));
    }

    private static MomentViewer Member(int id) => new(true, new HashSet<int>(), id);

    [Fact]
    public void TagsPreserveOrderAndSpellingAndAreValidatedBeforeSaving() {
        Assert.Null(MomentMetadata.NormalizeTags(" #、,，＃  "));
        Assert.Equal("散步,Sunset,晚饭,🍊", MomentMetadata.NormalizeTags(" #散步，Sunset、晚饭　散步 ＃sunset,🍊\n"));
        Assert.Null(MomentMetadata.Validate("晴", "一 二 三 四 五 六 七 八 ＃七"));
        Assert.NotNull(MomentMetadata.Validate("晴", "一 二 三 四 五 六 七 八 九"));
        Assert.Null(MomentMetadata.Validate(null, new string('字', 15) + "🍊"));
        Assert.NotNull(MomentMetadata.Validate(null, new string('字', 16) + "🍊"));
        Assert.NotNull(MomentMetadata.Validate(null, new string(' ', 257)));
        Assert.NotNull(MomentMetadata.Validate("未知", null));
    }

    [Fact]
    public async Task UpgradePreservesExistingEntriesAndAllowsAddingAndClearingMetadata() {
        await using var h = SqliteHarness.Create(createSchema: false);
        await h.Db.Database.MigrateAsync("20261230012855_CoupleChecklist");
        var (a, b) = await h.SeedCoupleAsync();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO moments (Title,Slug,Content,ContentHtml,IsTrip,MomentDate,Status,AllowComment,
                ViewCount,AuthorId,CreatedAt,UpdatedAt)
                VALUES ('旧日记','before','原文','原文',0,1,1,1,0,{a},1,1);
            """);
        await h.Db.Database.MigrateAsync();
        var old = await h.Db.Moments.AsNoTracking().SingleAsync();
        Assert.Equal("原文", old.Content);
        Assert.Null(old.Weather);
        Assert.Null(old.Tags);
        var service = Service(h);
        var edit = new MomentEditModel {
            EditorId = a, Slug = old.Slug, Title = old.Title, Content = old.Content, Weather = " 阴 ", Tags = "约会 #看展，约会"
        };
        Assert.True(await service.UpdateAsync(old.Id, edit));
        var detail = await service.GetDetailAsync(old.Slug, Member(b));
        Assert.Equal("阴", detail!.Weather);
        Assert.Equal(["约会", "看展"], detail.Tags.ToArray());
        edit.Tags = "   ";
        edit.Weather = null;
        Assert.True(await service.UpdateAsync(old.Id, edit));
        var cleared = await h.Db.Moments.AsNoTracking().SingleAsync();
        Assert.Null(cleared.Tags);
        Assert.Null(cleared.Weather);
        edit.Weather = "无效天气";
        await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateAsync(old.Id, edit));
        Assert.Null((await h.Db.Moments.AsNoTracking().SingleAsync()).Weather);
    }

    [Fact]
    public async Task CalendarAndListShareFiltersAndCountLocalDatesAtBothEnds() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var service = Service(h);
        var viewer = Member(b);
        var first = new DateOnly(2025, 12, 31);
        var last = first.AddDays(1);
        var midnight = new DateTimeOffset(2025, 12, 30, 16, 0, 0, TimeSpan.Zero);
        Moment Entry(int author, string slug, DateTimeOffset time, MomentStatus status = MomentStatus.Published) =>
            new() { AuthorId = author, Title = slug, Slug = slug, MomentDate = time, Status = status, Tags = "冬天,旅行" };
        h.Db.Moments.AddRange(
            Entry(a, "before", midnight.AddMilliseconds(-1)), Entry(a, "first", midnight),
            Entry(b, "other", midnight.AddDays(1).AddMilliseconds(-1)),
            Entry(a, "draft", midnight, MomentStatus.Draft), Entry(a, "trash", midnight, MomentStatus.Trashed),
            Entry(a, "last", midnight.AddDays(2).AddMilliseconds(-1)), Entry(a, "next", midnight.AddDays(2)));
        await h.Db.SaveChangesAsync();
        var counts = await service.GetCalendarAsync(first, last, viewer);
        Assert.Equal(2, counts.Count);
        Assert.Equal(2, counts[first]);
        Assert.Equal(1, counts[last]);
        foreach (var day in new[] { first, last }) {
            var entries = await service.GetPageAsync(1, viewer, date: day);
            Assert.Equal(counts[day], entries.TotalCount);
            Assert.All(entries.Items, m => Assert.Equal(day, DateOnly.FromDateTime(m.MomentDate)));
        }
        Assert.Empty(await service.GetCalendarAsync(last, first, viewer));
        Assert.Empty(await service.GetCalendarAsync(first, last, Member(-1)));
        Assert.Empty(await service.GetCalendarAsync(first, last, viewer, tag: "旅"));
        Assert.Empty(await service.GetCalendarAsync(first, last, viewer, tag: "冬天,旅行"));
        Assert.Empty(await service.GetCalendarAsync(first, last, viewer, UserRole.Girl, 2026));
        var filtered = await service.GetCalendarAsync(first, last, viewer, UserRole.Boy, 2026, "last", "旅行");
        Assert.Equal(last, Assert.Single(filtered).Key);
        var page = await service.GetPageAsync(1, viewer, author: UserRole.Boy, year: 2026, search: "last", date: last, tag: "旅行");
        Assert.Equal("last", Assert.Single(page.Items).Slug);
    }

    [Fact]
    public async Task OnlyMembersCanSearchAndReadMetadataEvenWhenGuestUnlocksTheBody() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var service = Service(h);
        var day = new DateOnly(2026, 1, 2);
        var model = new MomentEditModel {
            Title = "相遇", Content = "那天", Slug = "meet", EditorId = a, MomentDate = day.ToDateTime(TimeOnly.MinValue),
            Mood = "放松", Location = "湖畔", Weather = "小雨", Tags = "旅行、#Sunset，旅行,%_,Été", Password = "locked"
        };
        var entry = await service.CreateAsync(model, a);
        Assert.Equal("旅行,Sunset,%_,Été", entry.Tags);
        var member = Member(b);
        foreach (var term in new[] { "放松", "湖畔", "小雨", "sunset", "Été" }) {
            var card = Assert.Single((await service.GetPageAsync(1, member, search: term)).Items);
            Assert.Equal("小雨", card.Weather);
            Assert.Equal(["旅行", "Sunset", "%_", "Été"], card.Tags.ToArray());
            Assert.Equal(1, (await service.GetCalendarAsync(day, day, member, search: term))[day]);
        }
        foreach (var tag in new[] { "旅行", "#sunset", "%_", "Été" })
            Assert.Single((await service.GetPageAsync(1, member, tag: tag)).Items);
        foreach (var tag in new[] { "行", "Sun", "%", "_", "旅行,Sunset" })
            Assert.Empty((await service.GetPageAsync(1, member, tag: tag)).Items);

        foreach (var guest in new[] { MomentViewer.Anonymous, new MomentViewer(false, new HashSet<int> { entry.Id }) }) {
            var card = Assert.Single(await service.GetLatestAsync(3, guest));
            Assert.Empty(card.Weather);
            Assert.Empty(card.Tags);
            var detail = await service.GetDetailAsync(entry.Slug, guest);
            Assert.Empty(detail!.Weather);
            Assert.Empty(detail.Tags);
            if (card.IsLocked) {
                Assert.Empty(card.Location);
                Assert.Empty(detail.Mood);
            }
            Assert.Empty((await service.GetPageAsync(1, guest, tag: "旅行")).Items);
            Assert.Empty((await service.GetPageAsync(1, guest, search: "小雨")).Items);
            Assert.Empty((await service.GetPageAsync(1, guest, date: day)).Items);
            Assert.Empty(await service.GetCalendarAsync(day, day, guest));
        }
        model.Password = null;
        Assert.True(await service.UpdateAsync(entry.Id, model));
        Assert.Empty(Assert.Single((await service.GetPageAsync(1, MomentViewer.Anonymous)).Items).Tags);
        Assert.Empty((await service.GetDetailAsync(entry.Slug, MomentViewer.Anonymous))!.Weather);

        // 旧关系失效后，公开正文仍可打开，双方专属信息不再通过首页、详情或检索返回。
        (await h.Db.CoupleRelationships.SingleAsync()).IsActive = false;
        await h.Db.SaveChangesAsync();
        Assert.Empty((await service.GetDetailAsync(entry.Slug, member))!.Tags);
        Assert.Empty(await service.GetLatestAsync(1, member));
        Assert.Empty((await service.GetPageAsync(1, member, tag: "旅行")).Items);
        Assert.Empty(await service.GetCalendarAsync(day, day, member));
        Assert.Equal("小雨", (await service.GetDetailAsync(entry.Slug, Member(a)))!.Weather);
    }
}
