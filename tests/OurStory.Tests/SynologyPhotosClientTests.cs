// Licensed under the MIT License.

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;
using OurStory.Web.Synology;
using System.Net;
using Xunit;

namespace OurStory.Tests;

public class SynologyPhotosClientTests {
    private static readonly SynologySession Session = new("test-sid", "test-token", "42");
    private static readonly SynologyPhoto Photo = new(18, "one.jpg", "key", 8, ThumbnailId: 55);

    [Fact]
    public async Task LoginChecksPhotosAccessAndNeverPutsSecretsInUrl() {
        var nas = new Nas(
            """{"success":true,"data":{"sid":"test-sid","synotoken":"test-token"}}""",
            """{"success":true,"data":{"id":42}}""",
            """{"success":true}""");
        using var http = nas.Http();
        var client = new SynologyPhotosClient(http);
        var session = await client.LoginAsync("小明", "a&=b c", "012345", default);
        Assert.Equal(Session, session);
        await client.LogoutAsync(session, default);

        var login = nas.Forms[0];
        Assert.Equal("SYNO.API.Auth", login["api"]);
        Assert.Equal("login", login["method"]);
        Assert.Equal("小明", login["account"]);
        Assert.Equal("a&=b c", login["passwd"]);
        Assert.Equal("012345", login["otp_code"]);
        Assert.Equal("yes", login["enable_syno_token"]);
        Assert.Equal("SYNO.Foto.UserInfo", nas.Forms[1]["api"]);
        Assert.Equal("logout", nas.Forms[2]["method"]);
        Assert.All(nas.Forms.Skip(1), form => {
            Assert.False(form.ContainsKey("passwd"));
            Assert.Equal(Session.Sid, form["_sid"]);
            Assert.Equal(Session.SynoToken, form["SynoToken"]);
        });
    }

    [Theory]
    [InlineData("""{"success":false,"error":{"code":160}}""")]
    [InlineData("""{"success":true,"data":{"enabled":false,"id":12}}""")]
    [InlineData("""{"success":true,"data":{}}""")]
    public async Task LoginWithoutPhotosIdentityOrPermissionClosesSession(string me) {
        var nas = new Nas(
            """{"success":true,"data":{"sid":"secret"}}""",
            me,
            """{"success":true}""");
        using var http = nas.Http();
        var client = new SynologyPhotosClient(http);
        var error = await Assert.ThrowsAsync<SynologyException>(() => client.LoginAsync("a", "b", null, default));
        Assert.DoesNotContain("secret", error.ToString());
        Assert.False(nas.Forms[0].ContainsKey("otp_code"));
        Assert.Equal("logout", nas.Forms.Last()["method"]);
    }

    [Theory]
    [InlineData(403)]
    [InlineData(404)]
    public async Task LoginErrorsPromptForOtpWithoutDisclosingReply(int code) {
        var nas = new Nas($$$"""{"success":false,"error":{"code":{{{code}}}, "message":"secret"}}""");
        using var http = nas.Http();
        var error = await Assert.ThrowsAsync<SynologyException>(() =>
            new SynologyPhotosClient(http).LoginAsync("a", "b", null, default));
        Assert.Contains("验证码", error.Message);
        Assert.DoesNotContain("secret", error.ToString());
        Assert.Single(nas.Forms);
    }

    [Fact]
    public async Task PersonalLibrarySkipsVideoAndPaginatesByRawRows() {
        var nas = new Nas("""
            {"success":true,"data":{"list":[
                {"id":2,"filename":"a.mov","type":"video"},
                {"id":3,"filename":"宝藏.jpg","type":"photo","additional":{"thumbnail":{"cache_key":"3_123","unit_id":33}}},
                {"id":4,"filename":"b.jpg","type":"photo"}
            ]}}
            """);
        using var http = nas.Http();
        var page = await new SynologyPhotosClient(http).PhotosAsync(Session, null, 10, 2, default);
        Assert.Equal(new SynologyPhoto(3, "宝藏.jpg", "3_123", ThumbnailId: 33), Assert.Single(page.Items));
        Assert.True(page.HasMore);
        Assert.Equal(12, page.NextOffset);
        var request = Assert.Single(nas.Forms);
        Assert.Equal("SYNO.Foto.Browse.Item", request["api"]);
        Assert.Equal("10", request["offset"]);
        Assert.Equal("3", request["limit"]);
        Assert.False(request.ContainsKey("album_id"));
        Assert.False(request.ContainsKey("passphrase"));
    }

