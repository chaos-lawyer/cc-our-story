// Licensed under the MIT License.
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using OurStory.Core;
using OurStory.Core.Configuration;
using OurStory.Core.Entities;
using OurStory.Data;
using OurStory.Services.Moments;
using OurStory.Web.Synology;
using System.Net;
using Xunit;

namespace OurStory.Tests;

public sealed class SynologyLocationTests : IDisposable {
    private readonly Nas _nas = new();
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());
    private readonly SynologyReadGate _gate = new();
    private readonly EphemeralDataProtectionProvider _keys = new();
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ourstory-locations-");
    private readonly HttpClient _http;
    private readonly SynologyPhotosClient _client;
    private static readonly SynologySession Session = new("secret", "token", "42");
    private static readonly SynologyPhoto Photo = new(18, "private-name.jpg", "key", 5, 55);

    public SynologyLocationTests() {
        _http = new HttpClient(_nas) { BaseAddress = new Uri("https://nas.example/") };
        _client = new SynologyPhotosClient(_http, _cache);
    }

    public void Dispose() {
        _http.Dispose();
        _cache.Dispose();
        _gate.Dispose();
        _folder.Delete(recursive: true);
    }

    private SynologyLibrary Library(OurStoryDbContext db) => new(db, _client, _client, _keys,
        new SynologyOptions(_http.BaseAddress!.AbsoluteUri), TestDoubles.Clock(), _gate,
        new SynologyUploadReceipts(new ConfigurationStore(_folder.FullName), _keys));

    private static async Task<string> SelectAsync(SynologyLibrary library, int user, long? album = null) {
        var photo = Assert.Single((await library.PhotosAsync(user, album, 0, default)).Items);
        return Assert.Single(await library.SelectAsync(user, [photo.Token], default));
    }

    private static async Task<Moment> PublishAsync(OurStoryDbContext db, int user, string url,
        MomentStatus status = MomentStatus.Published) {
        var service = new MomentService(db, new SettingsStub(), TestDoubles.Markdown(), TestDoubles.NoPoints(),
            TestDoubles.Notifications(), TestDoubles.Atmosphere(), TestDoubles.Clock());
        return await service.CreateAsync(new MomentEditModel {
            Title = "归途中", EditorId = user, CoverUrl = url, MomentDate = DateTime.Today,
            Content = $"正文\n\n![照片]({url})", Status = status
        }, user);
    }

    [Fact]
    public async Task ExplicitImportOnlyReadsOneItemsGpsAndChecksItsAlbum() {
        var point = await _client.LocationAsync(Session, Photo, default);
        Assert.Equal((23.6, -88.5), point);
        var form = Assert.Single(_nas.Reads);
        Assert.Equal("[18]", form["id"]);
        Assert.Equal("5", form["album_id"]);
        Assert.Equal("2", form["version"]);
        Assert.Equal("""["thumbnail","gps"]""", form["additional"]);
        Assert.Equal(Session.Sid, form["_sid"]);
        Assert.Equal(Session.SynoToken, form["SynoToken"]);
        Assert.False(form.ContainsKey("passphrase"));
        Assert.Null(await _client.LocationAsync(Session, Photo with { SharedContext = "invite" }, default));
        Assert.Single(_nas.Reads);
    }

    [Theory]
    [InlineData("""{"longitude":12}""")]
    [InlineData("""{"latitude":91,"longitude":0}""")]
    [InlineData("""{"latitude":1,"longitude":-181}""")]
    [InlineData("""{"latitude":"NaN","longitude":"-Infinity"}""")]
    [InlineData("""{"latitude":"23,6","longitude":42}""")]
    [InlineData("""null""")]
    public async Task MissingOrInvalidGpsIsNotAPlace(string gps) {
        _nas.Gps = gps;
        Assert.Null(await _client.LocationAsync(Session, Photo, default));
    }

    [Fact]
    public async Task MetadataMustMatchTheOwnerItemAndThumbnail() {
        Assert.Null(await _client.LocationAsync(Session with { UserId = "999" }, Photo, default));
        Assert.Null(await _client.LocationAsync(Session, Photo with { ThumbnailId = 9 }, default));
        await Assert.ThrowsAsync<SynologyException>(() => _client.LocationAsync(Session, Photo with { Id = 99 }, default));
        _nas.Reply = """{"success":true,"data":{"list":[{"id":18,"additional":{"gps":{"latitude":0,"longitude":55}}}]}}""";
        Assert.Null(await _client.LocationAsync(Session, Photo with { ThumbnailId = null }, default));
        _nas.Reply = """{"success":true,"data":{"list":[]}}""";
        Assert.Null(await _client.LocationAsync(Session, Photo, default));
        _nas.Reply = """{"success":false,"error":{"code":119,"message":"secret"}}""";
        var failure = await Assert.ThrowsAsync<SynologyException>(() => _client.LocationAsync(Session, Photo, default));
        Assert.True(failure.Expired);
        Assert.DoesNotContain("secret", failure.Message);
    }

    [Fact]
    public async Task NoImportFromPartnerPrivateCopyDraftOrForeignReference() {
        await using var h = SqliteHarness.Create();
        var (owner, other) = await h.SeedCoupleAsync();
        var library = Library(h.Db);
        await library.ConnectAsync(owner, "owner", "fixture", null, default);
        var draft = await PublishAsync(h.Db, owner, await SelectAsync(library, owner), MomentStatus.Draft);
        var live = await PublishAsync(h.Db, owner, await SelectAsync(library, owner));
        var pending = await SelectAsync(library, owner);
        live.ContentHtml += $"<img src=\"{draft.CoverUrl}\"><img src=\"{pending}\">";
        await h.Db.SaveChangesAsync();
        Assert.Empty(await library.PublishedLocationsAsync(owner, draft.Id, default));
        Assert.Empty(await library.PublishedLocationsAsync(other, live.Id, default));
        Assert.Empty(_nas.Reads);

        var location = Assert.Single(await library.PublishedLocationsAsync(owner, live.Id, default));
        Assert.Equal(live.CoverUrl, SynologyPictures.Url(location.ReferenceId));
        Assert.Equal(23.6, location.Latitude);
        Assert.Equal(-88.5, location.Longitude);
        Assert.Single(_nas.Reads);

        await library.UnbindAsync(owner, default);
        await Assert.ThrowsAsync<SynologyException>(() => library.PublishedLocationsAsync(owner, live.Id, default));
        Assert.Single(_nas.Reads);
    }

    [Fact]
    public async Task MetadataIsDiscardedIfTheOwnerWithdrawsTheDiaryDuringImport() {
        await using var h = SqliteHarness.Create();
        var (owner, _) = await h.SeedCoupleAsync();
        var library = Library(h.Db);
        await library.ConnectAsync(owner, "owner", "fixture", null, default);
        var live = await PublishAsync(h.Db, owner, await SelectAsync(library, owner));
        await using var concurrent = h.CreateContext();
        _nas.OnReading = async () => {
            (await concurrent.Moments.SingleAsync()).Status = MomentStatus.Draft;
            await concurrent.SaveChangesAsync();
        };
        await Assert.ThrowsAsync<SynologyException>(() => library.PublishedLocationsAsync(owner, live.Id, default));
        Assert.Single(_nas.Reads);
    }

    [Fact]
    public async Task SamePersonalPhotoGroupsAcrossAlbumsButInvitationsStaySeparate() {
        await using var h = SqliteHarness.Create();
        var (owner, other) = await h.SeedCoupleAsync();
        var library = Library(h.Db);
        await library.ConnectAsync(owner, "owner", "fixture", null, default);
        await library.ConnectAsync(other, "other", "fixture", null, default);
        var a = await PublishAsync(h.Db, owner, await SelectAsync(library, owner));
        var b = await PublishAsync(h.Db, owner, await SelectAsync(library, owner, 5));
        await library.AlbumsAsync(owner, true, 0, default);
        var c = await PublishAsync(h.Db, owner, await SelectAsync(library, owner, 8));
        var d = await PublishAsync(h.Db, other, await SelectAsync(library, other));
        var refs = await h.Db.SynologyReferences.AsNoTracking().Include(r => r.Binding).ToDictionaryAsync(r => r.MomentId!.Value);
        string? Key(Moment moment) => library.PhotoIdentity(refs[moment.Id].Binding, refs[moment.Id]);
        Assert.Matches("^[0-9A-F]{64}$", Key(a)!);
        Assert.Equal(Key(a), Key(b));
        Assert.NotNull(Key(c));
        Assert.NotEqual(Key(a), Key(c));
        Assert.NotEqual(Key(a), Key(d));
        Assert.Null(library.PhotoIdentity(refs[a.Id].Binding, refs[d.Id]));
        refs[a.Id].ProtectedPhoto = "broken";
        Assert.Null(Key(a));
        Assert.Empty(await library.PublishedLocationsAsync(owner, c.Id, default));
        Assert.Empty(_nas.Reads);
    }

    private sealed class Nas : HttpMessageHandler {
        public string? Reply { get; set; }
        public string Gps { get; set; } = """{"latitude":23.6,"longitude":"-88.5"}""";
        public Func<Task>? OnReading { get; set; }
        public List<Dictionary<string, string>> Reads { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://nas.example/webapi/entry.cgi", request.RequestUri!.AbsoluteUri);
            var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(ct))
                .ToDictionary(pair => pair.Key, pair => pair.Value.ToString());
            string json;
            if (form["api"] == "SYNO.Foto.Browse.Item" && form["method"] == "get") {
                Reads.Add(form);
                if (OnReading != null) await OnReading();
                json = Reply ?? """{"success":true,"data":{"list":[{"id":18,"owner_user_id":42,"additional":{"thumbnail":{"unit_id":55},"gps":"""
                    + Gps + "}}]}}";
            } else {
                Assert.DoesNotContain("gps", form.GetValueOrDefault("additional", ""));
                json = (form["api"], form["method"]) switch {
                    ("SYNO.API.Auth", "login") => """{"success":true,"data":{"sid":"secret","synotoken":"token"}}""",
                    ("SYNO.API.Auth", "logout") => """{"success":true}""",
                    ("SYNO.Foto.UserInfo", "me") => """{"success":true,"data":{"id":42}}""",
                    ("SYNO.Foto.Sharing.Misc", "list_shared_with_me_album") =>
                        """{"success":true,"data":{"list":[{"id":8,"passphrase":"invite"}]}}""",
                    ("SYNO.Foto.Browse.Item", "list") =>
                        """{"success":true,"data":{"list":[{"id":18,"additional":{"thumbnail":{"cache_key":"key","unit_id":55}}}]}}""",
                    _ => throw new InvalidOperationException("意外的群晖请求")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
        }
    }
}
