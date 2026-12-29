// Licensed under the MIT License.
using Microsoft.Extensions.Caching.Memory;
using OurStory.Web.Synology;
using System.Security.Cryptography;
using System.Text;

namespace OurStory.Web.Infrastructure;

/// <summary>只保留内存中的小图。入口已检查日记访问权，每次复用前仍向同一 DSM 会话核对来源和版本。</summary>
public sealed class PrivatePhotoCache(int megabytes) : IDisposable {
    public static int Capacity(IConfiguration config) {
        var value = config["OURSTORY_PHOTO_CACHE_MB"];
        if (string.IsNullOrWhiteSpace(value)) return 64;
        return int.TryParse(value, out var capacity) ? Math.Clamp(capacity, 0, 500)
            : throw new InvalidOperationException("OURSTORY_PHOTO_CACHE_MB 应为整数，0 代表关闭缓存。");
    }

    private readonly MemoryCache? _cache = megabytes > 0
        ? new(new MemoryCacheOptions { SizeLimit = Math.Min(500, megabytes) * 1024L * 1024 })
        : null;

    public async Task<SynologyImage> ReadAsync(ISynologyPhotosClient client, SynologySession session,
        SynologyPhoto photo, SynologySize size, CancellationToken ct, bool picker = false) {
        if (_cache is null || size == SynologySize.Original || string.IsNullOrEmpty(photo.ThumbnailKey)) {
            return await client.ImageAsync(session, photo, size, ct);
        }

        var key = (Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(session.Sid))),
            session.UserId, photo, size, picker);
        if (_cache.TryGetValue(key, out SynologyImage? hit) && hit != null) {
            var version = await client.ValidateThumbnailAsync(session, photo, ct);
            if (version == photo.ThumbnailKey) {
                return hit;
            }
            _cache.Remove(key);
            return await client.ImageAsync(session, photo, size, ct);
        }

        var image = await client.ImageAsync(session, photo, size, ct);
        if (image.CacheBytes > 0) {
            var lifetime = picker ? TimeSpan.FromMinutes(10)
                : TimeSpan.FromHours(size == SynologySize.Thumb ? 24 : 6);
            _cache.Set(key, image, new MemoryCacheEntryOptions {
                Size = image.CacheBytes, AbsoluteExpirationRelativeToNow = lifetime
            });
        }
        return image;
    }

    public void Dispose() => _cache?.Dispose();
}
