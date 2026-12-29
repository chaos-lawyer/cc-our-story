// Licensed under the MIT License.
namespace OurStory.Web.Synology;

public sealed record SynologySession(string Sid, string? SynoToken = null, string? UserId = null);
public sealed record SynologyAlbum(long Id, string Name, int? Count = null);
/// <summary>服务端的照片引用。SharedContext 可能含有相册分享标识，必须加密保存，不直接发送给浏览器。</summary>
public sealed record SynologyPhoto(
    long Id,
    string Name,
    string ThumbnailKey,
    long? AlbumId = null,
    long? ThumbnailId = null,
    string? SharedContext = null);
public sealed record SynologyPage<T>(IReadOnlyList<T> Items, bool HasMore, int? NextOffset = null);
public enum SynologySize { Thumb, Preview, Original }

/// <summary>Only expose a user-safe message. Never include DSM response data or secrets.</summary>
public sealed class SynologyException(string message, bool expired = false, bool offline = false, bool unconfirmed = false, bool denied = false) : Exception(message) {
    public bool Denied { get; } = denied;
    public bool Unconfirmed { get; } = unconfirmed;
    public bool Expired { get; } = expired;
    public bool Offline { get; } = offline;
}

public interface ISynologyPhotosClient {
    Task<SynologySession> LoginAsync(string account, string password, string? otp, CancellationToken cancellationToken);
    Task LogoutAsync(SynologySession session, CancellationToken cancellationToken);
    Task<SynologyPage<SynologyAlbum>> AlbumsAsync(SynologySession session, bool shared, int offset, int limit, CancellationToken cancellationToken);
    Task<SynologyPage<SynologyPhoto>> PhotosAsync(SynologySession session, long? albumId, int offset, int limit,
        CancellationToken cancellationToken, DateOnly? date = null);
    Task<string?> ValidateThumbnailAsync(SynologySession session, SynologyPhoto photo, CancellationToken ct) =>
        Task.FromResult<string?>(null);
    Task<(double Latitude, double Longitude)?> LocationAsync(SynologySession session, SynologyPhoto photo, CancellationToken ct) =>
        Task.FromResult<(double Latitude, double Longitude)?>(null);
    Task<SynologyImage> ImageAsync(SynologySession session, SynologyPhoto photo, SynologySize size, CancellationToken cancellationToken);
}
