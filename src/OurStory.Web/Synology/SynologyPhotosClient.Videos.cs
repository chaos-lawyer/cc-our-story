// Licensed under the MIT License.
using System.Net.Http.Headers;
using System.Text.Json;

namespace OurStory.Web.Synology;

/// <summary>只在服务器内流转，缩略图凭据和文件名均不写入公开地址。</summary>
internal sealed record PersonalVideo(SynologyPhoto Photo, long Bytes, long? TakenAt) {
    public string Mime => Path.GetExtension(Photo.Name).ToLowerInvariant() switch {
        ".mp4" or ".m4v" => "video/mp4",
        ".mov" => "video/quicktime",
        ".webm" => "video/webm",
        _ => ""
    };
}

internal interface ISynologyVideoClient {
    Task<SynologyPage<PersonalVideo>> VideosAsync(SynologySession session, int offset, int limit, CancellationToken ct);
    Task VerifyVideoAsync(SynologySession session, PersonalVideo video, CancellationToken ct);
    Task<HttpResponseMessage> VideoStreamAsync(SynologySession session, PersonalVideo video, RangeHeaderValue? range, CancellationToken ct);
}

public sealed partial class SynologyPhotosClient : ISynologyVideoClient {
    // 个人空间视频筛选与原片接口参考 https://github.com/cmeans/mcp-synology/blob/main/docs/specs/photos-module-spec.md
    Task<SynologyPage<PersonalVideo>> ISynologyVideoClient.VideosAsync(
        SynologySession session, int offset, int limit, CancellationToken ct) {
        var form = Command("SYNO.Foto.Browse.Item", "list_with_filter", "2");
        form["item_type"] = "[-2]";
        form["additional"] = "[\"thumbnail\"]";
        form["sort_by"] = "\"takentime\"";
        form["sort_direction"] = "\"desc\"";
        return ListAsync(form, session, offset, limit, item => ParseVideo(session, item), ct);
    }

    private static PersonalVideo? ParseVideo(SynologySession session, JsonElement item) {
        if (!OwnedBy(session, item) || (Text(item, "type") is not ("video" or "movie") && Number(item, "type") != 1) ||
            Number(item, "id") is not > 0 || Text(item, "filename") is not { Length: > 0 and <= 512 } name ||
            Number(item, "filesize") is not long bytes || bytes < 12) return null;
        var thumbnail = Property(Property(item, "additional"), "thumbnail");
        if (Number(thumbnail, "unit_id") is not long unit || unit <= 0 ||
            Text(thumbnail, "cache_key") is not { Length: > 0 and <= 256 } key) return null;
        var photo = new SynologyPhoto(Id(item), name, key, ThumbnailId: unit);
        var video = new PersonalVideo(photo, bytes, Number(item, "time"));
        return video.Mime.Length > 0 ? video : null;
    }

    async Task ISynologyVideoClient.VerifyVideoAsync(SynologySession session, PersonalVideo video, CancellationToken ct) {
        // DSM 可能重用文件编号。每次核对个人归属、文件名、大小、时间和缩略图版本。
        if (video != ParseVideo(session, await ItemAsync(session, video.Photo, ct)))
            throw new SynologyException("原片已变化或无法访问，请从个人空间重新选择。");
    }

    Task<HttpResponseMessage> ISynologyVideoClient.VideoStreamAsync(
        SynologySession session, PersonalVideo video, RangeHeaderValue? range, CancellationToken ct) {
        var form = Command("SYNO.Foto.Download", "download", "1");
        form["item_id"] = JsonSerializer.Serialize(new[] { video.Photo.Id });
        form["force_download"] = "true";
        return OpenAsync(form, session, null, ct, range);
    }
}
