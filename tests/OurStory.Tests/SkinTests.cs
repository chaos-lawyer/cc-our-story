// Licensed under the MIT License.
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using OurStory.Core.Entities;
using OurStory.Web.Infrastructure;
using SkiaSharp;
using Xunit;

namespace OurStory.Tests;

public sealed class SkinTests {
    private static readonly string[] Catalog = SkinLibrary.BuiltIns.Select(m => m.Id).ToArray();
    private static readonly SkinManifest Pumpkin = SkinLibrary.BuiltIns.Single(m => m.Id == "pumpkin").Design;

    [Theory]
    [InlineData(1,1,"sparks")]
    [InlineData(2,5,"lanterns")]
    [InlineData(2,6,"lanterns")]
    [InlineData(2,14,"roses")]
    [InlineData(2,20,"tangyuan")]
    [InlineData(6,9,"bamboo")]
    [InlineData(8,8,"magpies")]
    [InlineData(9,15,"moon")]
    [InlineData(10,31,"pumpkin")]
    [InlineData(12,25,"winter")]
    [InlineData(12,26,null)]
    public void AutomaticThemesMatchFestivalsNotDaysOff(int month,int day,string? key) {
        Assert.Equal(9, Catalog.Length);
        Assert.Equal(key,new SkinPreferences().Resolve(new(2027,month,day),Catalog));
        foreach (var c in SkinLibrary.BuiltIns) {
            Assert.NotEmpty(c.Url("avatarBoy"));
            Assert.NotEmpty(c.Url("avatarGirl"));
            Assert.Equal(11,c.Design.Dark.Count);
            Assert.Equal(11,c.Design.Light.Count);
        }
    }

    [Fact]
    public void OverridesArePerAccountAndFallBackWhenAccessIsLost() {
        var one = new SkinPreferences { Rules = { ["spring-festival"] = "custom" }, ExtendSpring = true };
        var two = new SkinPreferences();
        var third = new DateOnly(2027,2,8);
        Assert.Equal("custom",one.Resolve(third,[..Catalog,"custom"]));
        Assert.Equal("lanterns",one.Resolve(third,Catalog));
        Assert.Null(two.Resolve(third,Catalog));
        Assert.Null(one.Resolve(third.AddDays(1),Catalog));
        var overlap = new DateOnly(2010,2,14);
        Assert.Equal("roses", two.Resolve(overlap,Catalog));
        two.Priorities["spring-festival"] = 1;
        Assert.Equal("lanterns",two.Resolve(overlap,Catalog));
        two.Rules["valentine"] = "winter";
        Assert.Equal("winter",two.Resolve(overlap,Catalog));
        two.Rules["spring-festival"] = "off";
        Assert.Null(two.Resolve(overlap,Catalog));
        Assert.Equal("moon",(two with { Mode = "fixed", Fixed = "moon" }).Resolve(overlap,Catalog));
        Assert.Null((two with { Mode = "off" }).Resolve(overlap,Catalog));
    }

    [Fact]
    public void FixedSkinCanKeepAutomaticFestivalSwitching() {
        var prefs = new SkinPreferences { Mode = "fixed", Fixed = "moon", KeepFestivalAuto = true, ExtendSpring = true };
        // 非节日日期使用指定的固定皮肤
        Assert.Equal("moon", prefs.Resolve(new(2027, 12, 26), Catalog));
        // 节日当天仍自动换装
        Assert.Equal("winter", prefs.Resolve(new(2027, 12, 25), Catalog));
        Assert.Equal("roses", prefs.Resolve(new(2027, 2, 14), Catalog));
        // 春节延续期间自动换装，结束后回到指定皮肤
        Assert.Equal("lanterns", prefs.Resolve(new(2027, 2, 8), Catalog));
        Assert.Equal("moon", prefs.Resolve(new(2027, 2, 9), Catalog));
        // 节日单独指定皮肤或关闭当天装扮优先于固定皮肤
        prefs.Rules["valentine"] = "winter";
        Assert.Equal("winter", prefs.Resolve(new(2027, 2, 14), Catalog));
        prefs.Rules["christmas"] = "off";
        Assert.Null(prefs.Resolve(new(2027, 12, 25), Catalog));
    }

