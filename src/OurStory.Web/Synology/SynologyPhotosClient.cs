// Licensed under the MIT License.

using Microsoft.Extensions.Caching.Memory;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OurStory.Web.Synology;

/// <summary>
/// DSM 7 登录及 Synology Photos 接口。每个请求单独带上当前用户的会话，
/// 不共享 Cookie，不使用公开分享页面，不更改分享权限。上传由独立接口显式调用。
/// </summary>
public sealed partial class SynologyPhotosClient(HttpClient client, IMemoryCache? cache = null) : ISynologyPhotosClient, ISynologyUploadClient {
    private const int Megabyte = 1024 * 1024;
    private const string InvalidReply = "群晖返回的格式无法识别，请检查 DSM 地址和 Synology Photos 版本。";
    private const string Expired = "群晖登录已失效，请在账号设置中重新登录。";

    public async Task<SynologySession> LoginAsync(string account, string password, string? otp, CancellationToken cancellationToken) {
        var form = Command("SYNO.API.Auth", "login", "6");
        form["account"] = account;
        form["passwd"] = password;
        form["format"] = "sid";
        form["enable_syno_token"] = "yes";
        if (!string.IsNullOrWhiteSpace(otp)) {
            form["otp_code"] = otp.Trim();
        }

        var login = await RequestJsonAsync(form, null, cancellationToken);
        var sid = Text(login, "sid");
        var token = Text(login, "synotoken");
        if (string.IsNullOrWhiteSpace(sid) || sid.Any(char.IsControl) || sid.Contains(';') || token?.Any(char.IsControl) == true) {
            throw new SynologyException(InvalidReply);
        }

        // DSM 登录成功不表示有权使用 Photos。
        var session = new SynologySession(sid, token);
        try {
            var me = await RequestJsonAsync(Command("SYNO.Foto.UserInfo", "me", "1"), session, cancellationToken);
            if (Property(me, "enabled").ValueKind == JsonValueKind.False) {
                throw new SynologyException("此群晖账号未启用 Synology Photos。");
            }

            var id = Number(me, "id") ?? Number(me, "user_id") ?? Number(me, "uid");
            if (id is not > 0) {
                throw new SynologyException(InvalidReply);
            }

            return session with { UserId = id.Value.ToString(CultureInfo.InvariantCulture) };
        } catch {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try {
                await LogoutAsync(session, cleanup.Token);
            } catch (Exception error) when (error is SynologyException or OperationCanceledException) {
                // 保留首次失败原因。未绑定的会话不会写入本地存储。
            }

            throw;
        }
    }

    public async Task LogoutAsync(SynologySession session, CancellationToken cancellationToken) =>
        _ = await RequestJsonAsync(Command("SYNO.API.Auth", "logout", "6"), session, cancellationToken);

    public async Task<SynologyPage<SynologyAlbum>> AlbumsAsync(
        SynologySession session, bool shared, int offset, int limit, CancellationToken cancellationToken) {
        // “与我共享”来自个人空间的收到邀请列表，和 FotoTeam 的共享空间无关。
        var form = shared
            ? Command("SYNO.Foto.Sharing.Misc", "list_shared_with_me_album", "2")
            : Command("SYNO.Foto.Browse.Album", "list", "2");
        if (shared) {
            form["additional"] = "[\"sharing_info\"]";
        }

        return await ListAsync<SynologyAlbum>(form, session, offset, limit, album => {
            var id = Id(album);
            var name = Text(album, "name") ?? Text(album, "album_name") ?? $"相册 {id}";
            var count = Number(album, "item_count");
            if (shared && cache is not null) {
                var passphrase = Text(album, "passphrase");
                if (string.IsNullOrWhiteSpace(passphrase)) {
                    passphrase = Text(Property(Property(album, "additional"), "sharing_info"), "passphrase")
                        ?? Text(Property(album, "sharing_info"), "passphrase");
                }

                var key = AlbumKey(session, id);
                if (!string.IsNullOrWhiteSpace(passphrase)) {
                    _ = cache.Set(key, passphrase, TimeSpan.FromHours(2));
                } else {
                    cache.Remove(key);
                }
            }

            return new SynologyAlbum(id, name, count is >= 0 and <= int.MaxValue ? (int)count : null);
        }, cancellationToken);
    }

