// Licensed under the MIT License.
using SkiaSharp;
using System.Buffers.Binary;

namespace OurStory.Web.Infrastructure;

/// <summary>公开头像只用重新绘制的圆形裁剪图。原件另行校验，供用户存入自己的 Photos。</summary>
public static class AvatarImages {
    public const int MaxOriginalBytes = 20 * 1024 * 1024;
    public const int MaxCropBytes = 3 * 1024 * 1024;
    private const int Side = 512;
    private const string InvalidCrop = "请重新裁剪头像，裁剪图应为 512×512 的 PNG 图片。";
    private const string InvalidPhoto = "本站无法识别这张照片，尚未发往群晖。请重新导出为 PNG 或 JPEG 后再试。";
    private static ReadOnlySpan<byte> PngEnd => [0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130];

    public static byte[] EncodeAvatar(byte[] crop) {
        if (crop is { Length: > MaxCropBytes }) {
            throw new InvalidDataException("裁剪图不能超过 3 MB。");
        }
        if (!crop.AsSpan().EndsWith(PngEnd)) {
            throw new InvalidDataException(InvalidCrop);
        }

        using var codec = SKCodec.Create(new MemoryStream(crop, writable: false));
        if (codec is null || codec.EncodedFormat != SKEncodedImageFormat.Png
            || codec.Info.Width != Side || codec.Info.Height != Side) {
            throw new InvalidDataException(InvalidCrop);
        }

        using var source = new SKBitmap(Side, Side);
        if (codec.GetPixels(source.Info, source.GetPixels()) != SKCodecResult.Success) {
            throw new InvalidDataException(InvalidCrop);
        }

        // 只从圆内取色，圆外从始至终为透明黑。不要复制原图中的元数据。
        using var avatar = new SKBitmap(Side, Side);
        using (var canvas = new SKCanvas(avatar))
        using (var shader = source.ToShader())
        using (var paint = new SKPaint { Shader = shader, IsAntialias = true }) {
            canvas.Clear(new SKColor(0, 0, 0, 0));
            // 留出一个像素给抗锯齿，避免边缘采样泄露圆外颜色。
            canvas.DrawCircle(Side / 2f, Side / 2f, Side / 2f - 1, paint);
        }

        using var pixels = avatar.PeekPixels();
        using var data = pixels.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossless, 80));
        return data?.ToArray() ?? throw new InvalidDataException("头像生成失败，请重新裁剪。");
    }

    public static string OriginalExtension(byte[] bytes) {
        if (bytes is null || bytes.Length < 12) {
            throw new InvalidDataException(InvalidPhoto);
        }
        if (bytes.Length > MaxOriginalBytes) {
            throw new InvalidDataException("原图不能超过 20 MB。");
        }

        ReadOnlySpan<byte> image = bytes;
        if (image.Slice(4, 4).SequenceEqual("ftyp"u8)) {
            return PhotoContainer(image);
        }

        // 只检查原件的图像类型、尺寸和结束标记，不在站点解码整张高分辨率照片。
        using var codec = SKCodec.Create(new MemoryStream(bytes, writable: false));
        if (codec is null) {
            throw new InvalidDataException(InvalidPhoto);
        }
        CheckSize(codec.Info.Width, codec.Info.Height);
        return codec.EncodedFormat switch {
            SKEncodedImageFormat.Jpeg when image.LastIndexOf((ReadOnlySpan<byte>)[0xff, 0xd9]) >= 0 => "jpg",
            SKEncodedImageFormat.Png => HasPngEnd(image) ? "png"
                : throw new InvalidDataException("PNG 数据不完整，尚未发往群晖。请重新截图或重新导出原图。"),
            SKEncodedImageFormat.Gif when image[^1] == 0x3b => "gif",
            SKEncodedImageFormat.Webp when BinaryPrimitives.ReadUInt32LittleEndian(image[4..]) == image.Length - 8 => "webp",
            _ => throw new InvalidDataException(InvalidPhoto)
        };
    }

    // 有些手机会在截图的 IEND 之后附加信息。沿块边界检查，避免把数据中的相同字节当成结束块。
    private static bool HasPngEnd(ReadOnlySpan<byte> image) {
        var chunks = image[8..]; // PNG 签名和图像头已由 SKCodec 验证。
        var hasData = false;
        while (chunks.Length >= 12) {
            var length = BinaryPrimitives.ReadUInt32BigEndian(chunks);
            if (length > chunks.Length - 12) {
                return false;
            }
            var type = chunks.Slice(4, 4);
            if (type.SequenceEqual("IEND"u8)) {
                return hasData && chunks.StartsWith(PngEnd);
            }
            if (type.SequenceEqual("IDAT"u8) && length > 0) {
                hasData = true;
            }
            chunks = chunks[(12 + (int)length)..];
        }
        return false;
    }

    private static void CheckSize(long width, long height) {
        if (width is < 1 or > 32768 || height is < 1 or > 32768 || width * height > 128_000_000) {
            throw new InvalidDataException("照片尺寸超出可用范围，请换一张照片。");
        }
    }

    // 部分平台的 Skia 没有 HEIF 解码器。只接受有静态图片元数据和实际媒体数据的容器。
    private static string PhotoContainer(ReadOnlySpan<byte> file) {
        var type = Box(file, "ftyp"u8);
        var meta = Box(file, "meta"u8);
        if (type.Length < 8 || type.Length % 4 != 0 || meta.Length < 4 || Box(file, "mdat"u8).IsEmpty) {
            throw new InvalidDataException(InvalidPhoto);
        }

        var brand = type[..4];
        var properties = meta[4..];
        var handler = Box(properties, "hdlr"u8);
        if (handler.Length < 12 || !handler.Slice(8, 4).SequenceEqual("pict"u8)
            || Box(properties, "pitm"u8).Length < 6 || Box(properties, "iloc"u8).Length < 8) {
            throw new InvalidDataException(InvalidPhoto);
        }

        var codecs = Box(Box(properties, "iprp"u8), "ipco"u8);
        // 多层照片可能同时包含缩略图、分片和全图，所有尺寸都要检查。
        var entries = codecs;
        var foundSize = false;
        while (!entries.IsEmpty) {
            var value = NextBox(entries, out var name, out var consumed);
            entries = entries[consumed..];
            if (name.SequenceEqual("ispe"u8)) {
                if (value.Length != 12) {
                    throw new InvalidDataException(InvalidPhoto);
                }
                CheckSize(BinaryPrimitives.ReadUInt32BigEndian(value[4..]), BinaryPrimitives.ReadUInt32BigEndian(value[8..]));
                foundSize = true;
            }
        }
        if (!foundSize) {
            throw new InvalidDataException(InvalidPhoto);
        }
        if (brand.SequenceEqual("avif"u8) && !Box(codecs, "av1C"u8).IsEmpty) {
            return "avif";
        }
        if ((brand.SequenceEqual("heic"u8) || brand.SequenceEqual("heix"u8)) && !Box(codecs, "hvcC"u8).IsEmpty) {
            return "heic";
        }
        if ((brand.SequenceEqual("mif1"u8) || brand.SequenceEqual("heif"u8))
            && (!Box(codecs, "hvcC"u8).IsEmpty || !Box(codecs, "av1C"u8).IsEmpty)) {
            return "heif";
        }
        throw new InvalidDataException(InvalidPhoto);
    }

    private static ReadOnlySpan<byte> Box(ReadOnlySpan<byte> boxes, ReadOnlySpan<byte> name) {
        while (!boxes.IsEmpty) {
            var value = NextBox(boxes, out var type, out var consumed);
            boxes = boxes[consumed..];
            if (type.SequenceEqual(name)) {
                return value;
            }
        }
        return default;
    }

    private static ReadOnlySpan<byte> NextBox(ReadOnlySpan<byte> boxes, out ReadOnlySpan<byte> name, out int consumed) {
        if (boxes.Length < 8) {
            throw new InvalidDataException(InvalidPhoto);
        }
        ulong length = BinaryPrimitives.ReadUInt32BigEndian(boxes);
        var header = 8;
        if (length == 1 && boxes.Length >= 16) {
            length = BinaryPrimitives.ReadUInt64BigEndian(boxes[8..]);
            header = 16;
        } else if (length == 0) {
            length = (ulong)boxes.Length;
        }

        if (length < (ulong)header || length > (ulong)boxes.Length) {
            throw new InvalidDataException(InvalidPhoto);
        }
        name = boxes.Slice(4, 4);
        consumed = (int)length;
        return boxes[header..consumed];
    }
}