    [Fact]
    public async Task DateFilterSendsThePhotosCalendarDayAndCannotBeCombinedWithAnAlbum() {
        var nas = new Nas("""{"success":true,"data":{"list":[]}}""");
        using var http = nas.Http();
        var client = new SynologyPhotosClient(http);
        var day = new DateOnly(2024, 1, 1);
        _ = await client.PhotosAsync(Session, null, 0, 48, default, day);
        await Assert.ThrowsAsync<SynologyException>(() => client.PhotosAsync(Session, 10, 0, 48, default, day));
        var filter = Assert.Single(nas.Forms);
        Assert.Equal("list_with_filter", filter["method"]);
        Assert.Equal("""[{"start_time":1704067200,"end_time":1704153599}]""", filter["time"]);
        Assert.Equal("[-1]", filter["item_type"]);
        Assert.False(filter.ContainsKey("album_id"));
    }

    [Fact]
    public async Task ThumbnailValidationRechecksTheExactItemAndAlbumContext() {
        const string item = """{"success":true,"data":{"list":[{"id":18,"additional":{"thumbnail":{"unit_id":55,"cache_key":"new"}}}]}}""";
        var nas = new Nas(item, item, """{"success":true,"data":{"list":[]}}""",
            """{"success":false,"error":{"code":119}}""");
        using var http = nas.Http();
        var client = new SynologyPhotosClient(http);
        var shared = Photo with { SharedContext = "private" };
        Assert.Equal("new", await client.ValidateThumbnailAsync(Session, shared, default));
        Assert.Equal("\"private\"", nas.Forms[0]["passphrase"]);
        Assert.Equal("[18]", nas.Forms[0]["id"]);
        Assert.Null(await client.ValidateThumbnailAsync(Session, Photo with { ThumbnailId = 88 }, default));
        Assert.Equal("8", nas.Forms[1]["album_id"]);
        Assert.Null(await client.ValidateThumbnailAsync(Session, shared, default));
        var ex = await Assert.ThrowsAsync<SynologyException>(() => client.ValidateThumbnailAsync(Session, shared, default));
        Assert.True(ex.Expired);
    }

    [Fact]
    public async Task DuplicateCheckDistinguishesAnAbsentItemFromAnUnverifiedOwner() {
        var nas = new Nas("""{"success":true,"data":{"list":[{"id":18,"owner_user_id":42}]}}""",
            """{"success":true,"data":{"list":[]}}""",
            """{"success":true,"data":{"list":[{"id":18,"owner_user_id":23}]}}""",
            """{"success":true,"data":{"list":[{"id":19,"owner_user_id":42}]}}""");
        using var http = nas.Http();
        var client = new SynologyPhotosClient(http);
        var photo = Photo with { AlbumId = null };
        Assert.True(await client.UploadedItemExistsAsync(Session, photo, default));
        Assert.False(await client.UploadedItemExistsAsync(Session, photo, default));
        await Assert.ThrowsAsync<SynologyException>(() => client.UploadedItemExistsAsync(Session, photo, default));
        await Assert.ThrowsAsync<SynologyException>(() => client.UploadedItemExistsAsync(Session, photo, default));
        Assert.All(nas.Forms, form => Assert.Equal("get", form["method"]));
    }