    public async Task<SynologyPage<SynologyPhoto>> PhotosAsync(
        SynologySession session, long? albumId, int offset, int limit, CancellationToken cancellationToken, DateOnly? date = null) {
        var form = Command("SYNO.Foto.Browse.Item", date.HasValue ? "list_with_filter" : "list", "2");
        if (date is { } day) {
            if (albumId.HasValue) {
                throw new SynologyException("请在个人照片中按日期查找。");
            }
            // Photos 将拍摄地的本地钟表时间直接编码为 Unix 秒。日期已是站点日历日，
            // 不能再减一次时区偏移，否则同一天的早晚照片会被筛掉。
            var start = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeSeconds();
            form["time"] = JsonSerializer.Serialize(new[] { new { start_time = start, end_time = start + 86399 } });
            form["item_type"] = "[-1]";
        }
        form["additional"] = "[\"thumbnail\"]";
        form["sort_by"] = "\"takentime\"";
        form["sort_direction"] = "\"desc\"";

        // 分享标识仅来自本次登录收到的邀请，不能由前端指定。DSM 在每次取图时校验权限。
        var context = albumId is long id ? cache?.Get<string>(AlbumKey(session, id)) : null;
        SetAlbum(form, albumId, context);
        return await ListAsync<SynologyPhoto>(form, session, offset, limit, item => {
            if (Text(item, "type") is "video" or "movie" || Number(item, "type") == 1) {
                return null;
            }

            var photoId = Id(item);
            var thumbnail = Property(Property(item, "additional"), "thumbnail");
            return new SynologyPhoto(
                photoId,
                Text(item, "filename") ?? $"照片 {photoId}",
                Text(thumbnail, "cache_key") ?? string.Empty,
                albumId,
                Number(thumbnail, "unit_id"),
                context);
        }, cancellationToken);
    }

    public async Task<SynologyImage> ImageAsync(
        SynologySession session, SynologyPhoto photo, SynologySize size, CancellationToken cancellationToken) {
        var original = size == SynologySize.Original;
        var form = original
            ? Command("SYNO.Foto.Download", "download", "1")
            : Command("SYNO.Foto.Thumbnail", "get", "2");
        if (original) {
            form["item_id"] = JsonSerializer.Serialize(new[] { photo.Id });
            form["force_download"] = "true";
        } else {
            if (photo.ThumbnailId is null or <= 0) {
                photo = await WithThumbnailAsync(session, photo, cancellationToken);
            }
            form["id"] = photo.ThumbnailId!.Value.ToString(CultureInfo.InvariantCulture);
            form["type"] = "\"unit\"";
            form["size"] = size == SynologySize.Thumb ? "\"m\"" : "\"xl\"";
            if (photo.ThumbnailKey.Length > 0) {
                form["cache_key"] = JsonSerializer.Serialize(photo.ThumbnailKey);
            }
        }

        SetAlbum(form, photo.AlbumId, photo.SharedContext);
        if (original) {
            return await OpenOriginalAsync(form, session, cancellationToken);
        }

        var maximum = size == SynologySize.Thumb ? 2 : 8;
        var bytes = await PostAsync(form, session, maximum * Megabyte, cancellationToken);

        // DSM 可能返回 HTTP 200 + JSON 错误，或以 octet-stream 提供原图。
        // 只允许可直接展示的光栅图，不能把登录页、SVG 或 ZIP 当成站内资源输出。
        if (ImageType(bytes) is { } mime) {
            return new SynologyImage(bytes, mime);
        }

        if (bytes.AsSpan().TrimStart(" \r\n\t"u8).StartsWith("{"u8)) {
            _ = ReadReply(bytes, form["method"]);
        }

        throw new SynologyException("暂时无法查看这张照片，请确认格式、缩略图和相册权限。");
    }

    private async Task<SynologyImage> OpenOriginalAsync(
        Dictionary<string, string> form, SynologySession session, CancellationToken ct) {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        HttpResponseMessage? response = null;
        try {
            response = await OpenAsync(form, session, null, timeout.Token);
            var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            var prefix = new byte[12];
            var read = await stream.ReadAtLeastAsync(prefix, prefix.Length, false, timeout.Token);
            if (ImageType(prefix.AsSpan(0, read)) is { } mime) {
                // 只把文件头和响应所有权交给结果，原图不进入内存缓冲区或站点磁盘。
                var result = new SynologyImage(prefix[..read], mime) { Original = response };
                response = null;
                return result;
            }

            // 有些套件会以 200 返回会话过期的 JSON，不能将过期误判为原图不可下载。
            if (prefix.AsSpan(0, read).TrimStart(" \r\n\t"u8).StartsWith("{"u8)) {
                var error = new byte[16 * 1024];
                prefix.AsSpan(0, read).CopyTo(error);
                var rest = error.AsMemory(read);
                var total = read + await stream.ReadAtLeastAsync(rest, rest.Length, false, timeout.Token);
                _ = ReadReply(error[..total], form["method"]);
            }

            throw new SynologyException("此照片无法直接查看原图。");
        } catch (OperationCanceledException) when (!ct.IsCancellationRequested) {
            throw new SynologyException("群晖响应超时，请稍后重试。");
        } catch (Exception error) when (error is HttpRequestException or IOException) {
            throw new SynologyException("无法读取群晖原图。");
        } finally {
            response?.Dispose();
        }
    }

