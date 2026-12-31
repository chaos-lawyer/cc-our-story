// Licensed under the MIT License.
using System.Buffers.Binary;
using System.Security.Cryptography;
using SkiaSharp;

namespace OurStory.Web.Infrastructure;

public sealed record StickerImage(byte[] Poster, byte[]? Animation, string Digest);

/// <summary>解码后只写入像素和有限的播放时间，原始文件和元数据均不留存。</summary>
public static class StickerImages {
    public const int MaxBytes = 8 * 1024 * 1024;
    private const string Failed = "无法完整解码这张表情，请换一张图片或重新导出。";
    private const int Edge = 512;

    public static StickerImage Encode(byte[] raw, string extension, CancellationToken ct,
        byte[]? poster = null, string? posterExtension = null, bool stillOnly = false, bool crop = false) {
        using var codec = Open(raw, extension);
        var frames = stillOnly ? 1 : codec.FrameCount;
        if (frames > 80 || (long)codec.Info.Width * codec.Info.Height * Math.Max(frames, 1) > 24_000_000)
            throw new InvalidDataException("表情最多 80 帧，累计画布不能超过 2400 万像素。也可选择只保留静态图。");
        if (!stillOnly && codec.EncodedFormat == SKEncodedImageFormat.Png && raw.AsSpan().IndexOf("acTL"u8) >= 0)
            throw new InvalidDataException("动态 PNG 请转为 WebP 或 GIF，或选择仅用首帧。");
        if (crop && frames > 1) throw new InvalidDataException("动图保留完整画面。请取消正方形裁切后再试。");
        ct.ThrowIfCancellationRequested();
        using var pixels = new SKBitmap(codec.Info.Width, codec.Info.Height);
        var first = Frame(codec, pixels, 0, crop);
        byte[]? animation = null;
        if (frames > 1) {
            var info = codec.FrameInfo;
            if (info.Length != frames || info.Sum(f => (long)Math.Max(10, f.Duration)) > 5000)
                throw new InvalidDataException("每轮动画最长 5 秒，请缩短后重试，或选择仅用首帧。");
            var size = Target(pixels.Width, pixels.Height);
            using var movie = new MemoryStream();
            using var writer = new BinaryWriter(movie);
            // Skia 逐帧输出独立 WebP。用 ANMF 封装完整画布，禁止与上一帧混合。
            writer.Write("RIFF"u8);
            writer.Write(0);
            writer.Write("WEBPVP8X"u8);
            writer.Write(10);
            writer.Write(0x12);
            Size(writer, size);
            writer.Write("ANIM"u8);
            writer.Write(6);
            writer.Write(0);
            writer.Write((ushort)2);
            for (var i = 0; i < frames; i++) {
                ct.ThrowIfCancellationRequested();
                var bytes = i == 0 ? first : Frame(codec, pixels, i, false);
                var chunks = bytes.AsSpan(12);
                // 静态编码器有透明度时在 ALPH + VP8 前加 VP8X。动画只保留帧内的像素块。
                if (chunks.StartsWith("VP8X"u8)) chunks = chunks[18..];
                writer.Write("ANMF"u8);
                writer.Write(16 + chunks.Length);
                writer.Write(0);
                writer.Write((ushort)0);
                Size(writer, size);
                U24(writer, Math.Max(10, info[i].Duration));
                writer.Write((byte)2);
                writer.Write(chunks);
                if (movie.Length > MaxBytes) throw new InvalidDataException("动画转码后超过 8 MiB。请缩小尺寸或选择仅用首帧。");
            }
            animation = movie.ToArray();
            BinaryPrimitives.WriteInt32LittleEndian(animation.AsSpan(4), animation.Length - 8);
            using var verify = Open(animation, "webp");
            if (verify.FrameCount != frames) throw new InvalidDataException("无法保留完整动画，请重新导出或改用首帧。");
        }

        if (poster is not null) {
            using var cover = Open(poster, posterExtension ?? "");
            if (cover.FrameCount > 1 || cover.EncodedFormat == SKEncodedImageFormat.Png && poster.AsSpan().IndexOf("acTL"u8) >= 0)
                throw new InvalidDataException("封面必须是静态图片。");
            using var bitmap = new SKBitmap(cover.Info.Width, cover.Info.Height);
            first = Frame(cover, bitmap, 0, crop);
        }
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        digest.AppendData(first);
        if (animation != null) digest.AppendData(animation);
        return new StickerImage(first, animation, Convert.ToHexString(digest.GetHashAndReset()));
    }

    private static SKCodec Open(byte[] raw, string extension) {
        if (raw.Length is < 12 or > MaxBytes) throw new InvalidDataException("每张图片最大 8 MiB。");
        var expected = extension.TrimStart('.').ToLowerInvariant() switch {
            "jpg" or "jpeg" => "jpg", "webp" => "webp", "png" => "png", "gif" => "gif",
            _ => throw new InvalidDataException("支持 PNG、JPG、GIF、WebP 或 .ccstickers.zip。")
        };
        try {
            if (AvatarImages.OriginalExtension(raw) != expected) throw new InvalidDataException(Failed);
        } catch (InvalidDataException) { throw new InvalidDataException(Failed); }
        var codec = SKCodec.Create(new MemoryStream(raw, writable: false)) ?? throw new InvalidDataException(Failed);
        if (codec.Info.Width is < 1 or > 4096 || codec.Info.Height is < 1 or > 4096 ||
            (long)codec.Info.Width * codec.Info.Height > 12_000_000) {
            codec.Dispose();
            throw new InvalidDataException("每张图片最长边 4096 像素，最多 1200 万像素。");
        }
        return codec;
    }

    private static SKSizeI Target(int w, int h) {
        var scale = Math.Min(1d, Edge / (double)Math.Max(w, h));
        return new(Math.Max(1, (int)Math.Round(w * scale)), Math.Max(1, (int)Math.Round(h * scale)));
    }

    private static byte[] Frame(SKCodec codec, SKBitmap source, int index, bool crop) {
        source.Erase(SKColors.Transparent);
        if (codec.GetPixels(source.Info, source.GetPixels(), new SKCodecOptions(index)) != SKCodecResult.Success)
            throw new InvalidDataException(Failed);
        var w = source.Width;
        var h = source.Height;
        var side = Math.Min(w, h);
        var area = crop ? SKRect.Create((w - side) / 2f, (h - side) / 2f, side, side) : SKRect.Create(w, h);
        var size = Target((int)area.Width, (int)area.Height);
        using var result = new SKBitmap(size.Width, size.Height);
        using (var canvas = new SKCanvas(result)) {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawBitmap(source, area, SKRect.Create(size.Width, size.Height),
                new SKSamplingOptions(SKFilterMode.Linear), null);
        }
        using var pixels = result.PeekPixels();
        using var data = pixels.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossy, 90));
        return data?.ToArray() ?? throw new InvalidDataException(Failed);
    }

    private static void U24(BinaryWriter writer, int value) {
        writer.Write((ushort)value);
        writer.Write((byte)(value >> 16));
    }

    private static void Size(BinaryWriter writer, SKSizeI size) {
        U24(writer, size.Width - 1);
        U24(writer, size.Height - 1);
    }
}
