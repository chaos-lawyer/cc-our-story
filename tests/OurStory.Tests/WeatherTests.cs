// Licensed under the MIT License.
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OurStory.Core;
using OurStory.Core.Configuration;
using OurStory.Core.Text;
using OurStory.Core.Time;
using OurStory.Web.Infrastructure;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace OurStory.Tests;

public sealed class WeatherTests {
    private sealed class Clock : TimeProvider {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private sealed class Stub(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }
    private static CaiyunWeather Create(Func<HttpRequestMessage, Task<HttpResponseMessage>> send, Clock? clock = null) {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["OURSTORY_CAIYUN_APP_KEY"] = "demo-key",
            ["OURSTORY_CAIYUN_APP_SECRET"] = "fake-secret"
        }).Build();
        return new(config, new Stub(send), clock ?? new Clock());
    }
    private static HttpResponseMessage Snow() => new(HttpStatusCode.OK) {
        Content = new StringContent("""
            {"status":"ok","location":[37.87,112.57],"result":{"realtime":{"status":"ok","temperature":-1.6,"skycon":"LIGHT_SNOW"}}}
            """)
    };

    [Fact]
    public async Task AdminCredentialsSurviveRestartWithoutPlaintextAndClearWhenNotDeployed() {
        var folder = Directory.CreateTempSubdirectory();
        try {
            var config = new ConfigurationBuilder().Build();
            var store = new ConfigurationStore(folder.FullName);
            var keys = folder.CreateSubdirectory("keys");
            WeatherCredentialStore Open() => new(store, DataProtectionProvider.Create(keys));
            var clock = new Clock();
            using (var first = new CaiyunWeather(config, new Stub(_ => throw new InvalidOperationException()), clock, Open())) {
                var empty = first.Credentials;
                Assert.Equal("none", empty.Source);
                Assert.False(first.Configured);
                Assert.Contains("未更改", first.UpdateCredentials(empty.Revision, "not/valid", "bad",false));
                Assert.Equal(empty,first.Credentials);
                Assert.Contains("已保存",first.UpdateCredentials(empty.Revision,"test-key-123","not-really-a-secret",false));
                Assert.Contains("变化",first.UpdateCredentials(empty.Revision,null,null,true));
                Assert.Equal(0,first.Status.Calls);
            }
            var file = Path.Combine(folder.FullName,"caiyun.credentials");
            var payload = await File.ReadAllTextAsync(file);
            Assert.DoesNotContain("test-key-123",payload);
            Assert.DoesNotContain("not-really-a-secret",payload);
            var location = WeatherPlaces.Cities["北京"];
            using var next = new CaiyunWeather(config, new Stub(request => {
                Assert.Equal(FormattableString.Invariant($"/v2.6/test-key-123/{location.Longitude:F2},{location.Latitude:F2}/realtime"),
                    request.RequestUri!.AbsolutePath);
                return Task.FromResult(Snow());
            }), clock, Open());
            Assert.Equal("admin",next.Credentials.Source);
            Assert.True(next.Configured);
            Assert.Contains("连接成功",await next.TestAsync(next.Credentials.Revision));
            Assert.Contains("频繁",await next.TestAsync(next.Credentials.Revision));
            Assert.Equal(1,next.Status.Calls);
            Assert.Contains("已清除",next.UpdateCredentials(next.Credentials.Revision,null,null,true));
            Assert.False(File.Exists(file));
            Assert.False(next.Configured);
            Assert.Null(await next.LookupAsync(1,location,new(2027,1,1)));
        } finally { folder.Delete(true); }
    }

    [Fact]
    public async Task CredentialRotationIgnoresOldResponsesAndDropsOldCacheAndAuthPause() {
        var folder = Directory.CreateTempSubdirectory();
        try {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> {
                ["OURSTORY_CAIYUN_APP_KEY"]="deployed",
                ["OURSTORY_CAIYUN_APP_SECRET"]="fake-env-secret"
            }).Build();
            var data = new WeatherCredentialStore(new ConfigurationStore(folder.FullName),new EphemeralDataProtectionProvider());
            var old = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            using var service = new CaiyunWeather(config,new Stub(request => {
                calls++;
                if (calls == 1) return old.Task;
                if (calls == 2) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
                Assert.Contains(calls == 3 ? "/updated/" : "/deployed/",request.RequestUri!.AbsolutePath);
                return Task.FromResult(Snow());
            }), new Clock(), data);
            var point = WeatherPlaces.Cities["太原"];
            var day = new DateOnly(2027,1,1);
            var pending = service.LookupAsync(1,point,day);
            service.UpdateCredentials(service.Credentials.Revision,"mistake","fake-password1",false);
            Assert.Null(await service.LookupAsync(1,point,day));
            Assert.Contains("鉴权",service.Status.Notice);
            service.UpdateCredentials(service.Credentials.Revision,"updated","fake-password2",false);
            Assert.NotNull(await service.LookupAsync(1,point,day));
            old.SetResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            Assert.Null(await pending);
            Assert.DoesNotContain("鉴权",service.Status.Notice);
            service.UpdateCredentials(service.Credentials.Revision,null,null,true);
            Assert.Equal("deployment",service.Credentials.Source);
            Assert.NotNull(await service.LookupAsync(1,point,day));
            Assert.Equal(4,calls);
        } finally { folder.Delete(true); }
    }

    [Fact]
    public async Task UnreadableCredentialStoreCanBeRepairedAndProbeDoesNotLeakProviderResponses() {
        var folder = Directory.CreateTempSubdirectory();
        try {
            var config = new ConfigurationBuilder().Build();
            var store = new WeatherCredentialStore(new ConfigurationStore(folder.FullName),new EphemeralDataProtectionProvider());
            await File.WriteAllTextAsync(Path.Combine(folder.FullName,"caiyun.credentials"),"not-valid");
            using var service = new CaiyunWeather(config, new Stub(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden) {
                Content = new StringContent("private-response")
            })),new Clock(),store);
            Assert.Equal("unreadable",service.Credentials.Source);
            Assert.False(service.Configured);
            service.UpdateCredentials(service.Credentials.Revision,"test-key","test-secret",false);
            var message = await service.TestAsync(service.Credentials.Revision);
            Assert.Contains("鉴权",message);
            Assert.DoesNotContain("private-response",message);
            Assert.DoesNotContain("test-key",message);
            Assert.DoesNotContain("test-secret",message);
        } finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData("CLEAR_DAY", "晴", null)]
    [InlineData("CLEAR_NIGHT", "晴", null)]
    [InlineData("PARTLY_CLOUDY_DAY", "多云", null)]
    [InlineData("PARTLY_CLOUDY_NIGHT", "多云", null)]
    [InlineData("CLOUDY", "阴", null)]
    [InlineData("LIGHT_RAIN", "小雨", "rain")]
    [InlineData("MODERATE_RAIN", "雨", "rain")]
    [InlineData("HEAVY_RAIN", "大雨", "rain")]
    [InlineData("STORM_RAIN", "大雨", "rain")]
    [InlineData("LIGHT_SNOW", "雪", "snow")]
    [InlineData("MODERATE_SNOW", "雪", "snow")]
    [InlineData("HEAVY_SNOW", "雪", "snow")]
    [InlineData("STORM_SNOW", "雪", "snow")]
    [InlineData("WIND", "大风", null)]
    [InlineData("FOG", "雾", null)]
    [InlineData("LIGHT_HAZE", null, null)]
    [InlineData("MODERATE_HAZE", null, null)]
    [InlineData("HEAVY_HAZE", null, null)]
    [InlineData("SAND", null, null)]
    [InlineData("DUST", null, null)]
    [InlineData(null, null, null)]
    [InlineData("UNKNOWN", null, null)]
    public void SuggestionsUseExistingLabelsAndNeverGuessThunder(string? code, string? label, string? effect) {
        var sky = Sky.From(code);
        Assert.Equal(label, sky.Label);
        Assert.Equal(effect, sky.Effect);
        Assert.Null(MomentMetadata.Validate(sky.Label, null));
        Assert.Contains("雷雨", MomentMetadata.Weathers);
    }

    [Fact]
    public void CoordinatesRespectExplicitRegionAndNeverDoubleConvert() {
        var converted = WeatherPoint.From(116.39723m, 39.9075m, "mainland");
        Assert.Equal(new WeatherPoint(116.40m, 39.91m), converted);
        Assert.Equal(new WeatherPoint(116.39m, 39.91m), WeatherPoint.From(116.39m, 39.91m, "gcj02"));
        Assert.Equal(new WeatherPoint(114.17m, 22.28m), WeatherPlaces.Cities["香港"]);
        Assert.Equal(new WeatherPoint(-70.13m, -34.22m), WeatherPoint.From(-70.129m, -34.22m, "world"));
        Assert.Null(WeatherPoint.From(-70.129m, -34.22m, "mainland"));
        Assert.Null(WeatherPoint.From(88, 40, null));
        Assert.Null(WeatherPoint.From(0, 95, "world"));
        Assert.Null(WeatherPoint.From(0, null, "world"));
    }

    [Fact]
    public async Task SignedRealtimeIsCoalescedPerOwnerAndExpires() {
        var clock = new Clock();
        var day = new DateOnly(2027, 1, 2);
        var point = new WeatherPoint(112.57m, 37.87m);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var nonces = new HashSet<string>();
        using var service = Create(async request => {
            Assert.Equal("https://api.caiyunapp.com/v2.6/demo-key/112.57,37.87/realtime", request.RequestUri!.AbsoluteUri);
            var nonce = request.Headers.GetValues("x-cy-nonce").Single();
            Assert.True(nonces.Add(nonce));
            var stamp = clock.Now.ToUnixTimeSeconds();
            Assert.Equal(stamp.ToString(), request.Headers.GetValues("x-cy-timestamp").Single());
            var input = $"GET:/v2.6/demo-key/112.57,37.87/realtime::demo-key:{nonce}:{stamp}";
            var bytes = HMACSHA256.HashData("fake-secret"u8.ToArray(), Encoding.UTF8.GetBytes(input));
            Assert.Equal(Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_'),
                request.Headers.GetValues("x-cy-signature").Single());
            await gate.Task;
            return Snow();
        }, clock);
        var first = service.LookupAsync(1, point, day);
        var duplicate = service.LookupAsync(1, point, day);
        gate.SetResult();
        Assert.Equal(-1.6m, (await first)!.Celsius);
        Assert.Same(await first, await duplicate);
        Assert.Same(await first, await service.LookupAsync(1, point, day));
        Assert.NotNull(await service.LookupAsync(2, point, day));
        Assert.Equal(2, service.Status.Calls);
        clock.Now = clock.Now.AddMinutes(15);
        Assert.NotNull(await service.LookupAsync(1, point, day));
        Assert.NotNull(await service.LookupAsync(1, point, day.AddDays(1)));
        Assert.Equal(4, service.Status.Successes);
    }

    [Fact]
    public async Task TemporaryLocationIsForgottenAfterTheRequestAndRateLimited() {
        using var service = Create(_ => Task.FromResult(Snow()));
        var point = WeatherPlaces.Cities["北京"];
        var day = new DateOnly(2027, 1, 1);
        for (var i = 0; i < 8; i++)
            Assert.NotNull(await service.LookupAsync(1, point, day, oneTime: true));
        Assert.Null(await service.LookupAsync(1, point, day, oneTime: true));
        Assert.Equal(8, service.Status.Calls);
        Assert.NotNull(await service.LookupAsync(2, point, day, oneTime: true));
    }

    [Fact]
    public async Task MissingCredentialsAndExpiredDataFallBackWithoutLeakingDetails() {
        using var absent = new CaiyunWeather(new ConfigurationBuilder().Build(),
            new Stub(_ => throw new InvalidOperationException()), TimeProvider.System);
        Assert.False(absent.Configured);
        Assert.Null(await absent.LookupAsync(1, WeatherPlaces.Cities["北京"], new(2027, 1, 1)));
        Assert.Equal(0, absent.Status.Calls);
        using var expired = Create(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
            Content = new StringContent("""
                {"status":"ok","server_time":1,"result":{"realtime":{"status":"ok","skycon":"LIGHT_RAIN"}}}
                """)
        }));
        Assert.Null(await expired.LookupAsync(1, WeatherPlaces.Cities["北京"], new(2027, 1, 1)));
        Assert.Contains("过期", expired.Status.Notice);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(200)]
    [InlineData(0)]
    public async Task ErrorBodiesAreNeverExposedAndAuthFailureStopsRetries(int status) {
        var clock = new Clock();
        using var service = Create(_ => {
            if (status == 0) throw new OperationCanceledException("secret timeout");
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent("secret") });
        }, clock);
        var point = WeatherPlaces.Cities["太原"];
        var day = new DateOnly(2027, 2, 1);
        Assert.Null(await service.LookupAsync(1, point, day));
        Assert.Null(await service.LookupAsync(2, point, day));
        Assert.DoesNotContain("secret", service.Status.Notice);
        Assert.Equal(1, service.Status.Calls);
        clock.Now = clock.Now.AddDays(1);
        Assert.Null(await service.LookupAsync(2, point, day.AddDays(1)));
        Assert.Equal(status is 400 or 401 or 403 ? 1 : 2, service.Status.Calls);
    }

    [Fact]
    public async Task AccountAndServiceChangesAreIndependentAndVersioned() {
        await using var h = SqliteHarness.Create();
        var p = new WeatherPreferences(h.Db);
        Assert.Equal(new WeatherChoices(), await p.ReadAsync(1));
        Assert.False((await p.ServiceAsync(1)).Enabled);
        Assert.True(await p.SaveAsync(1, new("太原", true, true)));
        Assert.True(await p.SetServiceAsync(true, 0));
        Assert.False(await p.SaveAsync(1, new("北京")));
        Assert.False(await p.SetServiceAsync(false, 0));
        Assert.Equal(new WeatherChoices("太原", true, true, false, 1), await p.ReadAsync(1));
        Assert.Equal(new WeatherChoices(), await p.ReadAsync(2));
        Assert.True((await p.ServiceAsync(2)).Enabled);
        await Assert.ThrowsAsync<ArgumentException>(() => p.SaveAsync(2, new("未知城市")));
        await Assert.ThrowsAsync<ArgumentException>(() => p.SaveAsync(2, new(null, true, true)));
        Assert.True(await p.SaveAsync(2, new("海边", true, true, false, 0, new(116.40m, 39.91m), "gcj02")));
        Assert.Equal(new WeatherPoint(116.40m, 39.91m), (await p.ReadAsync(2)).Point);
        Assert.Equal(3, await h.Db.Settings.CountAsync());
    }

    [Fact]
    public async Task EndpointRejectsGuestWrongTokenDatesAndPurposeAndReturnsOnlyNecessaryFields() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var p = new WeatherPreferences(h.Db);
        var config = new OurStoryConfiguration();
        config.Site.TimeZone = "Asia/Shanghai";
        var clock = new SiteClock(new ActiveConfiguration(new ConfigurationStore("."), config));
        using var service = Create(_ => Task.FromResult(Snow()));
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddAntiforgery();
        builder.Services.AddSingleton(p);
        builder.Services.AddSingleton(clock);
        builder.Services.AddSingleton(service);
        await using var app = builder.Build();
        app.MapStoryWeather();
        var endpoint = Assert.Single(((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints));
        Assert.NotNull(endpoint.Metadata.GetMetadata<IAuthorizeData>());
        var owner = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, a.ToString()), new Claim(ClaimTypes.Role, UserRole.Boy.ToString())
        ], "test"));
        var page = new DefaultHttpContext { RequestServices = app.Services, User = owner };
        var token = app.Services.GetRequiredService<IAntiforgery>().GetAndStoreTokens(page);
        var cookie = page.Response.Headers.SetCookie.ToString().Split(';')[0];
        async Task<(int Status, string Result)> Call(object data, bool guest = false, bool protect = true) {
            var context = new DefaultHttpContext { RequestServices = app.Services, User = guest ? new() : owner };
            context.Request.Method = "POST";
            context.Request.Path = "/api/weather";
            context.Request.Headers.Cookie = cookie;
            if (protect) context.Request.Headers["RequestVerificationToken"] = token.RequestToken;
            context.Request.ContentType = "application/json";
            using var input = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(data));
            context.Request.Body = input;
            context.Request.ContentLength = input.Length;
            using var output = new MemoryStream();
            context.Response.Body = output;
            await endpoint.RequestDelegate!(context);
            Assert.Equal("private, no-store", context.Response.Headers.CacheControl.ToString());
            return (context.Response.StatusCode, Encoding.UTF8.GetString(output.ToArray()));
        }
        var home = new { viewer = a, purpose = "home" };
        var today = new { viewer = a, purpose = "diary", day = clock.Today };
        Assert.Equal(401, (await Call(home, guest: true)).Status);
        Assert.Equal(403, (await Call(home, protect: false)).Status);
        Assert.Equal(403, (await Call(new { viewer = b, purpose = "home" })).Status);
        Assert.Equal(204, (await Call(today)).Status);
        Assert.True(await p.SetServiceAsync(true, 0));
        Assert.Equal(204, (await Call(home)).Status);
        Assert.True(await p.SaveAsync(a, new("太原", true, true)));
        Assert.Equal(204, (await Call(new { viewer = a, purpose = "diary", day = clock.Today.AddDays(-1) })).Status);
        Assert.Equal(204, (await Call(new { viewer = a, purpose = "diary", day = clock.Today.AddDays(1) })).Status);
        Assert.Equal(400, (await Call(new { viewer = a, purpose = "other" })).Status);
        Assert.Equal(400, (await Call(new { viewer = a, purpose = "diary", day = clock.Today, latitude = 38 })).Status);
        Assert.Equal(0, service.Status.Calls);
        var advice = await Call(today);
        Assert.Equal(200, advice.Status);
        Assert.Contains("太原", advice.Result);
        Assert.Contains("小雪", advice.Result);
        var effect = await Call(home);
        Assert.Equal(200, effect.Status);
        Assert.Contains("snow", effect.Result);
        Assert.DoesNotContain("太原", effect.Result);
        Assert.DoesNotContain("location", advice.Result);
        Assert.DoesNotContain("secret", advice.Result);
        Assert.DoesNotContain("112.5", advice.Result);
        Assert.Equal(1, service.Status.Calls);
    }
}