    [Fact]
    public async Task InvitedAlbumKeepsPrivateContextBoundToTheInvitedSession() {
        const string listing = """
            {"success":true,"data":{"list":[
                {"id":7,"name":"北京","item_count":1,"passphrase":"","additional":{"sharing_info":{"passphrase":"private"}}}
            ]}}
            """;
        const string photos = """{"success":true,"data":{"list":[{"id":3,"filename":"1.jpg","additional":{"thumbnail":{"unit_id":5,"cache_key":"3_1"}}}]}}""";
        var nas = new Nas(listing, photos, listing, photos, new byte[] { 0xff, 0xd8, 0xff, 0xd9 });
        using var http = nas.Http();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var client = new SynologyPhotosClient(http, cache);
        var other = new SynologySession("other");
        var shared = await client.AlbumsAsync(Session, true, 0, 10, default);
        Assert.Equal(new SynologyAlbum(7, "北京", 1), Assert.Single(shared.Items));
        Assert.False(shared.HasMore);
        Assert.Equal("list_shared_with_me_album", nas.Forms[0]["method"]);
        Assert.Equal("[\"sharing_info\"]", nas.Forms[0]["additional"]);
        var photo = Assert.Single((await client.PhotosAsync(Session, 7, 0, 10, default)).Items);
        Assert.Equal("\"private\"", nas.Forms[1]["passphrase"]);
        Assert.False(nas.Forms[1].ContainsKey("album_id"));

        _ = await client.AlbumsAsync(other, false, 0, 10, default);
        Assert.Equal("SYNO.Foto.Browse.Album", nas.Forms[2]["api"]);
        _ = await client.PhotosAsync(other, 7, 0, 10, default);
        Assert.Equal("7", nas.Forms[3]["album_id"]);
        Assert.False(nas.Forms[3].ContainsKey("passphrase"));

        var image = await client.ImageAsync(Session, photo, SynologySize.Preview, default);
        Assert.Equal("image/jpeg", image.ContentType);
        var read = nas.Forms[4];
        Assert.Equal("SYNO.Foto.Thumbnail", read["api"]);
        Assert.Equal("5", read["id"]);
        Assert.Equal("\"xl\"", read["size"]);
        Assert.Equal("\"3_1\"", read["cache_key"]);
        Assert.Equal("\"private\"", read["passphrase"]);
        Assert.Equal(Session.Sid, read["_sid"]);
    }

    [Theory]
    [InlineData(SynologySize.Thumb, "m")]
    [InlineData(SynologySize.Preview, "xl")]
    public async Task PreviewAndCoverUseOnlyThumbnailService(SynologySize size, string expected) {
        var nas = new Nas(Image);
        using var http = nas.Http();
        using var image = await new SynologyPhotosClient(http).ImageAsync(Session, Photo, size, default);
        var read = Assert.Single(nas.Forms);
        Assert.Equal("SYNO.Foto.Thumbnail", read["api"]);
        Assert.Equal($"\"{expected}\"", read["size"]);
        Assert.Equal("55", read["id"]);
        var context = new DefaultHttpContext();
        using var body = new MemoryStream();
        context.Response.Body = body;
        await image.ExecuteAsync(context);
        Assert.Equal(Image, body.ToArray());
        Assert.Equal("image/jpeg", context.Response.ContentType);
    }

    [Fact]
    public async Task LargeOriginalIsSentWithoutBufferingOrLosingTheHeader() {
        var bytes = new byte[25 * 1024 * 1024];
        Image.CopyTo(bytes, 0);
        bytes[^2] = 0xff;
        bytes[^1] = 0xd9;
        var stream = new MemoryStream(bytes, false);
        var nas = new Nas(new StreamContent(stream));
        using var http = nas.Http();
        using var image = await new SynologyPhotosClient(http).ImageAsync(Session, Photo, SynologySize.Original, default);
        Assert.Equal("SYNO.Foto.Download", Assert.Single(nas.Forms)["api"]);
        Assert.Equal(12, stream.Position);
        var context = new DefaultHttpContext();
        using var output = new MemoryStream(bytes.Length);
        context.Response.Body = output;
        await image.ExecuteAsync(context);
        Assert.Equal(bytes.Length, context.Response.ContentLength);
        Assert.Equal("image/jpeg", context.Response.ContentType);
        Assert.True(bytes.AsSpan().SequenceEqual(output.GetBuffer()));
        Assert.False(stream.CanRead);
    }

