// Copyright (c) 2026 Keeleycenc.
// Licensed under the MIT License.
// See LICENSE file in the project root for full license information.

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace OurStory.Services.Storage;

// 派生图只对本地目录有意义：OSS 那边交给它自己的图片处理参数
internal sealed class ThumbnailService(
    StoragePaths paths,
    IMemoryCache cache,
    ILogger<ThumbnailService> logger) : IThumbnailService {
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public async Task<string?> EnsureAsync(string objectKey, ImageVariant? variant = null, CancellationToken cancellationToken = default) {
        var wanted = variant ?? ImageVariant.Cover;
        var source = SourcePath(objectKey);
        if (source is null) {
            return null;
        }

        // 规格各占一个目录，连着原来的扩展名再加一层 .webp：
        // 不同格式的同名文件不会撞在一起
        var cached = Path.Combine(paths.ThumbnailsRoot, wanted.Name, Relative(objectKey) + ".webp");
        if (IsFresh(cached, source)) {
            return cached;
        }

        await Gate.WaitAsync(cancellationToken);

        try {
            if (IsFresh(cached, source)) {
                return cached;
            }

            _ = Directory.CreateDirectory(Path.GetDirectoryName(cached)!);

            using var codec = SKCodec.Create(source);
            using var encoded = codec is null ? null : Render(codec, wanted, cancellationToken);
            if (encoded is null) {
                return null;
            }

            cancellationToken.ThrowIfCancellationRequested();
            // 生成完再替换，避免并发请求读到还没写完的缓存。
            var temporary = cached + $".{Guid.NewGuid():N}.tmp";
            try {
                await File.WriteAllBytesAsync(temporary, encoded.ToArray(), cancellationToken);
                File.Move(temporary, cached, overwrite: true);
                return cached;
            } finally {
                File.Delete(temporary);
            }
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            logger.LogWarning(exception, "生成派生图失败：{ObjectKey}", objectKey);
            return null;
        } finally {
            _ = Gate.Release();
        }
    }

    public Task<ImageSize?> MeasureAsync(string objectKey, CancellationToken cancellationToken = default) {
        var source = SourcePath(objectKey);
        if (source is null) {
            return Task.FromResult<ImageSize?>(null);
        }

        var key = SizeCacheKey(objectKey);
        var stamp = File.GetLastWriteTimeUtc(source).Ticks;
        if (cache.TryGetValue<CachedImageSize>(key, out var hit) && hit is not null && hit.Stamp == stamp) {
            return Task.FromResult(hit.Size);
        }

        cancellationToken.ThrowIfCancellationRequested();
        ImageSize? size = null;
        try {
            using var codec = SKCodec.Create(source);
            size = codec is null ? null : OrientedSize(codec);
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            logger.LogWarning(exception, "读取图片尺寸失败：{ObjectKey}", objectKey);
        }

        _ = cache.Set(key, new CachedImageSize(stamp, size), TimeSpan.FromHours(12));
        return Task.FromResult(size);
    }

    public async Task ClearAsync(string objectKey, CancellationToken cancellationToken = default) {
        if (!ObjectKeyFactory.IsSafe(objectKey)) {
            return;
        }

        cache.Remove(SizeCacheKey(objectKey));
        await Gate.WaitAsync(cancellationToken);

        try {
            if (!Directory.Exists(paths.ThumbnailsRoot)) {
                return;
            }

            var relative = Relative(objectKey) + ".webp";
            foreach (var variant in Directory.EnumerateDirectories(paths.ThumbnailsRoot)) {
                var cached = Path.Combine(variant, relative);
                if (File.Exists(cached)) {
                    File.Delete(cached);
                }
            }
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            logger.LogWarning(exception, "清理图片派生缓存失败：{ObjectKey}", objectKey);
        } finally {
            _ = Gate.Release();
        }
    }

    internal static async Task<byte[]?> MakePrintAsync(Stream input, CancellationToken ct) {
        await Gate.WaitAsync(ct);
        try {
            using var codec = SKCodec.Create(input);
            if (codec == null || codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Webp))
                return null;
            var (width, height) = OrientedSize(codec);
            if (width <= 0 || height <= 0 || (long)width * height > 64000000) return null;
            var maxWidth = Math.Max(1, (int)(1600d * width / Math.Max(width, height)));
            using var result = Render(codec, new ImageVariant("family", maxWidth, 0, false), ct);
            return result?.ToArray();
        } finally {
            Gate.Release();
        }
    }

    private static bool Swapped(SKEncodedOrigin origin) =>
        origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;

    private static ImageSize OrientedSize(SKCodec codec) => Swapped(codec.EncodedOrigin)
        ? new ImageSize(codec.Info.Height, codec.Info.Width)
        : new ImageSize(codec.Info.Width, codec.Info.Height);

    private static SKData? Render(SKCodec codec, ImageVariant variant, CancellationToken cancellationToken) {
        var (width, height) = OrientedSize(codec);
        var scale = variant.Crop
            ? Math.Max((double)variant.Width / width, (double)variant.Height / height)
            : Math.Min(1, (double)variant.Width / width);
        var targetWidth = variant.Crop ? variant.Width : Math.Min(variant.Width, width);
        var targetHeight = variant.Crop ? variant.Height : Math.Max(1, (int)Math.Round(height * scale));

        // WebP 单边最长 16383 像素。优先使用解码器支持的缩小尺寸，限制单帧内存。
        var size = codec.GetScaledDimensions((float)Math.Min(1, scale));
        if (targetWidth > 16383 || targetHeight > 16383 || (long)size.Width * size.Height > 64 * 1024 * 1024) {
            return null;
        }

        using var pixels = new SKBitmap();
        if (!pixels.TryAllocPixels(new SKImageInfo(size.Width, size.Height))
            || codec.GetPixels(pixels.Info, pixels.GetPixels()) != SKCodecResult.Success) {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        pixels.SetImmutable();
        using var frame = SKImage.FromBitmap(pixels);
        using var output = new SKBitmap(targetWidth, targetHeight);
        using var canvas = new SKCanvas(output);
        canvas.Clear(SKColors.Transparent);
        canvas.Translate(targetWidth / 2f, targetHeight / 2f);
        Orient(canvas, codec.EncodedOrigin);

        // 只画第一帧。以中心为原点，封面溢出部分由目标画布裁掉。
        var drawWidth = variant.Crop ? (float)(width * scale) : targetWidth;
        var drawHeight = variant.Crop ? (float)(height * scale) : targetHeight;
        if (Swapped(codec.EncodedOrigin)) {
            (drawWidth, drawHeight) = (drawHeight, drawWidth);
        }

        var bounds = SKRect.Create(-drawWidth / 2, -drawHeight / 2, drawWidth, drawHeight);
        canvas.DrawImage(frame, bounds, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        return output.Encode(SKEncodedImageFormat.Webp, 80);
    }

    private static void Orient(SKCanvas canvas, SKEncodedOrigin origin) {
        if (origin is SKEncodedOrigin.TopRight or SKEncodedOrigin.BottomLeft or SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightBottom) {
            canvas.Scale(-1, 1);
        }

        canvas.RotateDegrees(origin switch {
            SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop => 90,
            SKEncodedOrigin.BottomLeft or SKEncodedOrigin.BottomRight => 180,
            SKEncodedOrigin.LeftBottom or SKEncodedOrigin.RightBottom => 270,
            _ => 0
        });
    }

    private string? SourcePath(string objectKey) {
        if (!ObjectKeyFactory.IsSafe(objectKey)) {
            return null;
        }

        var source = Path.Combine(paths.UploadsRoot, Relative(objectKey));
        return File.Exists(source) ? source : null;
    }

    private static string Relative(string objectKey) =>
        objectKey.Replace('\\', '/').Trim('/').Replace('/', Path.DirectorySeparatorChar);

    private static bool IsFresh(string cached, string source) =>
        File.Exists(cached) && File.GetLastWriteTimeUtc(cached) >= File.GetLastWriteTimeUtc(source);

    private static string SizeCacheKey(string objectKey) => $"image-size:{objectKey.Replace('\\', '/').Trim('/')}";

    private sealed record CachedImageSize(long Stamp, ImageSize? Size);
}

/// <summary>仅从解码后的像素制作独立的 WebP，不复制文件名、定位、原始字节和拍摄信息。</summary>
public static class FamilyCopy {
    public static Task<byte[]?> CreateAsync(Stream input, CancellationToken ct) => ThumbnailService.MakePrintAsync(input, ct);
}
