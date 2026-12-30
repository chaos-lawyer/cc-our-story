// Licensed under the MIT License.
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Configuration;
using OurStory.Core.Entities;
using OurStory.Web.Synology;
using Xunit;

namespace OurStory.Tests;

public sealed class StoryVideoTests : IDisposable {
    private readonly FakeNas _nas = new();
    private readonly HttpClient _http;
    private readonly SynologyReadGate _gate = new();
    private readonly EphemeralDataProtectionProvider _provider = new();
    private readonly SynologyOptions _options = new("https://video.invalid");
    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("story-video-");

    public StoryVideoTests() => _http = new HttpClient(_nas) { BaseAddress = _options.Server };
    public void Dispose() {
        _http.Dispose();
        _gate.Dispose();
        _temp.Delete(true);
    }

    private async Task<(SynologyLibrary Library, int A, int B, int Collection, VideoChoice Item)> SetupAsync(SqliteHarness h) {
        var (a, b) = await h.SeedCoupleAsync();
        var collection = new StoryCollection {
            Title = "海边", CreatedById = a, RelationshipId = (await h.Db.CoupleRelationships.SingleAsync()).Id
        };
        h.Db.StoryCollections.Add(collection);
        await h.Db.SaveChangesAsync();
        var client = new SynologyPhotosClient(_http);
        var library = new SynologyLibrary(h.Db, client, client, _provider, _options, TestDoubles.Clock(), _gate,
            new SynologyUploadReceipts(new ConfigurationStore(_temp.FullName), _provider));
        await library.ConnectAsync(a, "a", "pw", null, default);
        await library.ConnectAsync(b, "b", "pw", null, default);
        var item = Assert.Single((await library.VideoChoicesAsync(a, collection.Id, 0, default)).Items);
        Assert.Equal("sea.mp4", item.Name);
        Assert.DoesNotContain("private", JsonSerializer.Serialize(item));
        return (library, a, b, collection.Id, item);
    }

    [Fact]
    public async Task TwoPersonalLibrariesKeepSeparateTokensAndOwnerCanRevokeAfterPublishing() {
        await using var h = SqliteHarness.Create();
        var (library, a, b, collection, item) = await SetupAsync(h);
        await Assert.ThrowsAsync<SynologyException>(() => library.PublishVideoAsync(b, collection, item.Token, default));
        var before = await library.StatusAsync(a, default, false);
        Assert.True(await library.PublishVideoAsync(a, collection, item.Token, default));
        Assert.False(await library.PublishVideoAsync(a, collection, item.Token, default));
        await Assert.ThrowsAsync<SynologyException>(() => library.ForgetAsync(a, before.ForgetToken, default));
        Assert.Equal(1, (await library.StatusAsync(a, default, false)).VideoCount);
        var video = Assert.Single(await library.StoryVideosAsync(b, collection, default));
        Assert.False(video.Mine);
        Assert.Empty(await library.StoryVideosAsync(-1, collection, default));
        Assert.DoesNotContain("sea.mp4", (await h.Db.SynologyVideos.SingleAsync()).ProtectedVideo);
        Assert.False(await library.RemoveVideoAsync(b, collection, video.Id, default));
        Assert.IsType<SynologyImage>(await library.ReadVideoAsync(b, video.Id, true, default)).Dispose();
        Assert.Equal(404, ((IStatusCodeHttpResult)await library.ReadVideoAsync(-1, video.Id, false, default)).StatusCode);
        var partner = Assert.Single((await library.VideoChoicesAsync(b, collection, 0, default)).Items);
        Assert.True(await library.PublishVideoAsync(b, collection, partner.Token, default));
        Assert.Equal(2, (await library.StoryVideosAsync(a, collection, default)).Count);
        var stream = await library.ReadVideoAsync(b, video.Id, false, default);
        Assert.True(await library.RemoveVideoAsync(a, collection, video.Id, default));
        Assert.Equal(404, (await RunAsync(stream)).StatusCode);
        Assert.Equal(404, ((IStatusCodeHttpResult)await library.ReadVideoAsync(b, video.Id, false, default)).StatusCode);
        var remaining = Assert.Single(await library.StoryVideosAsync(a, collection, default));
        await library.UnbindAsync(b, default);
        Assert.Equal(404, ((IStatusCodeHttpResult)await library.ReadVideoAsync(a, remaining.Id, false, default)).StatusCode);
        await library.ConnectAsync(b, "b", "pw", null, default);
        Assert.Equal(200, (await RunAsync(await library.ReadVideoAsync(a, remaining.Id, false, default))).StatusCode);
        Assert.Equal("private-b", _nas.LastSession);
        await library.ForgetAsync(b, (await library.StatusAsync(b, default, false)).ForgetToken, default);
        Assert.Empty(await h.Db.SynologyVideos.ToListAsync());
    }

