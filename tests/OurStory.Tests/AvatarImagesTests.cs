// Licensed under the MIT License.
using OurStory.Web.Infrastructure;
using SkiaSharp;
using Xunit;

namespace OurStory.Tests;

public sealed class AvatarImagesTests {
    [Fact]
    public void AvatarIncludesOnlyTheCircleAndNoOriginalMetadata() {
        var original = Photo(SKEncodedImageFormat.Png);
        // 添加一个带私密注释的 PNG tEXt 块。
        var comment = Convert.FromHexString("0000001874455874436F6D6D656E7400707269766174652D6C6F636174696F6E7E09C66E");
        var avatar = AvatarImages.EncodeAvatar([.. original[..^12], .. comment, .. original[^12..]]);
        Assert.Equal(-1, avatar.AsSpan().IndexOf("private-location"u8));
        // 圆外像素完全不同，生成的头像也应逐字节相同。
        Assert.Equal(avatar, AvatarImages.EncodeAvatar(Photo(SKEncodedImageFormat.Png, changeCorners: true)));
        using var codec = SKCodec.Create(new MemoryStream(avatar));
        Assert.Equal(SKEncodedImageFormat.Webp, codec.EncodedFormat);
        Assert.Equal(512, codec.Info.Width);
        Assert.Equal(512, codec.Info.Height);

        using var image = new SKBitmap(512, 512, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        Assert.Equal(SKCodecResult.Success, codec.GetPixels(image.Info, image.GetPixels()));
        var black = new SKColor(0, 0, 0, 0);
        for (var y = 0; y < 512; y++) {
            for (var x = 0; x < 512; x++) {
                var dx = x - 255.5f;
                var dy = y - 255.5f;
                if (dx * dx + dy * dy > 256 * 256) {
                    Assert.Equal(black, image.GetPixel(x, y));
                }
            }
        }
        Assert.Equal(SKColors.Red, image.GetPixel(256, 256));
        Assert.Equal(SKColors.Red, image.GetPixel(256, 4));
        Assert.Equal(-1, avatar.AsSpan().IndexOf("EXIF"u8));
        Assert.Equal(-1, avatar.AsSpan().IndexOf("XMP "u8));
    }

    [Fact]
    public void CropRequiresAComplete512PixelPng() {
        Assert.Throws<InvalidDataException>(() => AvatarImages.EncodeAvatar([]));
        Assert.Throws<InvalidDataException>(() => AvatarImages.EncodeAvatar(new byte[AvatarImages.MaxCropBytes + 1]));
        Assert.Throws<InvalidDataException>(() => AvatarImages.EncodeAvatar(Photo(SKEncodedImageFormat.Jpeg)));
        Assert.Throws<InvalidDataException>(() => AvatarImages.EncodeAvatar(Photo(SKEncodedImageFormat.Png, 511, 512)));
        Assert.Throws<InvalidDataException>(() => AvatarImages.EncodeAvatar(Photo(SKEncodedImageFormat.Png, 512, 513)));
        var png = Photo(SKEncodedImageFormat.Png);
        Assert.Throws<InvalidDataException>(() => AvatarImages.EncodeAvatar(png[..^1]));
        png[png.Length / 2] ^= 0xff;
        Assert.Throws<InvalidDataException>(() => AvatarImages.EncodeAvatar(png));
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Jpeg, "jpg")]
    [InlineData(SKEncodedImageFormat.Png, "png")]
    [InlineData(SKEncodedImageFormat.Webp, "webp")]
    [InlineData(SKEncodedImageFormat.Gif, "gif")]
    public void OriginalTypeIsBasedOnTheFile(SKEncodedImageFormat format, string extension) {
        var data = format == SKEncodedImageFormat.Gif
            ? Convert.FromHexString("47494638396101000100800000FF00000000FF2C00000000010001000002024401003B")
            : Photo(format);
        Assert.Equal(extension, AvatarImages.OriginalExtension(data));
        Assert.Throws<InvalidDataException>(() => AvatarImages.OriginalExtension(data[..^1]));
    }

    [Fact]
    public void OriginalPngAllowsScreenshotMetadataAfterIendWithoutChangingTheFile() {
        byte[] screenshot = [.. Photo(SKEncodedImageFormat.Png, 1080, 2400), .. "Screenshot\0metadata"u8];
        var original = screenshot.ToArray();

        Assert.Equal("png", AvatarImages.OriginalExtension(screenshot));
        Assert.Equal(original, screenshot);
        // 公开头像仍只允许浏览器生成的完整裁剪图。
        Assert.Throws<InvalidDataException>(() => AvatarImages.EncodeAvatar([.. Photo(SKEncodedImageFormat.Png), 0]));
    }

