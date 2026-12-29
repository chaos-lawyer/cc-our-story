// Licensed under the MIT License.
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using OurStory.Core.Configuration;
using OurStory.Core.Models;
using OurStory.Services.Settings;
using OurStory.Web.Infrastructure;
using SkiaSharp;
using Xunit;

namespace OurStory.Tests;

public sealed class AccountAvatarsTests : IDisposable {
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("ourstory-avatars-");
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());

    private static byte[] Crop(SKColor color) {
        using var image = new SKBitmap(512, 512);
        image.Erase(color);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static Guid Id(string url) => Guid.ParseExact(Path.GetFileNameWithoutExtension(url), "N");

    [Fact]
    public async Task AvatarsAreIndependentAndSurviveStaleSiteSettingsAndRestart() {
        await using var harness = SqliteHarness.Create();
        var (boy, girl) = await harness.SeedCoupleAsync();
        var settings = new SettingsService(harness.Db, _cache);
        var store = new ConfigurationStore(_directory.FullName);
        var avatars = new AccountAvatars(harness.Db, settings, store, NullLogger<AccountAvatars>.Instance);
        var stale = await settings.GetAsync();
        var first = (await avatars.SaveAsync(boy, Crop(SKColors.Red), default))!;
        var second = (await avatars.SaveAsync(girl, Crop(SKColors.Blue), default))!;
        Assert.StartsWith("/avatars/boy/", first);
        Assert.StartsWith("/avatars/girl/", second);
        Assert.Null(await avatars.ReadAsync("girl", Id(first), default));
        Assert.Null(await avatars.ReadAsync("../boy", Id(first), default));
        await settings.SaveAsync(stale);
        harness.Db.ChangeTracker.Clear();
        using var newCache = new MemoryCache(new MemoryCacheOptions());
        settings = new SettingsService(harness.Db, newCache);
        var site = await settings.GetAsync();
        Assert.Equal(first, site.BoyAvatar);
        Assert.Equal(second, site.GirlAvatar);
        avatars = new AccountAvatars(harness.Db, settings, store, NullLogger<AccountAvatars>.Instance);
        var bytes = await avatars.ReadAsync("boy", Id(first), default);
        Assert.Equal(AvatarImages.EncodeAvatar(Crop(SKColors.Red)), bytes);
        var changed = await avatars.SaveAsync(boy, Crop(SKColors.Green), default);
        Assert.NotEqual(first, changed);
        Assert.Null(await avatars.ReadAsync("boy", Id(first), default));
        Assert.Equal(2, _directory.GetFiles("*", SearchOption.AllDirectories).Length);
        Assert.True(await avatars.SetLinkAsync(boy, "", default));
        Assert.Equal("", (await settings.GetAsync()).BoyAvatar);
        Assert.NotNull(await avatars.ReadAsync("girl", Id(second), default));
        Assert.Single(_directory.GetFiles("*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task DisabledUserAndInvalidCropsCannotReplaceTheExistingLink() {
        await using var harness = SqliteHarness.Create();
        var (boy, girl) = await harness.SeedCoupleAsync();
        var settings = new SettingsService(harness.Db, _cache);
        var avatars = new AccountAvatars(harness.Db, settings, new ConfigurationStore(_directory.FullName), NullLogger<AccountAvatars>.Instance);
        const string legacy = "https://example.com/img.jpg";
        Assert.True(await avatars.SetLinkAsync(boy, legacy, default));
        Assert.True(await avatars.SetLinkAsync(girl, "/uploads/test.png", default));
        foreach (var bad in new[] { "javascript:alert(1)", "//host/x", "/private/photos/x", "/admin/synology?handler=Thumb", "/avatars/girl/x.webp" }) {
            await Assert.ThrowsAsync<InvalidDataException>(() => avatars.SetLinkAsync(boy, bad, default));
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => avatars.SaveAsync(boy, [42], default));
        (await harness.Db.Users.FindAsync(boy))!.IsActive = false;
        await harness.Db.SaveChangesAsync();
        Assert.Null(await avatars.SaveAsync(boy, Crop(SKColors.Red), default));
        Assert.False(await avatars.SetLinkAsync(boy, "", default));
        Assert.Equal(legacy, await settings.GetRawAsync(SettingKeys.BoyAvatar));
        Assert.Equal("/uploads/test.png", await settings.GetRawAsync(SettingKeys.GirlAvatar));
        Assert.Empty(_directory.GetFiles("*", SearchOption.AllDirectories));
    }

    public void Dispose() {
        _cache.Dispose();
        _directory.Delete(true);
    }
}