    private async Task<JsonElement> ItemAsync(SynologySession session, SynologyPhoto photo, CancellationToken ct,
        bool includeGps = false) {
        var get = Command("SYNO.Foto.Browse.Item", "get", "2");
        get["id"] = JsonSerializer.Serialize(new[] { photo.Id });
        get["additional"] = includeGps ? "[\"thumbnail\",\"gps\"]" : "[\"thumbnail\"]";
        SetAlbum(get, photo.AlbumId, photo.SharedContext);
        var rows = Property(await RequestJsonAsync(get, session, ct), "list");
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > 1 ||
            (rows.GetArrayLength() == 1 && Number(rows[0], "id") != photo.Id)) {
            throw new SynologyException(InvalidReply);
        }
        return rows.GetArrayLength() == 1 ? rows[0] : default;
    }

    public async Task<string?> ValidateThumbnailAsync(SynologySession session, SynologyPhoto photo, CancellationToken ct) {
        if (photo.ThumbnailId is not > 0) {
            return null;
        }
        var item = await ItemAsync(session, photo, ct);
        var thumbnail = Property(Property(item, "additional"), "thumbnail");
        var key = Text(thumbnail, "cache_key");
        return Number(thumbnail, "unit_id") == photo.ThumbnailId && !string.IsNullOrWhiteSpace(key) ? key : null;
    }

    // 刚上传时可能只有文件 ID。缩略图 ID 属于另一套编号，不能直接拿文件 ID 代替。
    private async Task<SynologyPhoto> WithThumbnailAsync(SynologySession session, SynologyPhoto photo, CancellationToken ct) {
        var thumbnail = Property(Property(await ItemAsync(session, photo, ct), "additional"), "thumbnail");
        if (Number(thumbnail, "unit_id") is > 0 and var unitId) {
            return photo with { ThumbnailId = unitId, ThumbnailKey = Text(thumbnail, "cache_key") ?? string.Empty };
        }

        throw new SynologyException("群晖尚未提供这张照片的预览，请稍后再试。");
    }

    private static string? ImageType(ReadOnlySpan<byte> bytes) {
        if (bytes is [0xff, 0xd8, 0xff, ..]) { return "image/jpeg"; }
        if (bytes is [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, ..]) { return "image/png"; }
        if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8)) { return "image/gif"; }
        if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8)) { return "image/webp"; }
        if (bytes.Length >= 12 && bytes[4..].StartsWith("ftypavif"u8)) { return "image/avif"; }
        return null;
    }

    private static void SetAlbum(Dictionary<string, string> form, long? albumId, string? context) {
        if (!string.IsNullOrEmpty(context)) {
            form["passphrase"] = JsonSerializer.Serialize(context);
        } else if (albumId.HasValue) {
            form["album_id"] = albumId.Value.ToString(CultureInfo.InvariantCulture);
        }
    }

    private static (string, long) AlbumKey(SynologySession session, long id) =>
        (Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(session.Sid))), id);

    private async Task<SynologyPage<T>> ListAsync<T>(
        Dictionary<string, string> form, SynologySession session, int offset, int limit,
        Func<JsonElement, T?> convert, CancellationToken cancellationToken) where T : class {
        if (limit is < 1 or > 999 || offset < 0 || offset > int.MaxValue - limit) {
            throw new SynologyException("分页参数无效。");
        }

        form["offset"] = offset.ToString(CultureInfo.InvariantCulture);
        form["limit"] = (limit + 1).ToString(CultureInfo.InvariantCulture);
        var data = await RequestJsonAsync(form, session, cancellationToken);
        var list = Property(data, "list");
        if (list.ValueKind != JsonValueKind.Array) {
            throw new SynologyException(InvalidReply);
        }

        // DSM 的相册列表可能混排视频。翻页依据 NAS 返回的原始行数，以免重复或漏图。
        var items = list.EnumerateArray().Take(limit).Select(convert).OfType<T>().ToList();
        var more = list.GetArrayLength() > limit;
        return new SynologyPage<T>(items, more, more ? offset + limit : null);
    }

    private static Dictionary<string, string> Command(string api, string method, string version) =>
        new() { ["api"] = api, ["method"] = method, ["version"] = version };

    private async Task<JsonElement> RequestJsonAsync(
        Dictionary<string, string> form, SynologySession? session, CancellationToken cancellationToken, int? expectedError = null) =>
        ReadReply(await PostAsync(form, session, 2 * Megabyte, cancellationToken), form["method"], expectedError);

    private async Task<HttpResponseMessage> OpenAsync(Dictionary<string, string> form, SynologySession? session,
        Func<Dictionary<string, string>, HttpContent>? multipart, CancellationToken ct,
        System.Net.Http.Headers.RangeHeaderValue? range = null) {
        using var request = new HttpRequestMessage(HttpMethod.Post, "webapi/entry.cgi");
        request.Headers.Range = range;
        if (session is not null) {
            form["_sid"] = session.Sid;
            request.Headers.Add("Cookie", $"id={session.Sid}");
            if (!string.IsNullOrEmpty(session.SynoToken)) {
                request.Headers.Add("X-SYNO-TOKEN", session.SynoToken);
                form["SynoToken"] = session.SynoToken;
            }
        }

        request.Content = multipart is null ? new FormUrlEncodedContent(form) : multipart(form);
        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.IsSuccessStatusCode) {
            return response;
        }

        var status = response.StatusCode;
        response.Dispose();
        throw status == HttpStatusCode.Unauthorized && session is not null
            ? new SynologyException(Expired, expired: true)
            : new SynologyException("群晖请求失败，请检查 DSM 地址和应用权限。", offline: (int)status >= 500);
    }

    private async Task<byte[]> PostAsync(
        Dictionary<string, string> form, SynologySession? session, int maximum, CancellationToken cancellationToken,
        Func<Dictionary<string, string>, HttpContent>? multipart = null) {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(multipart is null ? 30 : 90));
        try {
            using var response = await OpenAsync(form, session, multipart, timeout.Token);
            if (response.Content.Headers.ContentLength > maximum) {
                throw new SynologyException("群晖返回的数据过大。");
            }

            await response.Content.LoadIntoBufferAsync(maximum, timeout.Token);
            return await response.Content.ReadAsByteArrayAsync(timeout.Token);
        } catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
            throw new SynologyException("群晖响应超时，请稍后重试。", offline: true);
        } catch (Exception error) when (error is HttpRequestException or IOException) {
            throw new SynologyException("无法连接群晖，请检查网络和 HTTPS 证书。", offline: true);
        }
    }

    private static JsonElement ReadReply(byte[] bytes, string method, int? expectedError = null) {
        var malformed = method == "upload_to_folder" ? UnconfirmedUpload : InvalidReply;
        JsonElement root;
        try {
            root = JsonSerializer.Deserialize<JsonElement>(bytes);
        } catch (JsonException) {
            throw new SynologyException(malformed);
        }

        if (Property(root, "success").ValueKind is not (JsonValueKind.True or JsonValueKind.False)) {
            throw new SynologyException(malformed);
        }

        if (Property(root, "success").ValueKind != JsonValueKind.True) {
            var code = Number(Property(root, "error"), "code");
            if (expectedError.HasValue && code == expectedError) {
                return default;
            }

            throw code switch {
                106 or 107 or 119 or 150 => new SynologyException(Expired, expired: true),
                102 or 103 or 104 => new SynologyException("请确认已安装兼容的 Synology Photos 套件。"),
                105 or 160 or 402 => new SynologyException("此群晖账号没有访问权限。", denied: true),
                403 or 406 when method == "login" => new SynologyException("请输入群晖两步验证的动态验证码。"),
                404 when method == "login" => new SynologyException("群晖动态验证码无效，请重新输入。"),
                400 or 401 when method == "login" => new SynologyException("群晖账号或密码错误，或账号已停用。"),
                408 or 409 or 410 when method == "login" => new SynologyException("请先在 DSM 更新密码，再重新登录。"),
                407 when method == "login" => new SynologyException("群晖已暂时封锁登录，请稍后重试。"),
                602 => new SynologyException("请先在群晖启用个人空间。"),
                620 when method == "upload_to_folder" => new SynologyException("群晖不支持这种文件格式。"),
                621 when method == "upload_to_folder" => new SynologyException("群晖找不到上传目录，请检查个人空间。"),
                _ => new SynologyException("群晖请求未成功，请检查 Synology Photos 及相册权限。")
            };
        }

        var data = Property(root, "data");
        if (method != "logout" && data.ValueKind != JsonValueKind.Object) {
            throw new SynologyException(malformed);
        }

        return data;
    }

    private static long Id(JsonElement row) => Number(row, "id") is > 0 and var id ? id : throw new SynologyException(InvalidReply);

    private static JsonElement Property(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) ? value : default;

    private static string? Text(JsonElement obj, string name) =>
        Property(obj, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static long? Number(JsonElement obj, string name) =>
        long.TryParse(Property(obj, name).ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
}