    [Fact]
    public async Task SharedScopeAppliesToEveryoneAndSelfScopeOnlyAffectsCaller() {
        await using var h = SqliteHarness.Create();
        var (boy, girl) = await h.SeedCoupleAsync();
        // 1. 男生选择「全部生效」：女生和访客都同步生效
        var clock = TestDoubles.Clock();
        var skins = new SkinLibrary(h.Db, clock);
        var boyPrefs = await skins.Read(boy, default);
        Assert.Equal("all", boyPrefs.Scope);
        var savedAll = boyPrefs with { Scope = "all", Mode = "fixed", Fixed = "moon", KeepFestivalAuto = true };
        await skins.Save(boy, savedAll, default);

        var girlSeen = await skins.Read(girl, default);
        Assert.Equal("all", girlSeen.Scope);
        Assert.Equal("fixed", girlSeen.Mode);
        Assert.Equal("moon", girlSeen.Fixed);
        Assert.True(girlSeen.KeepFestivalAuto);
        var expectedGuest = savedAll.Resolve(clock.Today, Catalog);
        Assert.Equal(expectedGuest, (await skins.GuestState(default)).Id);

        // 2. 女生选择「仅自己生效」：只影响女生，男生和访客保持不变
        await skins.Save(girl, girlSeen with { Scope = "self", Mode = "fixed", Fixed = "winter", KeepFestivalAuto = false }, default);
        Assert.Equal("winter", (await skins.Read(girl, default)).Fixed);
        Assert.Equal("self", (await skins.Read(girl, default)).Scope);
        Assert.Equal("moon", (await skins.Read(boy, default)).Fixed);
        Assert.Equal(expectedGuest, (await skins.GuestState(default)).Id);

        // 3. 男生再次选择「全部生效」：清除女生的个人覆盖，双方再次同步
        var boyCurrent = await skins.Read(boy, default);
        await skins.Save(boy, boyCurrent with { Scope = "all", Mode = "fixed", Fixed = "pumpkin", KeepFestivalAuto = false }, default);
        var girlAfter = await skins.Read(girl, default);
        Assert.Equal("all", girlAfter.Scope);
        Assert.Equal("pumpkin", girlAfter.Fixed);
        Assert.Equal("pumpkin", (await skins.GuestState(default)).Id);
    }

    [Fact]
    public async Task SharedScopeAutoSharesOwnedPrivateSkinWithoutExposingToGuests() {
        await using var h = SqliteHarness.Create();
        var (boy, girl) = await h.SeedCoupleAsync();
        var boyUser = await h.Db.Users.FindAsync(boy);
        byte[] bytes = [1, 2, 3, 4];
        var edition = new SkinEdition {
            OwnerId = boy, RelationshipId = boyUser!.CoupleRelationshipId!.Value, Key = "custom-bear", Version = 1, Shared = false,
            Manifest = """{"format":"ccskin","schema":1,"key":"custom-bear","version":1,"name":"小熊","light":{"accent":"#000000","wash":"#FFFFFF"},"dark":{"accent":"#FFFFFF","wash":"#000000"},"art":{"hero":"bear.webp"}}""",
            Size = bytes.Length, Digest = new('d', 64), Images = [new() { Name = "bear.webp", WebP = bytes }]
        };
        h.Db.Add(edition);
        await h.Db.SaveChangesAsync();

        var skins = new SkinLibrary(h.Db, TestDoubles.Clock());
        var id = $"p-{boy}-custom-bear";
        var prefs = await skins.Read(boy, default);
        await skins.Save(boy, prefs with { Scope = "all", Mode = "fixed", Fixed = id }, default);

        Assert.Equal(id, (await skins.State(girl, default)).Id);
        Assert.Equal(bytes, await skins.Image(girl, edition.Id, "bear.webp", default));
        // 访客不暴露私有皮肤
        Assert.Null((await skins.GuestState(default)).Id);
    }

    private static byte[] Pack(string manifest, string filename = "hero.png", bool duplicate = false, bool symlink = false) {
        using var file = new MemoryStream();
        using (var zip = new ZipArchive(file,ZipArchiveMode.Create,true)) {
            using var image = new SKBitmap(14,14);
            image.Erase(SKColors.Transparent);
            image.SetPixel(3,3,SKColors.Red);
            using var data = image.Encode(SKEncodedImageFormat.Png,90);
            using (var output = zip.CreateEntry("manifest.json", CompressionLevel.NoCompression).Open()) {
                output.Write(Encoding.UTF8.GetBytes(manifest));
            }
            var entry = zip.CreateEntry(filename, CompressionLevel.NoCompression);
            if (symlink) entry.ExternalAttributes = unchecked((int)0xa1ff0000);
            using (var output = entry.Open()) output.Write(data.ToArray());
            if (duplicate) {
                using var output = zip.CreateEntry(filename, CompressionLevel.NoCompression).Open();
                output.Write(data.ToArray());
            }
        }
        return file.ToArray();
    }