    [Fact]
    public async Task StaleOrForeignOriginalAndInactiveRelationshipAreDenied() {
        await using var h = SqliteHarness.Create();
        var (library, a, b, collection, item) = await SetupAsync(h);
        _nas.OwnerChanged = true;
        await Assert.ThrowsAsync<SynologyException>(() => library.PublishVideoAsync(a, collection, item.Token, default));
        _nas.OwnerChanged = false;
        await library.PublishVideoAsync(a, collection, item.Token, default);
        var video = Assert.Single(await library.StoryVideosAsync(a, collection, default));
        _nas.OwnerChanged = true;
        await Assert.ThrowsAsync<SynologyException>(() => library.ReadVideoAsync(b, video.Id, false, default));
        (await h.Db.CoupleRelationships.SingleAsync()).IsActive = false;
        await h.Db.SaveChangesAsync();
        Assert.Equal(404, ((IStatusCodeHttpResult)await library.ReadVideoAsync(b, video.Id, false, default)).StatusCode);
        Assert.Empty(await library.StoryVideosAsync(b, collection, default));
        await h.Db.StoryCollections.ExecuteDeleteAsync();
        Assert.Empty(await h.Db.SynologyVideos.ToListAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StreamForwardsOnlyRequestedBytesWhetherOrNotNasHonorsRanges(bool honorRange) {
        await using var h = SqliteHarness.Create();
        var (library, a, b, collection, item) = await SetupAsync(h);
        _nas.HonorRange = honorRange;
        await library.PublishVideoAsync(a, collection, item.Token, default);
        var video = Assert.Single(await library.StoryVideosAsync(b, collection, default));
        async Task<HttpResponse> Fetch(string range = "", string method = "GET") =>
            await RunAsync(await library.ReadVideoAsync(b, video.Id, false, default), range, method);
        var all = await Fetch();
        Assert.Equal(200, all.StatusCode);
        Assert.Equal("video/mp4", all.ContentType);
        Assert.Equal("bytes", all.Headers.AcceptRanges);
        Assert.Equal(_nas.Bytes, ((MemoryStream)all.Body).ToArray());
        Assert.Equal("private-a", _nas.LastSession);
        Assert.DoesNotContain("private", string.Join(" ", all.Headers.Values));
        var head = await Fetch(method: "HEAD");
        Assert.Equal(_nas.Bytes.Length, head.ContentLength);
        Assert.Equal(0, head.Body.Length);
        foreach (var (range, start, end) in new[] {
            ("bytes=0-1", 0, 1), ("bytes=100000-100004", 100000, 100004),
            ("bytes=-6", _nas.Bytes.Length - 6, _nas.Bytes.Length - 1), ("bytes=7-", 7, _nas.Bytes.Length - 1)
        }) {
            var result = await Fetch(range);
            Assert.Equal(206, result.StatusCode);
            Assert.Equal($"bytes {start}-{end}/{_nas.Bytes.Length}", result.Headers.ContentRange);
            Assert.Equal(_nas.Bytes[start..(end+1)], ((MemoryStream)result.Body).ToArray());
        }
        Assert.Equal(416, (await Fetch("bytes=99999999-")).StatusCode);
        Assert.Equal(416, (await Fetch("bytes=5-9,12-20")).StatusCode);
        _nas.InvalidPayload = true;
        var invalid = await Fetch();
        Assert.Equal(404, invalid.StatusCode);
        Assert.Equal(0, invalid.Body.Length);
    }

    private static async Task<HttpResponse> RunAsync(IResult result, string range = "", string method = "GET") {
        var context = new DefaultHttpContext();
        context.Request.Headers.Range = range;
        context.Request.Method = method;
        context.Response.Body = new MemoryStream();
        await result.ExecuteAsync(context);
        return context.Response;
    }

    private sealed class FakeNas : HttpMessageHandler {
        public bool OwnerChanged { get; set; }
        public bool HonorRange { get; set; }
        public bool InvalidPayload { get; set; }
        public string? LastSession { get; private set; }
        public byte[] Bytes { get; } = new byte[155000];

        public FakeNas() {
            new Random(7).NextBytes(Bytes);
            "ftypisom"u8.CopyTo(Bytes.AsSpan(4));
        }

        private static HttpResponseMessage Ok(object data) => new() { Content = JsonContent.Create(new { success = true, data }) };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) {
            Assert.Equal("https://video.invalid/webapi/entry.cgi", request.RequestUri!.AbsoluteUri);
            var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(ct));
            if (form["method"] == "login") return Ok(new { sid = "private-" + form["account"].ToString() });
            var sid = form["_sid"].ToString();
            var owner = sid == "private-a" ? 1 : 2;
            object File(int ownerId, string type) => new {
                type, owner_user_id = ownerId, id = 7, filename = "sea.mp4", filesize = Bytes.Length, time = 100,
                additional = new { thumbnail = new { cache_key = "private-thumb", unit_id = 98 } }
            };
            switch (form["method"].ToString()) {
                case "me": return Ok(new { id = owner });
                case "logout": return Ok(new { });
                case "list_with_filter":
                    Assert.Equal("[-2]", form["item_type"].ToString());
                    Assert.False(form.ContainsKey("album_id") || form.ContainsKey("passphrase"));
                    return Ok(new { list = new[] { File(owner, "video"), File(99, "video"), File(owner, "photo") } });
                case "get" when form["api"] == "SYNO.Foto.Thumbnail":
                    return new() { Content = new ByteArrayContent([0xff, 0xd8, 0xff, 0xd9]) };
                case "get": return Ok(new { list = new[] { File(OwnerChanged ? 99 : owner, "video") } });
                case "download":
                    Assert.Equal("[7]", form["item_id"].ToString());
                    Assert.Equal("SYNO.Foto.Download", form["api"].ToString());
                    LastSession = sid;
                    var response = new HttpResponseMessage();
                    response.Headers.TryAddWithoutValidation("Set-Cookie", "private-sid=super-secret");
                    if (InvalidPayload) response.Content = new StringContent("{\"private\":true}");
                    else if (HonorRange && request.Headers.Range is { } header) {
                        var range = header.Ranges.Single();
                        var from = (int)range.From!.Value;
                        var to = (int)range.To!.Value;
                        response.StatusCode = HttpStatusCode.PartialContent;
                        response.Content = new ByteArrayContent(Bytes, from, to - from + 1);
                        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, Bytes.Length);
                    } else response.Content = new StreamContent(new MemoryStream(Bytes, false));
                    return response;
                default: throw new InvalidOperationException();
            }
        }
    }
}
