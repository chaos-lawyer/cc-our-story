// Licensed under the MIT License.
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OurStory.Core;
using OurStory.Data;
using OurStory.Web.Api;
using OurStory.Web.Infrastructure;
using Xunit;

namespace OurStory.Tests;

public sealed class NavigationPreferencesTests {
    [Fact]
    public async Task MenuUsesThreeGroupsWhileCustomShortcutsRetainTheirOrder() {
        var menu = SiteNavigation.More(true);
        Assert.Equal(["一起做", "互动与心意", "重要日子"], menu.Select(group => group.Title));
        var keys = menu.SelectMany(group => group.Places).Select(p => p.Key).ToArray();
        Assert.Equal(["checklist", "pacts", "plans", "habits", "letters", "affinity", "games", "shop",
            "anniversaries", "cycles"], keys);
        Assert.Equal(keys, SiteNavigation.Catalog.Take(keys.Length).Select(item => item.Key));
        Assert.Equal(["calendar", "weekend", "coupons", "collections", "tree"], SiteNavigation.Catalog.Select(p => p.Key).Except(keys));
        Assert.Equal(["shop"], SiteNavigation.More(false).SelectMany(g => g.Places).Select(p => p.Key));
        foreach (var item in SiteNavigation.Catalog) {
            Assert.True(NavigationPreferences.IsValid("home", [item.Key], 0));
            Assert.Equal(item.Key != "calendar", NavigationPreferences.IsValid("desktop", [item.Key], 0));
        }
        await using var h = SqliteHarness.Create();
        var service = new NavigationPreferences(h.Db);
        h.Db.Settings.Add(new() {
            Key = "navigation.1.desktop",
            Value = """{"keys":["tree","weekend","collections","coupons"],"version":5}"""
        });
        await h.Db.SaveChangesAsync();
        var snapshot = (await service.SaveAsync(1, "home", ["pacts", "letters"], 0)).Snapshot;
        Assert.Equal(5, snapshot.Desktop.Version);
        Assert.Equal(["tree", "weekend", "collections", "coupons"], snapshot.Desktop.Keys);
        Assert.Equal(["pacts", "letters"], (await service.ReadAsync(1)).Home.Keys);
    }

    [Fact]
    public async Task CalendarIsFixedForOwnersAndMigratesFromOldDesktopShortcutsWithoutChangingHome() {
        await using var h = SqliteHarness.Create();
        var service = new NavigationPreferences(h.Db);
        h.Db.Settings.Add(new() {
            Key = "navigation.1.desktop",
            Value = """{"keys":["pacts","calendar","tree","plans"],"version":4}"""
        });
        h.Db.Settings.Add(new() {
            Key = "navigation.1.home",
            Value = """{"keys":["calendar","habits"],"version":2}"""
        });
        await h.Db.SaveChangesAsync();
        var saved = await service.ReadAsync(1);
        Assert.Equal(["pacts", "tree", "plans"], saved.Desktop.Keys);
        Assert.Equal(["calendar", "habits"], saved.Home.Keys);
        Assert.Equal((4, 2), (saved.Desktop.Version, saved.Home.Version));
        var desktop = SiteNavigation.Desktop(true, saved.Desktop.Keys);
        Assert.Equal(["home", "moments", "calendar", "memories", "pacts", "tree", "plans"], desktop.Select(place => place.Key));
        Assert.Equal("/calendar", Assert.Single(desktop, place => place.Key == "calendar").Url);
        Assert.DoesNotContain(SiteNavigation.Desktop(false), place => place.Key == "calendar");
        Assert.True((await service.SaveAsync(1, "desktop", [.. saved.Desktop.Keys, "games"], 4)).Saved);
    }

    [Fact]
    public async Task SettingsArePerAccountAndPerAreaAndEmptySelectionsAreNotDefaults() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var first = new NavigationPreferences(h.Db);
        await using var other = h.CreateContext();
        var second = new NavigationPreferences(other);
        var initial = await first.ReadAsync(a);
        Assert.Equal(["checklist", "plans"], initial.Home.Keys);
        Assert.Equal(["anniversaries", "affinity"], initial.Desktop.Keys);
        Assert.Equal((0, 0), (initial.Home.Version, initial.Desktop.Version));
        Assert.Empty(await h.Db.Settings.ToListAsync());