    [Fact]
    public void OriginalPngRequiresACompleteIendAtAChunkBoundary() {
        var png = Photo(SKEncodedImageFormat.Png);
        var end = png[^12..];
        var data = png.AsSpan().IndexOf("IDAT"u8);
        // 把真正的结束块附在截断的 IDAT 后面，不能仅靠搜索 IEND 字节序列放行。
        var error = Assert.Throws<InvalidDataException>(() => AvatarImages.OriginalExtension([.. png[..(data + 5)], .. end]));
        Assert.Contains("尚未发往群晖", error.Message);
        // 未结束的附加块、错误的结束块校验码都不能靠后续附加信息补救。
        Assert.Throws<InvalidDataException>(() => AvatarImages.OriginalExtension(
            [.. png[..^12], 0xff, 0xff, 0xff, 0xff, .. "tEXt"u8, .. end]));
        png[^1] ^= 1;
        Assert.Throws<InvalidDataException>(() => AvatarImages.OriginalExtension([.. png, .. end]));
    }

    [Fact]
    public void OriginalRejectsBadFilesAndExcessiveSizes() {
        Assert.Throws<InvalidDataException>(() => AvatarImages.OriginalExtension([]));
        Assert.Throws<InvalidDataException>(() => AvatarImages.OriginalExtension("<svg onload='alert(1)'/>"u8.ToArray()));
        Assert.Throws<InvalidDataException>(() => AvatarImages.OriginalExtension(new byte[AvatarImages.MaxOriginalBytes + 1]));
        Assert.Throws<InvalidDataException>(() => AvatarImages.OriginalExtension(Photo(SKEncodedImageFormat.Png, 33000, 1)));
        Assert.Throws<InvalidDataException>(() => AvatarImages.OriginalExtension("xxxxftypheicxxxx"u8.ToArray()));
    }

    [Fact]
    public void OriginalValidatesAvifStructureAndDimensionsWithoutDecodingIt() {
        // 64×48 的纯红色 AVIF。
        var data = Convert.FromBase64String(
            "AAAAIGZ0eXBhdmlmAAAAAGF2aWZtaWYxbWlhZk1BMUIAAAD5bWV0YQAAAAAAAAAvaGRscgAAAAAAAAAAcGljdAAA" +
            "AAAAAAAAAAAAAFBpY3R1cmVIYW5kbGVyAAAAAA5waXRtAAAAAAABAAAAHmlsb2MAAAAARAAAAQABAAAAAQAAASEA" +
            "AAAkAAAAKGlpbmYAAAAAAAEAAAAaaW5mZQIAAAAAAQAAYXYwMUNvbG9yAAAAAGppcHJwAAAAS2lwY28AAAAUaXNw" +
            "ZQAAAAAAAABAAAAAMAAAABBwaXhpAAAAAAMICAgAAAAMYXYxQ4EADAAAAAATY29scm5jbHgAAgACAAIAAAAAF2lw" +
            "bWEAAAAAAAAAAQABBAECgwQAAAAsbWRhdAoKAAAAAq/3jV8gCDIWEACXgBBAggAAEAAo02+2yKJDK4q8kA==");
        Assert.Equal("avif", AvatarImages.OriginalExtension(data));
        Assert.Throws<InvalidDataException>(() => AvatarImages.OriginalExtension(data[..^1]));
        "mif1"u8.CopyTo(data.AsSpan(8));
        Assert.Equal("heif", AvatarImages.OriginalExtension(data));
        data[data.AsSpan().IndexOf("ispe"u8) + 8] = 0xff;
        Assert.Throws<InvalidDataException>(() => AvatarImages.OriginalExtension(data));
    }

    private static byte[] Photo(SKEncodedImageFormat format, int width = 512, int height = 512, bool changeCorners = false) {
        using var photo = new SKBitmap(width, height);
        using var canvas = new SKCanvas(photo);
        canvas.Clear(SKColors.Red);
        if (changeCorners) {
            using var paint = new SKPaint { Color = SKColors.Blue };
            canvas.DrawRect(0, 0, 70, 70, paint);
            canvas.DrawRect(442, 442, 70, 70, paint);
        }

        using var encoded = photo.Encode(format, 90);
        return encoded.ToArray();
    }
}
