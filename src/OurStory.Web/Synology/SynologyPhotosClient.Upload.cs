// Licensed under the MIT License.
using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;

namespace OurStory.Web.Synology;

public sealed partial class SynologyPhotosClient {
    private const string UnconfirmedUpload = "未能确认上传结果，请先检查群晖个人空间中的 PhotoLibrary/OurStory，避免重复上传。";
    private const string UnconfirmedAlbum = "照片已上传到个人空间，但未能确认加入相册。请在群晖中检查，无需再次上传。";

    public Task<SynologyPage<SynologyAlbum>> UploadAlbumsAsync(
        SynologySession session, int offset, int limit, CancellationToken cancellationToken) {
        var form = Command("SYNO.Foto.Browse.Album", "list", "2");
        form["additional"] = "[\"sharing_info\"]";
        return ListAsync(form, session, offset, limit, album => UploadAlbum(session, album), cancellationToken);
    }

    private static SynologyAlbum? UploadAlbum(SynologySession session, JsonElement album) {
        if (!CanAdd(session, album) || Number(album, "id") is not > 0) {
            return null;
        }
        var id = Id(album);
        var count = Number(album, "item_count");
        return new SynologyAlbum(id, Text(album, "name") ?? $"相册 {id}",
            count is >= 0 and <= int.MaxValue ? (int)count : null);
    }

    public async Task<bool> UploadedItemExistsAsync(SynologySession session, SynologyPhoto photo, CancellationToken ct) {
        var item = await ItemAsync(session, photo, ct);
        if (item.ValueKind == JsonValueKind.Undefined) {
            return false;
        }
        if (!OwnedBy(session, item)) {
            throw new SynologyException("无法确认上次上传的照片归属，请先在个人空间核对。");
        }
        return true;
    }

    public async Task<SynologyUploadResult> UploadAsync(
        SynologySession session, string fileName, byte[] bytes, long? albumId, DateOnly uploadDate, CancellationToken cancellationToken) {
        // 文件名由网站生成，禁止将浏览器提供的路径或控制字符带进 DSM 表单。
        if (string.IsNullOrWhiteSpace(fileName) || fileName.StartsWith('.') ||
            fileName.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_')) ||
            bytes.Length is 0 or > 20 * Megabyte) {
            throw new SynologyException("请检查上传的文件名和图片大小。");
        }

        if (albumId is long target && await UploadAlbumAsync(session, target, cancellationToken) is null) {
            throw new SynologyException("只能上传到自己未分享的手动相册，请重新选择。");
        }

        var path = FormattableString.Invariant($"/PhotoLibrary/OurStory/{uploadDate:yyyy}/{uploadDate:MM}");
        var folder = await PersonalFolderAsync(session, path, cancellationToken);
        var form = Command("SYNO.Foto.Upload.Item", "upload_to_folder", "1");
        form["target_folder_id"] = folder.ToString(CultureInfo.InvariantCulture);
        form["duplicate"] = "\"rename\"";
        form["mtime"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        form["name"] = JsonSerializer.Serialize(fileName);

        byte[] reply;
        try {
            // 网络中断后无法判断 DSM 是否已落盘，绝不自动重发。
            reply = await PostAsync(form, session, Megabyte, cancellationToken, fields => Multipart(fields, fileName, bytes));
        } catch (SynologyException error) when (!error.Expired) {
            throw new SynologyException(UnconfirmedUpload, unconfirmed: true);
        }

        JsonElement data;
        try {
            data = ReadReply(reply, "upload_to_folder");
        } catch (SynologyException error) when (error.Message == UnconfirmedUpload) {
            // 即使响应无法解析，原图也可能已写入。禁止把不确定的结果当作可安全重试。
            throw new SynologyException(UnconfirmedUpload, unconfirmed: true);
        }
        var action = Text(data, "action");
        if (action == "ignore") {
            // DSM 在跳过重名文件时返回的是原有照片的编号，不能将其关联到日记。
            throw new SynologyException("群晖跳过了同名文件，本次未上传照片。");
        }

        if (action is not ("new" or "rename")) {
            throw new SynologyException(UnconfirmedUpload, unconfirmed: true);
        }

        if (action == "rename" || Number(data, "id") is not > 0) {
            return new(null, albumId.HasValue ? "照片已保存，但未加入相册。请在群晖完成索引后手动选择。" : null);
        }

        var photo = new SynologyPhoto(Id(data), fileName, string.Empty, ThumbnailId: Number(data, "unit_id"));
        if (albumId is not long album) {
            return new(photo);
        }

        // 文件上传和加入相册是两次独立写入。后者失败时保留新照片，绝不删图回滚。
        try {
            if (await UploadAlbumAsync(session, album, cancellationToken) is null) {
                return new(photo, "照片已上传到个人空间。相册状态已改变，未加入该相册。");
            }

            var add = Command("SYNO.Foto.Browse.NormalAlbum", "add_item", "1");
            add["id"] = album.ToString(CultureInfo.InvariantCulture);
            add["item"] = JsonSerializer.Serialize(new[] { photo.Id });
            var result = await RequestJsonAsync(add, session, cancellationToken);
            var errors = Property(result, "error_list");
            if (errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() == 0
                && await ContainsAsync(session, album, photo.Id, cancellationToken)) {
                return new(photo);
            }
        } catch (SynologyException) {
            // 保留第一次写入的结果，即使第二次写入或回读失败。
        }

        return new(photo, UnconfirmedAlbum);
    }

    private static MultipartFormDataContent Multipart(Dictionary<string, string> fields, string fileName, byte[] bytes) {
        var form = new MultipartFormDataContent();
        foreach (var (name, value) in fields) {
            var field = new StringContent(value);
            field.Headers.ContentType = null;
            form.Add(field, $"\"{name}\"");
        }

        var image = new ByteArrayContent(bytes);
        image.Headers.ContentType = new MediaTypeHeaderValue(ImageType(bytes) ?? "application/octet-stream");
        image.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data") {
            Name = "\"file\"",
            FileName = $"\"{fileName}\""
        };
        form.Add(image);
        return form;
    }