    [Theory]
    [InlineData("""{"success":false,"error":{"code":119}}""", true)]
    [InlineData("<html>login</html>", false)]
    [InlineData("PK zip", false)]
    public async Task InvalidOriginalIsNeverSentAndTheConnectionIsClosed(string reply, bool expired) {
        var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(reply));
        var nas = new Nas(new StreamContent(stream));
        using var http = nas.Http();
        var error = await Assert.ThrowsAsync<SynologyException>(() =>
            new SynologyPhotosClient(http).ImageAsync(Session, Photo, SynologySize.Original, default));
        Assert.Equal(expired, error.Expired);
        Assert.False(stream.CanRead);
    }

    [Fact]
    public async Task OriginalUsesTheAlbumAndNeverRetriesWithBroaderPermissions() {
        var nas = new Nas("""{"success":false,"error":{"code":105}}""");
        using var http = nas.Http();
        _ = await Assert.ThrowsAsync<SynologyException>(() =>
            new SynologyPhotosClient(http).ImageAsync(Session, Photo, SynologySize.Original, default));
        var read = Assert.Single(nas.Forms);
        Assert.Equal("SYNO.Foto.Download", read["api"]);
        Assert.Equal("[18]", read["item_id"]);
        Assert.Equal("8", read["album_id"]);
    }

    [Theory]
    [InlineData("""{"success":false,"error":{"code":106}}""", true)]
    [InlineData("""{"success":false,"error":{"code":119}}""", true)]
    [InlineData("<html>secret login</html>", false)]
    [InlineData("<svg onload='alert()'></svg>", false)]
    public async Task ImageErrorsNeverReturnMarkupOrJson(string reply, bool expired) {
        var nas = new Nas(reply);
        using var http = nas.Http();
        var error = await Assert.ThrowsAsync<SynologyException>(() =>
            new SynologyPhotosClient(http).ImageAsync(Session, Photo, SynologySize.Thumb, default));
        Assert.Equal(expired, error.Expired);
        Assert.DoesNotContain("secret", error.Message);
    }

    [Fact]
    public async Task RejectsOversizeAndMalformedReplies() {
        var nas = new Nas(new byte[(2 * 1024 * 1024) + 1], """{"success":true,"data":{"list":42}}""", "<html>secret</html>");
        using var http = nas.Http();
        var client = new SynologyPhotosClient(http);
        _ = await Assert.ThrowsAsync<SynologyException>(() => client.ImageAsync(Session, Photo, SynologySize.Thumb, default));
        _ = await Assert.ThrowsAsync<SynologyException>(() => client.AlbumsAsync(Session, false, 0, 1, default));
        _ = await Assert.ThrowsAsync<SynologyException>(() => client.PhotosAsync(Session, null, 0, 1, default));
    }

    private static readonly DateOnly UploadDate = new(2026, 3, 2);
    private const string Destination = """
        {"success":true,"data":{"folder":{"id":73,"name":"/PhotoLibrary/OurStory/2026/03","owner_user_id":42,"shared":false}}}
        """;
    private const string Stored = """{"success":true,"data":{"action":"new","id":312,"unit_id":79}}""";
    private const string PrivateAlbum = """
        {"id":28,"owner_user_id":42,"name":"拥有的相册","type":"normal","item_count":3,
         "temporary_shared":false,"shared":false,"passphrase":"",
         "additional":{"sharing_info":{"permission":[],"privacy_type":"private","sharing_link":"","passphrase":""}}}
        """;
    private const string Album = "{\"success\":true,\"data\":{\"list\":[" + PrivateAlbum + "]}}";
    private const string Added = """{"success":true,"data":{"error_list":[]}}""";
    private static readonly byte[] Image = [0xff, 0xd8, 0xff, 0xd9];

    [Fact]
    public async Task UploadWritesOneUnmodifiedFileInCurrentUsersPersonalLibrary() {
        var nas = new Nas(Destination, Stored);
        using var http = nas.Http();
        var saved = await new SynologyPhotosClient(http).UploadAsync(Session, "one.jpg", Image, null, UploadDate, default);
        Assert.Equal(new SynologyPhoto(312, "one.jpg", "", ThumbnailId: 79), saved.Photo);
        Assert.Null(saved.Warning);
        Assert.Equal(2, nas.Forms.Count);
        var get = nas.Forms[0];
        Assert.Equal("SYNO.Foto.Browse.Folder", get["api"]);
        Assert.Equal("\"/PhotoLibrary/OurStory/2026/03\"", get["name"]);
        var upload = nas.Forms[1];
        Assert.Equal("SYNO.Foto.Upload.Item", upload["api"]);
        Assert.Equal("upload_to_folder", upload["method"]);
        Assert.Equal("1", upload["version"]);
        Assert.Equal("73", upload["target_folder_id"]);
        Assert.Equal("\"one.jpg\"", upload["name"]);
        Assert.Equal("\"rename\"", upload["duplicate"]);
        Assert.Equal(Session.Sid, upload["_sid"]);
        Assert.Equal(Session.SynoToken, upload["SynoToken"]);
        Assert.False(upload.ContainsKey("album_id"));
        Assert.Equal(Image, Assert.Single(nas.Files));
    }

    [Fact]
    public async Task MissingUnitIdIsResolvedFromTheUploadedItemWithoutGuessing() {
        var nas = new Nas(Destination, """{"success":true,"data":{"action":"new","id":312}}""",
            """{"success":true,"data":{"list":[{"id":312,"additional":{"thumbnail":{"unit_id":79,"cache_key":"abc"}}}]}}""", Image);
        using var http = nas.Http();
        var client = new SynologyPhotosClient(http);
        var saved = await client.UploadAsync(Session, "one.jpg", Image, null, UploadDate, default);
        _ = await client.ImageAsync(Session, saved.Photo!, SynologySize.Thumb, default);
        Assert.Equal("SYNO.Foto.Browse.Item", nas.Forms[2]["api"]);
        Assert.Equal("[312]", nas.Forms[2]["id"]);
        Assert.Equal("79", nas.Forms[3]["id"]);
        Assert.Equal("\"abc\"", nas.Forms[3]["cache_key"]);
    }

    [Theory]
    [InlineData("""{"success":true,"data":{"list":[]}}""")]
    [InlineData("""{"success":true,"data":{"list":[{"id":2,"additional":{"thumbnail":{"unit_id":66}}}]}}""")]
    public async Task MissingOrUnrelatedThumbnailDoesNotExposeADifferentPhoto(string reply) {
        var nas = new Nas(reply);
        using var http = nas.Http();
        var client = new SynologyPhotosClient(http);
        var photo = new SynologyPhoto(1, "personal.jpg", "", SharedContext: "private");
        _ = await Assert.ThrowsAsync<SynologyException>(() => client.ImageAsync(Session, photo, SynologySize.Preview, default));
        Assert.Equal("\"private\"", Assert.Single(nas.Forms)["passphrase"]);
    }

    [Fact]
    public async Task CreatesOnlyMissingPersonalFoldersAndResolvesConcurrentCreate() {
        const string missing = """{"success":false,"error":{"code":642}}""";
        var nas = new Nas(missing, missing, missing, missing,
            """{"success":true,"data":{"folder":{"id":1,"name":"/","owner_user_id":42}}}""",
            """{"success":true,"data":{"folder":{"id":2,"name":"/PhotoLibrary","owner_user_id":42}}}""",
            """{"success":true,"data":{"folder":{"id":3,"name":"/PhotoLibrary/OurStory","owner_user_id":42}}}""",
            """{"success":true,"data":{"folder":{"id":4,"name":"/PhotoLibrary/OurStory/2026","owner_user_id":42}}}""",
            """{"success":false,"error":{"code":641}}""", Destination, Stored);
        using var http = nas.Http();
        _ = await new SynologyPhotosClient(http).UploadAsync(Session, "one.jpg", Image, null, UploadDate, default);
        Assert.Equal(["get", "get", "get", "get", "get", "create", "create", "create", "create", "get", "upload_to_folder"],
            nas.Forms.Select(x => x["method"]));
        Assert.Equal("0", nas.Forms[4]["id"]);
        Assert.Equal("\"PhotoLibrary\"", nas.Forms[5]["name"]);
        Assert.Equal("1", nas.Forms[5]["target_id"]);
        Assert.Equal("\"OurStory\"", nas.Forms[6]["name"]);
        Assert.Equal("2", nas.Forms[6]["target_id"]);
        Assert.Equal("\"2026\"", nas.Forms[7]["name"]);
        Assert.Equal("\"03\"", nas.Forms[8]["name"]);
        Assert.Equal("4", nas.Forms[8]["target_id"]);
        Assert.Equal("73", nas.Forms[10]["target_folder_id"]);
    }

    [Theory]
    [InlineData("""{"success":true,"data":{"folder":{"id":1,"name":"/other","owner_user_id":42}}}""")]
    [InlineData("""{"success":true,"data":{"folder":{"id":1,"name":"/PhotoLibrary/OurStory/2026/03","owner_user_id":99}}}""")]
    [InlineData("""{"success":true,"data":{"folder":{"id":1,"name":"/PhotoLibrary/OurStory/2026/03","owner_user_id":42,"shared":true}}}""")]
    [InlineData("""{"success":false,"error":{"code":105}}""")]
    [InlineData("""{"error":{"code":642}}""")]
    public async Task UncertainDestinationNeverCreatesOrWrites(string response) {
        var nas = new Nas(response);
        using var http = nas.Http();
        _ = await Assert.ThrowsAsync<SynologyException>(() =>
            new SynologyPhotosClient(http).UploadAsync(Session, "one.jpg", Image, null, UploadDate, default));
        Assert.Equal("get", Assert.Single(nas.Forms)["method"]);
        Assert.Empty(nas.Files);
    }

    [Theory]
    [InlineData("""{"success":true,"data":{"action":"ignore","id":9}}""")]
    [InlineData("""{"success":true,"data":{"id":9}}""")]
    [InlineData("""{"success":false,"error":{"code":620}}""")]
    [InlineData("<html>proxy</html>")]
    public async Task NoExistingItemReferenceOrAutomaticRetryOnUncertainUpload(string response) {
        var nas = new Nas(Album, Destination, response);
        using var http = nas.Http();
        _ = await Assert.ThrowsAsync<SynologyException>(() =>
            new SynologyPhotosClient(http).UploadAsync(Session, "one.jpg", Image, 28, UploadDate, default));
        Assert.Single(nas.Files);
        Assert.Equal(3, nas.Forms.Count);
    }

    [Fact]
    public async Task DroppedUploadResponsePromptsCheckWithoutRepostingFile() {
        var nas = new Nas(Destination, new HttpRequestException("connection broken"));
        using var http = nas.Http();
        var error = await Assert.ThrowsAsync<SynologyException>(() =>
            new SynologyPhotosClient(http).UploadAsync(Session, "one.jpg", Image, null, UploadDate, default));
        Assert.Contains("避免重复上传", error.Message);
        Assert.True(error.Unconfirmed);
        Assert.Single(nas.Files);
        Assert.Equal(2, nas.Forms.Count);
    }

    [Theory]
    [InlineData("""{"success":true,"data":{"action":"new"}}""")]
    [InlineData("""{"success":true,"data":{"action":"rename","id":9}}""")]
    public async Task ConfirmedUploadWithoutReliablePhotoReturnsPending(string response) {
        var nas = new Nas(Album, Destination, response);
        using var http = nas.Http();
        var result = await new SynologyPhotosClient(http).UploadAsync(Session, "one.jpg", Image, 28, UploadDate, default);
        Assert.Null(result.Photo);
        Assert.NotNull(result.Warning);
        Assert.Equal(3, nas.Forms.Count);
    }

    [Fact]
    public async Task UploadChecksAlbumTwiceAndVerifiesMembershipWithoutMakingItThePhotoSource() {
        var nas = new Nas(Album, Destination, Stored, Album, Added,
            """{"success":true,"data":{"list":[{"id":312}]}}""");
        using var http = nas.Http();
        var result = await new SynologyPhotosClient(http).UploadAsync(Session, "one.jpg", Image, 28, UploadDate, default);
        Assert.Null(result.Warning);
        Assert.Null(result.Photo!.AlbumId);
        Assert.Equal(["get", "get", "upload_to_folder", "get", "add_item", "list"], nas.Forms.Select(x => x["method"]));
        Assert.Equal("[28]", nas.Forms[0]["id"]);
        Assert.Equal("[28]", nas.Forms[3]["id"]);
        Assert.Equal("SYNO.Foto.Browse.NormalAlbum", nas.Forms[4]["api"]);
        Assert.Equal("28", nas.Forms[4]["id"]);
        Assert.Equal("[312]", nas.Forms[4]["item"]);
        Assert.Equal("28", nas.Forms[5]["album_id"]);
    }

    [Theory]
    [InlineData("\"shared\":false", "\"shared\":true")]
    [InlineData("\"temporary_shared\":false", "\"temporary_shared\":true")]
    [InlineData("\"permission\":[]", "\"permission\":[{\"role\":\"view\"}]")]
    [InlineData("\"type\":\"normal\"", "\"type\":\"condition\"")]
    [InlineData("\"owner_user_id\":42", "\"owner_user_id\":1")]
    [InlineData("\"sharing_info\"", "\"missing\"")]
    public async Task UploadAlbumListAndPreflightRejectNonPrivateOrUnverifiedAlbums(string before, string after) {
        var rejected = PrivateAlbum.Replace(before, after, StringComparison.Ordinal);
        var nas = new Nas(Album.Replace(PrivateAlbum, rejected + "," + PrivateAlbum, StringComparison.Ordinal),
            Album.Replace(PrivateAlbum, rejected, StringComparison.Ordinal));
        using var http = nas.Http();
        var client = new SynologyPhotosClient(http);
        var album = Assert.Single((await client.UploadAlbumsAsync(Session, 0, 48, default)).Items);
        Assert.Equal(28, album.Id);
        _ = await Assert.ThrowsAsync<SynologyException>(() => client.UploadAsync(Session, "one.jpg", Image, 28, UploadDate, default));
        Assert.Equal(2, nas.Forms.Count);
        Assert.Empty(nas.Files);
    }

    [Fact]
    public async Task AlbumBecomingSharedDuringUploadPreventsAddingThePhoto() {
        var nas = new Nas(Album, Destination, Stored, Album.Replace("\"shared\":false", "\"shared\":true", StringComparison.Ordinal));
        using var http = nas.Http();
        var result = await new SynologyPhotosClient(http).UploadAsync(Session, "one.jpg", Image, 28, UploadDate, default);
        Assert.Equal(312, result.Photo!.Id);
        Assert.NotNull(result.Warning);
        Assert.Equal(4, nas.Forms.Count);
    }

    [Theory]
    [InlineData("""{"success":false,"error":{"code":119}}""")]
    [InlineData("""{"success":true,"data":{"error_list":[312]}}""")]
    [InlineData(Added)]
    public async Task AlbumFailureOrEmptyReadbackPreservesUploadWithoutRetryOrDeletion(string add) {
        var nas = new Nas(Album, Destination, Stored, Album, add, """{"success":true,"data":{"list":[]}}""");
        using var http = nas.Http();
        var result = await new SynologyPhotosClient(http).UploadAsync(Session, "one.jpg", Image, 28, UploadDate, default);
        Assert.Equal(312, result.Photo!.Id);
        Assert.NotNull(result.Warning);
        Assert.Equal(add == Added ? 6 : 5, nas.Forms.Count);
        Assert.Single(nas.Files);
    }

    private sealed class Nas(params object[] replies) : HttpMessageHandler {
        public List<Dictionary<string, string>> Forms { get; } = [];
        public List<byte[]> Files { get; } = [];
        public HttpClient Http() => new(this) { BaseAddress = new Uri("https://example.invalid:5001/") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://example.invalid:5001/webapi/entry.cgi", request.RequestUri!.AbsoluteUri);
            Dictionary<string, string> form;
            if (request.Content is MultipartFormDataContent multipart) {
                form = [];
                foreach (var part in multipart) {
                    var field = part.Headers.ContentDisposition!;
                    var key = field.Name!.Trim('"');
                    if (key == "file") {
                        Assert.Same(multipart.Last(), part);
                        Assert.Equal("one.jpg", field.FileName!.Trim('"'));
                        Assert.Equal("image/jpeg", part.Headers.ContentType?.MediaType);
                        Files.Add(await part.ReadAsByteArrayAsync(cancellationToken));
                    } else {
                        form.Add(key, await part.ReadAsStringAsync(cancellationToken));
                    }
                }
            } else {
                form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken))
                    .ToDictionary(pair => pair.Key, pair => pair.Value.ToString());
            }
            if (form.TryGetValue("_sid", out var sid)) {
                Assert.Equal("id=" + sid, Assert.Single(request.Headers.GetValues("Cookie")));
            }

            if (form.TryGetValue("SynoToken", out var token)) {
                Assert.Equal(token, Assert.Single(request.Headers.GetValues("X-SYNO-TOKEN")));
            }

            var reply = replies[Forms.Count];
            Forms.Add(form);
            if (reply is HttpRequestException error) {
                throw error;
            }

            return new HttpResponseMessage(HttpStatusCode.OK) {
                Content = reply switch {
                    HttpContent content => content,
                    byte[] bytes => new ByteArrayContent(bytes),
                    _ => new StringContent((string)reply)
                }
            };
        }
    }
}
