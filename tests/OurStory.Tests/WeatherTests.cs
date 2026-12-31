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
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Pkcs;
using OurStory.Core;
using OurStory.Core.Configuration;
using OurStory.Core.Text;
using OurStory.Core.Time;
using OurStory.Web.Infrastructure;
using System.Buffers.Text;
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

    private static readonly Ed25519PrivateKeyParameters SigningKey = new(RandomNumberGenerator.GetBytes(32));
    private static readonly string Pem = PemEncoding.WriteString("PRIVATE KEY", PrivateKeyInfoFactory.CreatePrivateKeyInfo(SigningKey).GetEncoded());
    private const string Host = "demo.xy.qweatherapi.com";
    private const string Developer = "Q12345ABCD";
    private const string Project = "PROJECT123";
    private const string KeyId = "test-key";
    private const string Source = "https://developer.qweather.com/attribution.html";

    private static Dictionary<string, string?> Deployment() => new() {
        ["OURSTORY_QWEATHER_API_HOST"] = Host,
        ["OURSTORY_QWEATHER_DEVELOPER_ID"] = Developer,
        ["OURSTORY_QWEATHER_PROJECT_ID"] = Project,
        ["OURSTORY_QWEATHER_KEY_ID"] = KeyId,
        ["OURSTORY_QWEATHER_PRIVATE_KEY"] = Pem
    };

    private static QWeatherService Create(Func<HttpRequestMessage, Task<HttpResponseMessage>> send, Clock? clock = null) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(Deployment()).Build(), new Stub(send), clock ?? new Clock());

    private static HttpResponseMessage Snow(DateTimeOffset? now = null) => new(HttpStatusCode.OK) {
        Content = new StringContent(JsonSerializer.Serialize(new {
            metadata = new { tag = "private-tag", attributions = new[] { Source, "模拟来源" } },
            validTime = (now ?? DateTimeOffset.UtcNow).UtcDateTime.ToString("yyyy-MM-ddTHH:mmZ", System.Globalization.CultureInfo.InvariantCulture),
            condition = new { code = "400", text = "小雪" },
            temperature = new { value = -1.61m, unit = "°C" }
        }))
    };

    private static void VerifyToken(HttpRequestMessage request, Clock clock, string keyId = KeyId) {
        var auth = request.Headers.Authorization;
        Assert.Equal("Bearer", auth?.Scheme);
        var parts = auth!.Parameter!.Split('.');
        Assert.Equal(3, parts.Length);
        Assert.All(parts, part => Assert.Matches("^[a-zA-Z0-9_-]+$", part));
        using var header = JsonDocument.Parse(Base64Url.DecodeFromChars(parts[0]));
        Assert.Equal(2, header.RootElement.EnumerateObject().Count());
        Assert.Equal("EdDSA", header.RootElement.GetProperty("alg").GetString());
        Assert.Equal(keyId, header.RootElement.GetProperty("kid").GetString());
        using var payload = JsonDocument.Parse(Base64Url.DecodeFromChars(parts[1]));
        var claims = payload.RootElement;
        Assert.Equal(4, claims.EnumerateObject().Count());
        Assert.Equal(Developer, claims.GetProperty("iss").GetString());
        Assert.Equal(Project, claims.GetProperty("sub").GetString());
        var iat = clock.Now.ToUnixTimeSeconds() - 30;
        Assert.Equal(iat, claims.GetProperty("iat").GetInt64());
        Assert.Equal(iat + 900, claims.GetProperty("exp").GetInt64());
        var verifier = new Ed25519Signer();
        verifier.Init(false, SigningKey.GeneratePublicKey());
        verifier.BlockUpdate(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]));
        Assert.True(verifier.VerifySignature(Base64Url.DecodeFromChars(parts[2])));
    }

    [Fact]
    public async Task InvalidCredentialsNeverReplacePreviousConfigAndLegacyFilesAreIgnored() {
        var folder = Directory.CreateTempSubdirectory();
        try {
            var legacy = Path.Combine(folder.FullName, "caiyun.credentials");
            await File.WriteAllTextAsync(legacy, "previous");
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
                ["OURSTORY_CAIYUN_APP_KEY"] = "old-key", ["OURSTORY_CAIYUN_APP_SECRET"] = "old-secret"
            }).Build();
            var store = new WeatherCredentialStore(new ConfigurationStore(folder.FullName), new EphemeralDataProtectionProvider());
            using var service = new QWeatherService(config, new Stub(_ => throw new InvalidOperationException()), new Clock(), store);
            Assert.Equal("none", service.Credentials.Source);
            Assert.Contains("已保存", service.UpdateCredentials(service.Credentials.Revision, Host, Developer, Project, KeyId, Pem, false));
            var original = service.Credentials;
            var path = Path.Combine(folder.FullName, "qweather.credentials");
            var encrypted = await File.ReadAllTextAsync(path);
            foreach (var host in new[] { "", "localhost", "api.qweather.com", "qweatherapi.com", "wrongqweatherapi.com",
                "https://" + Host, Host + ".invalid", Host + ":8080", Host + "/foo", "example.invalid@" + Host,
                "user@" + Host, "a..qweatherapi.com", "-bad.qweatherapi.com", "evil.com/abc.qweatherapi.com" })
                Assert.Contains("原配置未更改", service.UpdateCredentials(original.Revision, host, Developer, Project, KeyId, Pem, false));
            using var wrongType = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            foreach (var key in new[] { "", "broken", "-----BEGIN PRIVATE KEY-----\nAAAA\n-----END PRIVATE KEY-----",
                PemEncoding.WriteString("PRIVATE KEY", [0x30, 0]), Pem + "\n" + Pem,
                wrongType.ExportPkcs8PrivateKeyPem(), wrongType.ExportSubjectPublicKeyInfoPem() })
                Assert.Contains("原配置未更改", service.UpdateCredentials(original.Revision, Host, Developer, Project, KeyId, key, false));
            Assert.Contains("开发者", service.UpdateCredentials(original.Revision, Host, "X123456789", Project, KeyId, Pem, false));
            Assert.Contains("未更改", service.UpdateCredentials(original.Revision, Host, Developer, null, KeyId, Pem, false));
            Assert.Contains("未更改", service.UpdateCredentials(original.Revision, Host, Developer, Project, "x\nbad", Pem, false));
            Assert.Equal(original, service.Credentials);
            Assert.Equal(encrypted, await File.ReadAllTextAsync(path));
            Assert.Equal("previous", await File.ReadAllTextAsync(legacy));
            Assert.Equal(0, service.Status.Calls);
        } finally { folder.Delete(true); }
    }

    [Fact]
    public async Task DeploymentAcceptsEscapedPemAndPrefersFilesWithoutFallingBackWhenUnreadable() {
        var folder = Directory.CreateTempSubdirectory();
        try {
            var config = Deployment();
            var clock = new Clock();
            QWeatherService Read() => new(new ConfigurationBuilder().AddInMemoryCollection(config).Build(), new Stub(request => {
                VerifyToken(request, clock);
                return Task.FromResult(Snow());
            }), clock);
            config["OURSTORY_QWEATHER_PRIVATE_KEY"] = Pem.ReplaceLineEndings("\\n");
            using (var escaped = Read()) Assert.Contains("连接成功", await escaped.TestAsync(escaped.Credentials.Revision));
            var file = Path.Combine(folder.FullName, "signing.pem");
            config["OURSTORY_QWEATHER_PRIVATE_KEY_FILE"] = file;
            using (var missing = Read()) Assert.False(missing.Configured);
            await File.WriteAllTextAsync(file, Pem.ReplaceLineEndings("\r\n"));
            config["OURSTORY_QWEATHER_PRIVATE_KEY"] = "ignored";
            using var fromFile = Read();
            Assert.Equal("deployment", fromFile.Credentials.Source);
            Assert.Contains("连接成功", await fromFile.TestAsync(fromFile.Credentials.Revision));
        } finally { folder.Delete(true); }
    }

    [Fact]
    public async Task AdminCredentialsSurviveRestartWithoutPlaintextAndClearWhenNotDeployed() {
        var folder = Directory.CreateTempSubdirectory();
        try {
            var config = new ConfigurationBuilder().Build();
            var store = new ConfigurationStore(folder.FullName);
            var keys = folder.CreateSubdirectory("keys");
            WeatherCredentialStore Open() => new(store, DataProtectionProvider.Create(keys));
            var clock = new Clock();
            using (var first = new QWeatherService(config, new Stub(_ => throw new InvalidOperationException()), clock, Open())) {
                var empty = first.Credentials;
                Assert.Equal("none", empty.Source);
                Assert.False(first.Configured);
                Assert.Contains("未更改", first.UpdateCredentials(empty.Revision, "not/valid", Developer, Project, KeyId, Pem, false));
                Assert.Equal(empty,first.Credentials);
                Assert.Contains("已保存",first.UpdateCredentials(empty.Revision, Host, Developer, Project, KeyId, Pem, false));
                Assert.Contains("变化",first.UpdateCredentials(empty.Revision, null, null, null, null, null, true));
                Assert.Equal(0,first.Status.Calls);
            }
            var file = Path.Combine(folder.FullName, "qweather.credentials");
            var payload = await File.ReadAllTextAsync(file);
            foreach (var value in new[] { Host, Developer, Project, KeyId, Pem.Split('\n')[1], "PRIVATE KEY" })
                Assert.DoesNotContain(value, payload);
            var location = WeatherPlaces.Cities["北京"];
            using var next = new QWeatherService(config, new Stub(request => {
                Assert.Equal(FormattableString.Invariant($"/weather/v1/current/{location.Latitude:F2}/{location.Longitude:F2}"),
                    request.RequestUri!.AbsolutePath);
                VerifyToken(request, clock);
                return Task.FromResult(Snow());
            }), clock, Open());
            Assert.Equal("admin",next.Credentials.Source);
            Assert.True(next.Configured);
            Assert.Contains("连接成功",await next.TestAsync(next.Credentials.Revision));
            Assert.Contains("频繁",await next.TestAsync(next.Credentials.Revision));
            Assert.Equal(1,next.Status.Calls);
            Assert.Contains("已清除",next.UpdateCredentials(next.Credentials.Revision, null, null, null, null, null, true));
            Assert.False(File.Exists(file));
            Assert.False(next.Configured);
            Assert.Null(await next.LookupAsync(1,location,new(2027,1,1)));
        } finally { folder.Delete(true); }
    }

    [Fact]
    public async Task CredentialRotationIgnoresOldResponsesAndDropsOldCacheAndAuthPause() {
        var folder = Directory.CreateTempSubdirectory();
        try {
            var config = new ConfigurationBuilder().AddInMemoryCollection(Deployment()).Build();
            var clock = new Clock();
            var data = new WeatherCredentialStore(new ConfigurationStore(folder.FullName),new EphemeralDataProtectionProvider());
            var old = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            using var service = new QWeatherService(config,new Stub(request => {
                calls++;
                if (calls == 1) return old.Task;
                if (calls == 2) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
                VerifyToken(request, clock, calls == 3 ? "updated" : KeyId);
                return Task.FromResult(Snow());
            }), clock, data);
            var point = WeatherPlaces.Cities["太原"];
            var day = new DateOnly(2027,1,1);
            var pending = service.LookupAsync(1,point,day);
            service.UpdateCredentials(service.Credentials.Revision, Host, Developer, Project, "mistake", Pem, false);
            Assert.Null(await service.LookupAsync(1,point,day));
            Assert.Contains("鉴权",service.Status.Notice);
            service.UpdateCredentials(service.Credentials.Revision, Host, Developer, Project, "updated", Pem, false);
            Assert.NotNull(await service.LookupAsync(1,point,day));
            old.SetResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            Assert.Null(await pending);
            Assert.DoesNotContain("鉴权",service.Status.Notice);
            service.UpdateCredentials(service.Credentials.Revision, null, null, null, null, null, true);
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
            await File.WriteAllTextAsync(Path.Combine(folder.FullName, "qweather.credentials"),"not-valid");
            using var service = new QWeatherService(config, new Stub(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden) {
                Content = new StringContent("private-response")
            })),new Clock(),store);
            Assert.Equal("unreadable",service.Credentials.Source);
            Assert.False(service.Configured);
            service.UpdateCredentials(service.Credentials.Revision, Host, Developer, Project, "test-key", Pem, false);
            var message = await service.TestAsync(service.Credentials.Revision);
            Assert.Contains("拒绝访问", message);
            Assert.DoesNotContain("private-response",message);
            Assert.DoesNotContain("test-key",message);
            Assert.DoesNotContain(Host, message);
        } finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData("100", "晴", null, 0)]
    [InlineData("102", "多云", null, 0)]
    [InlineData("104", "阴", null, 0)]
    [InlineData("302", "雷雨", "rain", 2)]
    [InlineData("304", "雷雨", "rain", 3)]
    [InlineData("305", "小雨", "rain", 1)]
    [InlineData("306", "雨", "rain", 2)]
    [InlineData("307", "大雨", "rain", 3)]
    [InlineData("312", "大雨", "rain", 3)]
    [InlineData("400", "雪", "snow", 1)]
    [InlineData("401", "雪", "snow", 2)]
    [InlineData("403", "雪", "snow", 3)]
    [InlineData("404", null, null, 0)]
    [InlineData("509", "雾", null, 0)]
    [InlineData("502", null, null, 0)]
    [InlineData("507", null, null, 0)]
    [InlineData("999", null, null, 0)]
    [InlineData("new-code", null, null, 0)]
    public void SuggestionsPreserveDescriptionAndUseExistingLabels(string code, string? label, string? effect, int strength) {
        var sky = Sky.From(code, "实况描述");
        Assert.Equal("实况描述", sky.Description);
        Assert.Equal(label, sky.Label);
        Assert.Equal(effect, sky.Effect);
        Assert.Equal(strength, sky.Strength);
        Assert.Null(MomentMetadata.Validate(sky.Label, null));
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
        using var service = Create(async request => {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal($"https://{Host}/weather/v1/current/37.87/112.57?lang=zh-hans", request.RequestUri!.AbsoluteUri);
            VerifyToken(request, clock);
            await gate.Task;
            return Snow(clock.Now);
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
        using var absent = new QWeatherService(new ConfigurationBuilder().Build(),
            new Stub(_ => throw new InvalidOperationException()), TimeProvider.System);
        Assert.False(absent.Configured);
        Assert.Null(await absent.LookupAsync(1, WeatherPlaces.Cities["北京"], new(2027, 1, 1)));
        Assert.Equal(0, absent.Status.Calls);
        using var expired = Create(_ => Task.FromResult(Snow(DateTimeOffset.UnixEpoch)));
        Assert.Null(await expired.LookupAsync(1, WeatherPlaces.Cities["北京"], new(2027, 1, 1)));
        Assert.Contains("过期", expired.Status.Notice);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(200)]
    public async Task MissingLocationDataDoesNotDisableOtherLocations(int status) {
        using var service = Create(request => Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("/112.57", StringComparison.Ordinal)
            ? new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent("""{"metadata":{"zeroResult":true}}""") }
            : Snow()));
        Assert.Null(await service.LookupAsync(1, WeatherPlaces.Cities["太原"], new(2027, 1, 1)));
        Assert.NotNull(await service.LookupAsync(2, WeatherPlaces.Cities["北京"], new(2027, 1, 1)));
    }

    [Theory]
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
        Assert.Equal(status is 401 or 403 ? 1 : 2, service.Status.Calls);
    }

    [Fact]
    public async Task AuthPauseRequiresSuccessfulManualProbeAndRespectsRetryAfter() {
        var clock = new Clock();
        var calls = 0;
        using var service = Create(request => {
            VerifyToken(request, clock);
            var response = ++calls switch {
                1 => new HttpResponseMessage(HttpStatusCode.Unauthorized),
                2 => new HttpResponseMessage(HttpStatusCode.TooManyRequests) {
                    Headers = { RetryAfter = new(TimeSpan.FromMinutes(2)) }
                },
                _ => Snow(clock.Now)
            };
            return Task.FromResult(response);
        }, clock);
        var revision = service.Credentials.Revision;
        var point = WeatherPlaces.Cities["太原"];
        var day = new DateOnly(2027, 2, 1);
        Assert.Null(await service.LookupAsync(1, point, day));
        Assert.Contains("鉴权", service.Status.Notice);
        Assert.Contains("受限", await service.TestAsync(revision));
        clock.Now = clock.Now.AddSeconds(119);
        Assert.Contains("受限", await service.TestAsync(revision));
        Assert.Equal(2, calls);
        clock.Now = clock.Now.AddSeconds(1);
        Assert.Null(await service.LookupAsync(2, point, day));
        Assert.Contains("连接成功", await service.TestAsync(revision));
        Assert.NotNull(await service.LookupAsync(2, point, day));
        Assert.Equal(4, calls);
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
        foreach (var body in new[] { advice.Result, effect.Result }) {
            Assert.Contains(Source, body);
            Assert.Contains("模拟来源", body);
            Assert.DoesNotContain("private-tag", body);
            Assert.DoesNotContain(Host, body);
            Assert.DoesNotContain(KeyId, body);
            Assert.DoesNotContain("Bearer", body);
        }
        Assert.DoesNotContain("太原", effect.Result);
        Assert.DoesNotContain("location", advice.Result);
        Assert.DoesNotContain("secret", advice.Result);
        Assert.DoesNotContain("112.5", advice.Result);
        Assert.Equal(1, service.Status.Calls);
    }
}