    [Fact]
    public void TopPlacementIsOptionalAndRequiresAnAvatarPin() {
        var design = Pumpkin with { Art = new() { ["hero"]="hero.png", ["avatarGirl"]="hero.png" } };
        var original = JsonSerializer.Serialize(design, SkinManifest.Json);
        Assert.DoesNotContain("pinsOnTop", original);
        var optedIn = JsonSerializer.Serialize(design with { PinsOnTop = true }, SkinManifest.Json);
        var pack = SkinPackage.Parse(Pack(optedIn), "test.zip");
        var clock = TestDoubles.Clock();
        bool OnTop(SkinManifest skin, string level) =>
            SkinState.Create(1, clock, clock.Today, new SkinChoice("test", skin, "/"), level).PinsOnTop;
        Assert.False(OnTop(design, "full"));
        Assert.False(OnTop(pack.Design, "color"));
        Assert.True(OnTop(pack.Design, "pins"));
        Assert.True(OnTop(pack.Design, "full"));
        Assert.Throws<InvalidDataException>(() =>
            (pack.Design with { Art = new() { ["hero"]="hero.png" } }).Validate());
    }

    [Fact]
    public void MirroringIsOptInAndOnlyAppliesToAvatarPins() {
        var design = Pumpkin with { Art = new() { ["hero"]="hero.png", ["avatarBoy"]="hero.png" } };
        var original = JsonSerializer.Serialize(design, SkinManifest.Json);
        Assert.DoesNotContain("mirrorPinsOnSwap", original);
        var old = SkinPackage.Parse(Pack(original), "original.zip");
        var optedIn = JsonSerializer.Serialize(design with { MirrorPinsOnSwap = true }, SkinManifest.Json);
        var updated = SkinPackage.Parse(Pack(optedIn), "mirrored.zip");
        Assert.NotEqual(old.Digest, updated.Digest);
        var clock = TestDoubles.Clock();
        string? Style(SkinManifest skin, string level) =>
            SkinState.Create(1, clock, clock.Today, new SkinChoice("test", skin, "/"), level).Style;
        Assert.DoesNotContain("--ss-swapped-pin", Style(old.Design, "full"));
        Assert.DoesNotContain("--ss-swapped-pin", Style(updated.Design, "color"));
        foreach (var level in new[] { "pins", "full" })
            Assert.Contains("--ss-swapped-pin:scaleX(-1)", Style(updated.Design, level));
        Assert.Throws<InvalidDataException>(() =>
            (updated.Design with { Art = new() { ["hero"]="hero.png" } }).Validate());
    }

    [Fact]
    public void PrivateArchiveRejectsMismatchesAndReencodesImages() {
        var design = Pumpkin with { Art = new() { ["hero"]="hero.png", ["avatarBoy"]="hero.png" } };
        var manifest = JsonSerializer.Serialize(design,SkinManifest.Json);
        var good = Pack(manifest);
        var pack = SkinPackage.Parse(good,"test.ccskin.zip");
        Assert.Equal("pumpkin",pack.Design.Key);
        using var result = SKCodec.Create(new MemoryStream(pack.Images["hero.png"]));
        Assert.Equal(SKEncodedImageFormat.Webp,result.EncodedFormat);
        var old = design with { Schema = 1, Pattern="none", Reaction="none", Art = new() { ["hero"]="hero.png" },
            Light = new() { ["accent"]="#945522", ["wash"]="#FAEBCD" },
            Dark = new() { ["accent"]="#F4C57F", ["wash"]="#3D302D" } };
        Assert.Equal(1,SkinPackage.Parse(Pack(JsonSerializer.Serialize(old,SkinManifest.Json)),"old.zip").Design.Schema);
        good[30] ^= 1;
        var crc = Pack(manifest);
        crc[55] ^= 1;
        foreach (var bytes in new[] { good, crc, Pack(manifest,duplicate:true), Pack(manifest,symlink:true),
            Pack(manifest,"../hero.png"),Pack(manifest,"secret.png"),Pack(manifest,"hero.css"),Pack(manifest,".png"),
            Pack(manifest.Replace("hero.png","hero.webp",StringComparison.Ordinal),"hero.webp"),
            Pack("{\"key\":\"duplicate\"," + manifest[1..]), Pack("{\"customCSS\":true,"+manifest[1..]),
            Pack(manifest.Replace("hero.png","https://example.invalid/image",StringComparison.Ordinal)),
            Pack(manifest.Replace("#392442","#FBF2E9",StringComparison.Ordinal)), Pack(manifest,"x.zip"), good[..40] }) {
            Assert.Throws<InvalidDataException>(() => SkinPackage.Parse(bytes,"invalid.ccskin.zip"));
        }
    }
}
