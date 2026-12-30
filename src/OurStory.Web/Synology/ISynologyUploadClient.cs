// Licensed under the MIT License.
namespace OurStory.Web.Synology;

/// <summary>Photo 为空时，群晖已确认保存但尚无可用引用。Warning 用于提示上传后的部分成功。</summary>
public sealed record SynologyUploadResult(SynologyPhoto? Photo, string? Warning = null);

/// <summary>显式上传到个人空间的 PhotoLibrary/OurStory/年/月 文件夹，可选加入自己的未分享手动相册。</summary>
public interface ISynologyUploadClient {
    Task<SynologyPage<SynologyAlbum>> UploadAlbumsAsync(
        SynologySession session, int offset, int limit, CancellationToken cancellationToken);
    Task<SynologyAlbum?> UploadAlbumAsync(SynologySession session, long albumId, CancellationToken ct);
    Task<SynologyUploadResult> UploadAsync(
        SynologySession session, string fileName, byte[] bytes, long? albumId, DateOnly uploadDate, CancellationToken cancellationToken);
    Task<bool> UploadedItemExistsAsync(SynologySession session, SynologyPhoto photo, CancellationToken ct);
}
