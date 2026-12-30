// Licensed under the MIT License.
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OurStory.Services.Settings;
using OurStory.Web.Infrastructure;
using System.Net;
using Xunit;

namespace OurStory.Tests;

public sealed class SiteAccessTests {
    [Theory]
    [InlineData("/calendar", "?year=2026&month=9&day=22&week=secret", "?year=2026&month=9&day=22")]
    [InlineData("/memories/calendar", "?year=2026&month=9&note=secret", "?year=2026&month=9")]
    [InlineData("/memories/calendar", "?year=2026&month=13&month=1", "?year=2026")]
    [InlineData("/moments", "?year=2026&page=7&author=boy&url=evil", "?page=7&year=2026&author=boy")]
    [InlineData("/admin/moments/edit", "?draft=secret&handler=Delete&returnUrl=evil", "")]
    public async Task LoginPreservesOnlyKnownFilters(string path, string query, string expected) {
        await using var services = new ServiceCollection().AddSingleton<ISettingsService>(new SettingsStub()).BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Path = path;
        context.Request.Method = "GET";
        context.Request.QueryString = new QueryString(query);
        await SiteAccess.GateAsync(context, _ => Task.CompletedTask);
        Assert.Equal("/login" + QueryString.Create("returnUrl", path + expected), context.Response.Headers.Location.ToString());
    }

    [Theory]
    [InlineData("/", 302)]
    [InlineData("/moments/trip", 302)]
    [InlineData("/admin/moments", 302)]
    [InlineData("/private/photos/001122", 404)]
    [InlineData("/uploads/old.jpg", 404)]
    [InlineData("/media/cover/old.jpg", 404)]
    [InlineData("/avatars/boy/avatar.webp", 404)]
    [InlineData("/api/heartbeat", 404)]
    [InlineData("/admin/synology", 404)]
    [InlineData("/error/404", 404)]
    [InlineData("/healthz", 200)]
    [InlineData("/livez", 200)]
    [InlineData("/login", 200)]
    public async Task DefaultPrivacyStopsAnonymousRequestsBeforeServingContent(string path, int status) {
        var settings = new SettingsStub();
        await using var services = new ServiceCollection().AddSingleton<ISettingsService>(settings).BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Path = path;
        context.Request.Method = "GET";
        context.Request.QueryString = new QueryString("?token=private");
        var passed = false;
        await SiteAccess.GateAsync(context, _ => { passed = true; return Task.CompletedTask; });
        Assert.Equal(status, context.Response.StatusCode);
        Assert.Equal(status == 200, passed);
        Assert.DoesNotContain("token", context.Response.Headers.Location.ToString());
        if (status == 302) Assert.StartsWith("/login?", context.Response.Headers.Location.ToString());
        if (status != 200) Assert.Contains("no-store", context.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task GuestModeRequiresExplicitChoiceAndCanBeRevoked() {
        var settings = new SettingsStub();
        await settings.SetRawAsync(SiteAccess.PrivacyKey, "invalid");
        Assert.True(await SiteAccess.IsPrivateAsync(settings, default));
        await settings.SetRawAsync(SiteAccess.PrivacyKey, "false");
        Assert.False(await SiteAccess.IsPrivateAsync(settings, default));
        await settings.SetRawAsync(SiteAccess.PrivacyKey, "true");
        Assert.True(await SiteAccess.IsPrivateAsync(settings, default));
    }

    [Fact]
    public void AcceptForwardingOnlyFromKnownProxyAddresses() {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["OURSTORY_TRUSTED_PROXIES"] = "172.20.0.1, 192.168.20.7"
        }).Build();
        var services = new ServiceCollection();
        services.AddSiteAccess(config);
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;
        Assert.Contains(IPAddress.Parse("172.20.0.1"), options.KnownProxies);
        Assert.Contains(IPAddress.Parse("192.168.20.7"), options.KnownProxies);
        Assert.DoesNotContain(IPAddress.Parse("192.168.20.8"), options.KnownProxies);
        Assert.DoesNotContain(options.KnownIPNetworks, n => n.Contains(IPAddress.Parse("192.168.20.8")));
        Assert.Equal(1, options.ForwardLimit);
    }
}