    private static bool OwnedBy(SynologySession session, JsonElement entity) =>
        Number(entity, "owner_user_id") is > 0 and var owner && owner.ToString(CultureInfo.InvariantCulture) == session.UserId;

    private async Task<long> PersonalFolderAsync(SynologySession session, string path, CancellationToken ct) {
        var get = Command("SYNO.Foto.Browse.Folder", "get", "2");
        if (path == "/") {
            get["id"] = "0";
        } else {
            get["name"] = JsonSerializer.Serialize(path);
        }

        var data = await RequestJsonAsync(get, session, ct, expectedError: 642);
        if (data.ValueKind == JsonValueKind.Undefined && path != "/") {
            var slash = path.LastIndexOf('/');
            var parent = await PersonalFolderAsync(session, slash == 0 ? "/" : path[..slash], ct);
            var create = Command("SYNO.Foto.Browse.Folder", "create", "1");
            create["name"] = JsonSerializer.Serialize(path[(slash + 1)..]);
            create["target_id"] = parent.ToString(CultureInfo.InvariantCulture);
            data = await RequestJsonAsync(create, session, ct, expectedError: 641);
            if (data.ValueKind == JsonValueKind.Undefined) {
                // 另一个并发上传先创建了目录。按完整路径重新查询并验证一次。
                data = await RequestJsonAsync(get, session, ct);
            }
        }

        var folder = Property(data, "folder");
        if (!OwnedBy(session, folder) || Text(folder, "name") != path || Property(folder, "shared").ValueKind == JsonValueKind.True) {
            throw new SynologyException("无法确认群晖个人空间的上传目录，已停止上传。");
        }

        return Id(folder);
    }

    // 在群晖中，已邀请指定用户的相册也可能标为 private。须同时确认无邀请、无分享链接。
    private static bool CanAdd(SynologySession session, JsonElement album) {
        var sharing = Property(Property(album, "additional"), "sharing_info");
        var grants = Property(sharing, "permission");
        return OwnedBy(session, album) && Text(album, "type") == "normal"
            && Property(album, "shared").ValueKind == JsonValueKind.False
            && Property(album, "temporary_shared").ValueKind == JsonValueKind.False
            && Property(album, "freeze_album").ValueKind != JsonValueKind.True
            && Text(album, "passphrase") == "" && Text(sharing, "privacy_type") == "private"
            && Text(sharing, "passphrase") == "" && Text(sharing, "sharing_link") == ""
            && grants.ValueKind == JsonValueKind.Array && grants.GetArrayLength() == 0;
    }

    public async Task<SynologyAlbum?> UploadAlbumAsync(SynologySession session, long albumId, CancellationToken ct) {
        if (albumId <= 0) {
            return null;
        }

        var get = Command("SYNO.Foto.Browse.Album", "get", "1");
        get["id"] = JsonSerializer.Serialize(new[] { albumId });
        get["additional"] = "[\"sharing_info\"]";
        var list = Property(await RequestJsonAsync(get, session, ct), "list");
        return list.ValueKind == JsonValueKind.Array && list.GetArrayLength() == 1
            && Number(list[0], "id") == albumId ? UploadAlbum(session, list[0]) : null;
    }

    // add_item 即使没有添加也可能返回空 error_list。限制回读规模，避免大相册拖住上传。
    private async Task<bool> ContainsAsync(SynologySession session, long albumId, long photoId, CancellationToken ct) {
        var list = Command("SYNO.Foto.Browse.Item", "list", "2");
        list["album_id"] = albumId.ToString(CultureInfo.InvariantCulture);
        const int pageSize = 200;
        list["limit"] = pageSize.ToString(CultureInfo.InvariantCulture);
        for (var offset = 0; offset < 1000; offset += pageSize) {
            list["offset"] = offset.ToString(CultureInfo.InvariantCulture);
            var items = Property(await RequestJsonAsync(list, session, ct), "list");
            if (items.ValueKind != JsonValueKind.Array) {
                return false;
            }

            if (items.EnumerateArray().Any(item => Number(item, "id") == photoId)) {
                return true;
            }

            if (items.GetArrayLength() < pageSize) {
                break;
            }
        }

        return false;
    }
}