        var home = await first.SaveAsync(a, "home", ["habits", "calendar"], 0);
        Assert.True(home.Saved);
        var desktop = await second.SaveAsync(a, "desktop", ["tree", "shop"], 0);
        Assert.True(desktop.Saved);
        Assert.Equal(["habits", "calendar"], desktop.Snapshot.Home.Keys);
        Assert.Equal(["tree", "shop"], (await first.ReadAsync(a)).Desktop.Keys);
        var cleared = await first.SaveAsync(a, "desktop", [], 1);
        Assert.True(cleared.Saved);
        Assert.Equal((1, 2), (cleared.Snapshot.Home.Version, cleared.Snapshot.Desktop.Version));
        Assert.Empty((await second.ReadAsync(a)).Desktop.Keys);

        var empty = await second.SaveAsync(a, "home", [], 1);
        Assert.True(empty.Saved);
        // 另一台设备仍持有 cc-pins 的历史值，不能覆盖主动清空的选择。
        var import = await first.SaveAsync(a, "home", ["calendar"], 0);
        Assert.False(import.Saved);
        Assert.Equal(2, import.Snapshot.Home.Version);
        Assert.Empty(import.Snapshot.Home.Keys);
        Assert.Empty(import.Snapshot.Desktop.Keys);
        Assert.True((await first.SaveAsync(b, "home", [], 0)).Saved);
        Assert.Equal(1, (await second.ReadAsync(b)).Home.Version);
        Assert.Equal(SiteNavigation.DefaultDesktop, (await second.ReadAsync(b)).Desktop.Keys);
        Assert.Equal(2, (await first.ReadAsync(a)).Home.Version);
        Assert.Equal(3, await h.Db.Settings.CountAsync());
    }

    [Fact]
    public async Task ConcurrentEditorsCannotBothSaveTheSameVersionAndDoNotConflictAcrossAreas() {
        var directory = Directory.CreateTempSubdirectory("story-navigation-");
        try {
            var connection = new SqliteConnectionStringBuilder {
                DataSource = Path.Combine(directory.FullName, "preferences.db"), Pooling = false
            };
            var options = new DbContextOptionsBuilder<OurStoryDbContext>().UseSqlite(connection.ToString()).Options;
            await using var db = new OurStoryDbContext(options);
            await db.Database.EnsureCreatedAsync();
            var reader = new NavigationPreferences(db);
            async Task<(bool Saved, NavigationSnapshot Snapshot)> Write(string area, string key, int version) {
                await using var editor = new OurStoryDbContext(options);
                return await new NavigationPreferences(editor).SaveAsync(1, area, [key], version);
            }
            foreach (var version in new[] { 0, 1 }) {
                var writes = await Task.WhenAll(Task.Run(() => Write("home", "tree", version)),
                    Task.Run(() => Write("home", "calendar", version)));
                var winner = Assert.Single(writes, w => w.Saved);
                var loser = Assert.Single(writes, w => !w.Saved);
                Assert.Equal(version + 1, loser.Snapshot.Home.Version);
                Assert.Equal(winner.Snapshot.Home.Keys, loser.Snapshot.Home.Keys);
            }
            var independent = await Task.WhenAll(Task.Run(() => Write("home", "habits", 2)),
                Task.Run(() => Write("desktop", "affinity", 0)));
            Assert.All(independent, w => Assert.True(w.Saved));
            var latest = await reader.ReadAsync(1);
            Assert.Equal(["habits"], latest.Home.Keys);
            Assert.Equal(["affinity"], latest.Desktop.Keys);
            Assert.Equal((3, 1), (latest.Home.Version, latest.Desktop.Version));
        } finally {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task RemovedKeysRetainVersionAndDamagedSettingsAreIsolated() {
        await using var h = SqliteHarness.Create();
        var service = new NavigationPreferences(h.Db);
        h.Db.Settings.Add(new() {
            Key = "navigation.1.home",
            Value = """{"keys":["retired","tree","tree","calendar","habits"],"version":7}"""
        });
        h.Db.Settings.Add(new() { Key = "navigation.1.desktop", Value = "{" });
        await h.Db.SaveChangesAsync();
        var current = await service.ReadAsync(1);
        Assert.Equal(["tree", "calendar"], current.Home.Keys);
        Assert.Equal(7, current.Home.Version);
        Assert.Equal(SiteNavigation.DefaultDesktop, current.Desktop.Keys);
        Assert.Equal(0, current.Desktop.Version);
        Assert.False((await service.SaveAsync(1, "home", [], 0)).Saved);
        Assert.True((await service.SaveAsync(1, "desktop", ["plans"], 0)).Saved);
        Assert.Equal(["plans"], (await service.ReadAsync(1)).Desktop.Keys);
    }

    [Fact]
    public async Task InvalidSelectionNeverChangesEitherVersion() {
        await using var h = SqliteHarness.Create();
        var service = new NavigationPreferences(h.Db);
        foreach (var (area, keys, version) in new (string Area, string[] Keys, int Version)[] {
            ("home", ["calendar", "tree", "habits"], 0),
            ("desktop", ["plans", "tree", "habits", "affinity", "shop"], 0), ("desktop", ["calendar"], 0),
            ("home", ["tree", "tree"], 0), ("desktop", ["moments"], 0), ("desktop", ["memories"], 0),
            ("home", ["home"], 0), ("home", ["moments"], 0), ("unknown", [], 0), ("home", ["not-a-place"], 0),
            ("home", [null!], 0), ("desktop", [" "], 0), ("desktop", [], -1)
        }) {
            await Assert.ThrowsAsync<ArgumentException>(() => service.SaveAsync(1, area, keys, version));
        }
        Assert.Empty(await h.Db.Settings.ToListAsync());
    }

    [Fact]
    public async Task ApiRequiresOwnerAndCurrentAccountTokenAndConflictsReturnBothSections() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var service = new NavigationPreferences(h.Db);
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddAntiforgery();
        builder.Services.AddSingleton(service);
        await using var app = builder.Build();
        app.MapNavigationEndpoints();
        var endpoint = Assert.Single(((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints));
        Assert.NotNull(endpoint.Metadata.GetMetadata<IAuthorizeData>());

        ClaimsPrincipal User(int id, UserRole role) => new(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, id.ToString()), new Claim(ClaimTypes.Role, role.ToString())
        ], "test"));
        var boy = User(a, UserRole.Boy);
        var girl = User(b, UserRole.Girl);
        var page = new DefaultHttpContext { RequestServices = app.Services, User = boy };
        var token = app.Services.GetRequiredService<IAntiforgery>().GetAndStoreTokens(page);
        var cookie = page.Response.Headers.SetCookie.ToString().Split(';')[0];

        async Task<(int Code, string Body)> Call(ClaimsPrincipal user, string? body = null, bool sendToken = true) {
            var context = new DefaultHttpContext { RequestServices = app.Services, User = user };
            var request = context.Request;
            request.Method = body == null ? "GET" : "POST";
            request.Path = "/api/navigation";
            request.Headers.Cookie = cookie;
            if (sendToken) request.Headers["RequestVerificationToken"] = token.RequestToken;
            request.ContentType = "application/json";
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(body ?? ""));
            request.Body = input;
            request.ContentLength = input.Length;
            using var output = new MemoryStream();
            context.Response.Body = output;
            await endpoint.RequestDelegate!(context);
            Assert.Equal("private, no-store", context.Response.Headers.CacheControl.ToString());
            if (context.Response.StatusCode == 401) Assert.False(context.Response.Headers.ContainsKey("X-Viewer-Id"));
            else Assert.Equal(user.FindFirst(ClaimTypes.NameIdentifier)!.Value, context.Response.Headers["X-Viewer-Id"].ToString());
            return (context.Response.StatusCode, Encoding.UTF8.GetString(output.ToArray()));
        }
        const string save = """{"area":"home","keys":["calendar"],"version":0}""";
        Assert.Equal(401, (await Call(new ClaimsPrincipal())).Code);
        Assert.Equal(401, (await Call(User(a, UserRole.Guest), save)).Code);
        Assert.Equal(403, (await Call(boy, save, sendToken: false)).Code);
        Assert.Equal(403, (await Call(girl, save)).Code);
        Assert.Equal(200, (await Call(girl)).Code);
        foreach (var invalid in new[] {
            """{"area":"home","keys":[]}""", """{"area":"home","version":0}""",
            """{"area":"home","keys":[],"version":"0"}""",
            """{"area":"home","keys":[],"version":0,"userId":2}""",
            """{"area":"home","keys":["tree","tree"],"version":0}""", "{"
        }) Assert.Equal(400, (await Call(boy, invalid)).Code);
        Assert.Empty(await h.Db.Settings.ToListAsync());
        var ok = await Call(boy, save);
        Assert.Equal(200, ok.Code);
        Assert.Equal(ok.Body, (await Call(boy)).Body);
        Assert.True((await service.SaveAsync(a, "desktop", ["tree"], 0)).Saved);
        var stale = await Call(boy, save);
        Assert.Equal(409, stale.Code);
        Assert.Equal((await Call(boy)).Body, stale.Body);
        using var snapshot = JsonDocument.Parse(stale.Body);
        var root = snapshot.RootElement;
        Assert.Equal(1, root.GetProperty("home").GetProperty("version").GetInt32());
        Assert.Equal("calendar", root.GetProperty("home").GetProperty("keys")[0].GetString());
        Assert.Equal("tree", root.GetProperty("desktop").GetProperty("keys")[0].GetString());
        Assert.Equal(0, (await service.ReadAsync(b)).Home.Version);
    }
}
