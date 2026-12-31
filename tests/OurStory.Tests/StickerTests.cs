// Licensed under the MIT License.
using System.IO.Compression;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using OurStory.Core.Entities;
using OurStory.Core.Time;
using OurStory.Web.Infrastructure;
using SkiaSharp;
using Xunit;

namespace OurStory.Tests;

public sealed class StickerTests {
    private static byte[] Png(SKColor color) {
        using var canvas = new SKBitmap(8, 5);
        canvas.Erase(color);
        using var data = canvas.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static StickerImage Image(SKColor color) => StickerImages.Encode(Png(color), ".png", default);

    [Fact]
    public void AnimatedImagesAreReencodedWithASeparateCoverAndBoundedTime() {
        // 1×1 双帧 GIF。第一帧黑，第二帧白。
        var gif = Convert.FromHexString("47494638396101000100800000000000FFFFFF" +
            "21F90400080000002C0000000001000100000202440100" +
            "21F90400080000002C00000000010001000002024C01003B");
        var encoded = StickerImages.Encode(gif, ".gif", default);
        Assert.NotNull(encoded.Animation);
        using var animation = SKCodec.Create(new MemoryStream(encoded.Animation));
        Assert.Equal(2, animation.FrameCount);
        Assert.All(animation.FrameInfo, f => Assert.Equal(80, f.Duration));
        using var frame = SKBitmap.Decode(encoded.Poster);
        Assert.True(frame.GetPixel(0, 0).Red < 10);
        var again = StickerImages.Encode(encoded.Animation, "webp", default);
        Assert.NotNull(again.Animation);
        Assert.Null(StickerImages.Encode(gif, ".gif", default, stillOnly: true).Animation);
        Assert.Throws<InvalidDataException>(() => StickerImages.Encode(gif, "png", default));
        Assert.Throws<InvalidDataException>(() => StickerImages.Encode(gif, "gif", default, crop: true));
        gif[24] = 4;
        Assert.Throws<InvalidDataException>(() => StickerImages.Encode(gif, "gif", default));
        var cropped = StickerImages.Encode(Png(SKColors.Aqua), "png", default, crop: true);
        using var square = SKBitmap.Decode(cropped.Poster);
        Assert.Equal(square.Width, square.Height);
    }

    [Fact]
    public void PrivatePackRejectsUnsupportedRolesPathsAndExtraImages() {
        const string manifest = """
            {"format":"ccstickers","schema":1,"key":"sample","name":"色卡","version":1,
            "items":[{"key":"chips","label":"色块","variants":{"boy":{"image":"chip.png","poster":"chip.png","alt":"绿色"}}}]}
            """;
        static byte[] Pack(string text, string? extra = null) {
            using var output = new MemoryStream();
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true)) {
                void Add(string name, byte[] data) {
                    using var entry = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
                    entry.Write(data);
                }
                Add("manifest.json", Encoding.UTF8.GetBytes(text));
                Add("chip.png", Png(SKColors.Green));
                if (extra != null) Add(extra, Png(SKColors.Red));
            }
            return output.ToArray();
        }
        Assert.Equal("boy", Assert.Single(StickerPacks.Read(Pack(manifest), default)).Variant);
        foreach (var bytes in new[] { Pack(manifest, "extra.png"), Pack(manifest, "../hidden.png"),
                     Pack(manifest.Replace("boy", "alien")), Pack(manifest.Replace("\"schema\":1", "\"schema\":1,\"schema\":1")),
                     Pack(manifest.Replace("\"schema\":1", "\"publish\":true,\"schema\":1")) })
            Assert.Throws<InvalidDataException>(() => StickerPacks.Read(bytes, default));
    }

    [Fact]
    public async Task SenderPicksOwnVariantRecipientMustOpenAndOldLettersKeepOriginalVersion() {
        await using var h = SqliteHarness.Create();
        var (boy, girl) = await h.SeedCoupleAsync();
        var lib = new StickerLibrary(h.Db, new ConfigurationBuilder().Build());
        var clock = TestDoubles.Clock();
        var box = new Mailbox(h.Db, clock, TestDoubles.Notifications());
        var first = Image(SKColors.Blue);
        StickerUpload[] pack = [new("色块", "boy", "蓝色", first), new("色块", "girl", "红色", Image(SKColors.Red)),
            new("一起", "couple", "紫色", Image(SKColors.Purple))];
        Assert.Equal(3, await lib.ImportAsync(boy, pack, true, default));
        Assert.Equal(0, await lib.ImportAsync(girl, pack, true, default));
        Assert.Equal(3, await h.Db.Set<StickerAsset>().CountAsync());
        Assert.Empty((await lib.PickerAsync(999, default)).Entries);
        Assert.Equal(2, (await lib.PickerAsync(girl, default)).Entries.Count);
        var selected = Assert.Single((await lib.PickerAsync(boy, default)).Entries, e => e.Variant == "boy");
        Assert.Null(await lib.ImageAsync(girl, "pick", selected.Id, false, default));
        Assert.Equal(first.Poster, await lib.ImageAsync(girl, "admin", selected.AssetId, false, default));
        var note = new LoveNote { SenderId = girl, RecipientId = boy, OpenOn = clock.Today, AutoSend = true };
        Assert.False(await lib.BindAsync(note, selected.Token, default));
        note.SenderId = boy;
        note.RecipientId = girl;
        Assert.True(await lib.BindAsync(note, selected.Token, default));
        h.Db.Add(note);
        await h.Db.SaveChangesAsync();
        Assert.Null(await lib.ImageAsync(girl, "note", note.Id, true, default));
        Assert.Equal(first.Poster, await lib.ImageAsync(boy, "note", note.Id, false, default));
        await lib.UpdateAsync(girl, selected.Id, selected.Version, "色块", "boy", "白色", 8, true, Image(SKColors.White), default);
        Assert.False(await lib.BindAsync(note, selected.Token, default));
        Assert.True(await lib.BindAsync(note, "keep", default));
        await box.DeliverDueAsync(default);
        Assert.Null(await lib.ImageAsync(girl, "note", note.Id, false, default));
        Assert.True(await box.OpenAsync(girl, boy, note.Id, default));
        Assert.Equal(first.Poster, await lib.ImageAsync(girl, "note", note.Id, false, default));
        var fresh = Assert.Single((await lib.PickerAsync(boy, default)).Entries, e => e.Variant == "boy");
        await lib.RemoveAsync(boy, fresh.Id, fresh.Version, default);
        Assert.Null(await lib.ImageAsync(boy, "pick", fresh.Id, false, default));
        Assert.Equal(first.Poster, await lib.ImageAsync(girl, "note", note.Id, false, default));
        Assert.Contains(selected.AssetId, (await lib.ManageAsync(girl, default))!.Archived);
        await lib.RevokeAsync(girl, selected.AssetId, default);
        Assert.Null(await lib.ImageAsync(boy, "note", note.Id, false, default));
        Assert.Equal("表情已撤下", (await box.Shared(girl, boy).SingleAsync()).StickerAlt);
    }

    [Fact]
    public async Task UnpublishingHidesPickerAndRePairingCannotForwardScheduledImage() {
        await using var h = SqliteHarness.Create();
        var (boy, girl) = await h.SeedCoupleAsync();
        var lib = new StickerLibrary(h.Db, new ConfigurationBuilder().Build());
        var clock = TestDoubles.Clock();
        var box = new Mailbox(h.Db, clock, TestDoubles.Notifications());
        var upload = new StickerUpload("共用", "couple", "彩色", Image(SKColors.Aqua));
        await lib.ImportAsync(girl, [upload], true, default);
        var entry = Assert.Single((await lib.PickerAsync(girl, default)).Entries);
        var draft = new LoveNote { SenderId = girl, RecipientId = boy, OpenOn = clock.Today, AutoSend = true };
        Assert.True(await lib.BindAsync(draft, entry.Token, default));
        h.Db.Add(draft);
        await h.Db.SaveChangesAsync();
        await lib.UpdateAsync(boy, entry.Id, entry.Version, "共用", "couple", "彩色", 1, false, null, default);
        Assert.Empty((await lib.PickerAsync(girl, default)).Entries);
        Assert.False(await lib.BindAsync(draft, entry.Token, default));
        (await h.Db.CoupleRelationships.SingleAsync()).IsActive = false;
        await h.Db.SaveChangesAsync();
        Assert.Null(await lib.ManageAsync(boy, default));
        Assert.Null(await lib.ImageAsync(girl, "note", draft.Id, false, default));
        await box.DeliverDueAsync(default);
        var relation = new CoupleRelationship { IsActive = true };
        foreach (var user in await h.Db.Users.ToListAsync()) user.CoupleRelationship = relation;
        await h.Db.SaveChangesAsync();
        await box.DeliverDueAsync(default);
        Assert.Null((await h.Db.LoveNotes.AsNoTracking().SingleAsync()).SentAt);
        Assert.Null(await lib.ImageAsync(girl, "admin", entry.AssetId, false, default));
        Assert.Empty((await lib.ManageAsync(girl, default))!.Entries);
    }
}
