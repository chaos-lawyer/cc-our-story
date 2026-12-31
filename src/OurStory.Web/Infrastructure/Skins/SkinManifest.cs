// Licensed under the MIT License.
using OurStory.Core.Time;
using SkiaSharp;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OurStory.Web.Infrastructure;

public sealed record SkinManifest(string Format, int Schema, string Key, int Version, string Name,
    Dictionary<string,string> Light, Dictionary<string,string> Dark, Dictionary<string,string> Art,
    string[]? SuggestedFestivals = null, string Pattern = "none", string Reaction = "none") {
    // 旧包的摘要包含序列化后的清单，默认值必须保持省略。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MirrorPinsOnSwap { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PinsOnTop { get; init; }

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) {
        PropertyNameCaseInsensitive = false, AllowDuplicateProperties = false, MaxDepth = 6,
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
        NumberHandling = JsonNumberHandling.Strict, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private static readonly string[] AllColors = ["paper","surface","ink","muted","line","nav","accent","wash","primary","onPrimary","ring"];
    public static bool ValidName(string? name) => !string.IsNullOrWhiteSpace(name) && name.Length <= 96 &&
        new StringInfo(name).LengthInTextElements <= 24 && !name.Any(c => char.IsControl(c) || c is '/' or '\\' or '<' or '>');
    public static bool Color(string? value) => value is { Length: 7 } && value[0] == '#' && value.Skip(1).All(char.IsAsciiHexDigit);

    public SkinManifest Validate() {
        if (Format != "ccskin" || Schema is not (1 or 2) || Key == null || !Regex.IsMatch(Key, @"\A[a-z][a-z0-9-]{0,47}\z") ||
            Version < 1 || !ValidName(Name)) throw new InvalidDataException("请检查皮肤的 format、schema、key、version 和名称。");
        if (SuggestedFestivals?.Any(id => id == null || !ChineseAlmanac.FestivalNames.ContainsKey(id)) == true ||
            SuggestedFestivals?.Distinct().Count() != SuggestedFestivals?.Length)
            throw new InvalidDataException("建议节日有重复或未知的编号。");
        if (Pattern is not ("none" or "stars" or "petals" or "hearts" or "leaves" or "snow") ||
            Reaction is not ("none" or "stars" or "hearts" or "petals") ||
            (Schema == 1 && (Pattern != "none" || Reaction != "none")))
            throw new InvalidDataException("请使用当前版本支持的纹样和互动类型。");
        if (Art == null || !Art.ContainsKey("hero") || Art.Any(a =>
            !(a.Key is "hero" or "calendar" || (Schema == 2 && a.Key is "avatarBoy" or "avatarGirl" or "corner")) ||
            a.Value == null || !Regex.IsMatch(a.Value, @"\A[a-z0-9-]{1,48}\.(webp|png|jpg)\z")))
            throw new InvalidDataException("请检查 art 中的插画位置和文件名。");
        if ((MirrorPinsOnSwap || PinsOnTop) && (Schema != 2 || !(Art.ContainsKey("avatarBoy") || Art.ContainsKey("avatarGirl"))))
            throw new InvalidDataException("挂件镜像或顶部佩戴需要 v2 皮肤和至少一张头像挂件。");
        string[] keys = Schema == 1 ? ["accent", "wash"] : AllColors;
        foreach (var colors in new[] { Light, Dark }) {
            if (colors == null || colors.Count != keys.Length || keys.Any(k => !Color(colors.GetValueOrDefault(k))))
                throw new InvalidDataException("请按版本补齐日夜配色，颜色用 #RRGGBB 表示。");
            if (!Readable(colors)) throw new InvalidDataException("文字与背景对比度不足，请调高至 4.5∶1 后重试。");
        }
        return this with { Name = Name.Trim() };
    }

    private static bool Readable(Dictionary<string,string> colors) {
        static double L(string hex) {
            double C(int i) {
                var v = int.Parse(hex.AsSpan(i,2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255d;
                return v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4);
            }
            return .05 + .2126 * C(1) + .7152 * C(3) + .0722 * C(5);
        }
        foreach (var (text, bg) in new (string, string)[] {
            ("ink","paper"), ("ink","surface"), ("muted","paper"), ("muted","surface"), ("muted","nav"),
            ("primary","onPrimary"), ("accent","wash"), ("accent","surface"), ("accent","paper")
        }) {
            if (!colors.ContainsKey(text) || !colors.ContainsKey(bg)) continue;
            double a = L(colors[text]), b = L(colors[bg]);
            if (Math.Max(a,b) / Math.Min(a,b) < 4.5) return false;
        }
        return true;
    }
}

public sealed record SkinPackage(SkinManifest Design, string Digest, Dictionary<string,byte[]> Images) {
    public const int Limit = 12 * 1024 * 1024;
    public int Size => Images.Values.Sum(b => b.Length);
    public static SkinPackage Parse(byte[] data, string filename, string? name = null, string? light = null, string? dark = null,
        string? festival = null, string? position = null) {
        Dictionary<string,byte[]> files;
        SkinManifest m;
        if (filename.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) {
            files = PrivateArchive.Read(data, Limit / 3, Limit, 6);
            try {
                m = (JsonSerializer.Deserialize<SkinManifest>(files["manifest.json"], SkinManifest.Json)
                    ?? throw new JsonException()).Validate();
            } catch (JsonException e) {
                throw new InvalidDataException($"请检查 manifest.json 的字段和格式（{e.Path ?? "根节点"}）。");
            }
            files.Remove("manifest.json");
            if (!files.Keys.ToHashSet().SetEquals(m.Art.Values))
                throw new InvalidDataException("包内图片与 art 清单不一致。");
        } else {
            if (data.Length == 0 || data.Length > Limit / 3) throw new InvalidDataException("单图上限 4 MiB。");
            string file = "picture" + Path.GetExtension(filename).ToLowerInvariant().Replace(".jpeg", ".jpg", StringComparison.Ordinal);
            var key = "image-" + Convert.ToHexStringLower(SHA256.HashData(data))[..20];
            var art = new Dictionary<string,string> { ["hero"] = file };
            if (position is "corner" or "avatarBoy" or "avatarGirl" or "both") {
                if (position == "both") art["avatarBoy"] = art["avatarGirl"] = file;
                else art[position] = file;
            }
            var basis = SkinLibrary.BuiltIns[0].Design;
            m = new SkinManifest("ccskin", 2, key, 1, name?.Trim() ?? "",
                new(basis.Light) { ["accent"] = light ?? "#803549" },
                new(basis.Dark) { ["accent"] = dark ?? "#FFDEBC" },
                art, string.IsNullOrEmpty(festival) ? [] : [festival]).Validate();
            files = new() { [file] = data };
        }
        var images = new Dictionary<string, byte[]>();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(m,SkinManifest.Json));
        foreach (var (key, input) in files.OrderBy(k => k.Key, StringComparer.Ordinal)) {
            hash.AppendData(SHA256.HashData(input));
            bool pin = m.Art.GetValueOrDefault("avatarBoy") == key || m.Art.GetValueOrDefault("avatarGirl") == key;
            images.Add(key, Recode(input,key,pin));
        }
        if (images.Values.Sum(i => i.Length) > Limit) throw new InvalidDataException("转码后皮肤超过 12 MiB。");
        return new(m,Convert.ToHexStringLower(hash.GetHashAndReset()),images);
    }

    private static byte[] Recode(byte[] input, string name, bool pin) {
        var invalid = new InvalidDataException($"{name} 需为有效静态图片，单边最多 4096 像素、总计 1200 万像素，头像挂件须有透明通道。");
        using var codec = SKCodec.Create(new MemoryStream(input, false));
        if (codec == null || codec.Info.Width is < 1 or > 4096 || codec.Info.Height is < 1 or > 4096 ||
            codec.Info.Width * codec.Info.Height > 12000000 || codec.FrameCount > 1 || (pin && codec.Info.IsOpaque) ||
            (codec.EncodedFormat == SKEncodedImageFormat.Png && input.AsSpan().IndexOf("acTL"u8) >= 0) ||
            Path.GetExtension(name) != (codec.EncodedFormat switch {
                SKEncodedImageFormat.Png => ".png", SKEncodedImageFormat.Jpeg => ".jpg", SKEncodedImageFormat.Webp => ".webp", _ => ""
            })) throw invalid;
        using var bitmap = new SKBitmap(codec.Info.Width,codec.Info.Height);
        if (codec.GetPixels(bitmap.Info,bitmap.GetPixels()) != SKCodecResult.Success) throw invalid;
        using var pixels = bitmap.PeekPixels();
        using var output = pixels.Encode(new SKWebpEncoderOptions(SKWebpEncoderCompression.Lossy, 92));
        return output?.ToArray() ?? throw invalid;
    }
}
