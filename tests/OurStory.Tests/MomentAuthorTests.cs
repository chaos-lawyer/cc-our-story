// Licensed under the MIT License.
using Microsoft.Extensions.Caching.Memory;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Core.Models;
using OurStory.Services.Moments;
using OurStory.Services.Settings;
using Xunit;

namespace OurStory.Tests;

public sealed class MomentAuthorTests {
    private static MomentService Service(SqliteHarness harness, ISettingsService settings) =>
        new(harness.Db, settings, TestDoubles.Markdown(), TestDoubles.NoPoints(), TestDoubles.Notifications(),
            TestDoubles.Atmosphere(), TestDoubles.Clock());

    [Fact]
    public async Task ListHomeAndDetailFollowOriginalAuthorsEvenWithMatchingNicknamesAndSwappedPositions() {
        await using var h = SqliteHarness.Create();
        var (boy, girl) = await h.SeedCoupleAsync();
        h.Db.Moments.AddRange(
            new Moment { AuthorId = boy, Slug = "breakfast", Title = "早餐" },
            new Moment { AuthorId = girl, Slug = "sunset", Title = "日落" });
        await h.Db.SaveChangesAsync();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var settings = new SettingsService(h.Db, cache);
        await settings.SetRawAsync(SettingKeys.HomeGirlOnLeft, "1");
        await settings.SetRawAsync(SettingKeys.BoyName, "小满");
        await settings.SetRawAsync(SettingKeys.GirlName, "小满");
        await settings.SetRawAsync(SettingKeys.BoyAvatar, "/avatars/boy/first.webp");
        await settings.SetRawAsync(SettingKeys.GirlAvatar, "/avatars/girl/second.webp");
        var moments = Service(h, settings);
        var viewer = new MomentViewer(true, new HashSet<int>(), boy);
        var list = await moments.GetPageAsync(1, viewer);
        var home = await moments.GetLatestAsync(3, viewer);
        foreach (var cards in new[] { list.Items, home }) {
            Assert.Equal(2, cards.Count);
            var breakfast = cards.Single(c => c.Slug == "breakfast");
            var sunset = cards.Single(c => c.Slug == "sunset");
            Assert.Equal((UserRole.Boy, "小满", "/avatars/boy/first.webp"),
                (breakfast.AuthorRole, breakfast.AuthorName, breakfast.AuthorAvatar));
            Assert.Equal((UserRole.Girl, "小满", "/avatars/girl/second.webp"),
                (sunset.AuthorRole, sunset.AuthorName, sunset.AuthorAvatar));
        }

        await settings.SetRawAsync(SettingKeys.GirlName, "小雨");
        await settings.SetRawAsync(SettingKeys.GirlAvatar, "");
        var detail = await moments.GetDetailAsync("sunset", viewer);
        Assert.NotNull(detail);
        Assert.Equal((UserRole.Girl, "小雨", ""), (detail.AuthorRole, detail.AuthorName, detail.AuthorAvatar));
        var updated = (await moments.GetLatestAsync(3, viewer)).Single(c => c.Slug == "sunset");
        Assert.Equal((detail.AuthorRole, detail.AuthorName, detail.AuthorAvatar),
            (updated.AuthorRole, updated.AuthorName, updated.AuthorAvatar));
    }

    [Fact]
    public async Task GuestBylineUsesSiteAvatarWithoutRevealingLockedCoverBodyOrDraft() {
        await using var h = SqliteHarness.Create();
        var (_, girl) = await h.SeedCoupleAsync();
        var photo = SynologyPictures.Url(Guid.NewGuid());
        h.Db.Moments.AddRange(
            new Moment {
                AuthorId = girl, Slug = "secret", Title = "日记", Password = "locked",
                Summary = "私人摘要", ContentHtml = $"<img src=\"{photo}\">", CoverUrl = photo
            },
            new Moment { AuthorId = girl, Slug = "draft", Title = "草稿", Status = MomentStatus.Draft });
        await h.Db.SaveChangesAsync();
        var settings = new SettingsStub(new SiteSettings { GirlName = "小满", GirlAvatar = "/avatars/girl/current.webp" });
        var moments = Service(h, settings);
        var guest = MomentViewer.Anonymous;
        var card = Assert.Single(await moments.GetLatestAsync(3, guest));
        Assert.True(card.IsLocked);
        Assert.Empty(card.CoverUrl);
        Assert.DoesNotContain("私人摘要", card.Excerpt);
        Assert.Equal((UserRole.Girl, "小满", "/avatars/girl/current.webp"),
            (card.AuthorRole, card.AuthorName, card.AuthorAvatar));
        var detail = await moments.GetDetailAsync("secret", guest);
        Assert.NotNull(detail);
        Assert.True(detail.IsLocked);
        Assert.Empty(detail.ContentHtml);
        Assert.Equal((card.AuthorRole, card.AuthorName, card.AuthorAvatar),
            (detail.AuthorRole, detail.AuthorName, detail.AuthorAvatar));
        Assert.Null(await moments.GetDetailAsync("draft", guest));
    }
}
