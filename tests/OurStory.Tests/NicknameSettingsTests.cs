// Licensed under the MIT License.
using Microsoft.Extensions.Caching.Memory;
using OurStory.Core;
using OurStory.Core.Models;
using OurStory.Services.Settings;
using Xunit;

namespace OurStory.Tests;

public sealed class NicknameSettingsTests {
    [Fact]
    public async Task StaleSharedSettingsCannotOverwriteEitherNickname() {
        await using var harness = SqliteHarness.Create();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var shared = new SettingsService(harness.Db, cache);
        await shared.SetRawAsync(SettingKeys.BoyName, "原来的昵称");
        await shared.SetRawAsync(SettingKeys.GirlName, "小雨");
        var stale = await shared.GetAsync();

        await using var otherContext = harness.CreateContext();
        var account = new SettingsService(otherContext, cache);
        await account.SetRawAsync(SettingKeys.BoyName, "晴天");
        var updated = await shared.GetAsync();
        Assert.Equal("晴天", updated.RoleName(UserRole.Boy));
        Assert.Equal("小雨", updated.RoleName(UserRole.Girl));

        stale.GirlName = "来自旧表单的名字";
        stale.BoySentence = "今天见";
        await shared.SaveAsync(stale);

        var saved = await account.GetAsync();
        Assert.Equal("晴天", saved.RoleName(UserRole.Boy));
        Assert.Equal("小雨", saved.RoleName(UserRole.Girl));
        Assert.Equal("今天见", saved.BoySentence);
    }
}
