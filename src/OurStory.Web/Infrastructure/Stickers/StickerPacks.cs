// Licensed under the MIT License.
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace OurStory.Web.Infrastructure;

public sealed record StickerUpload(string Label, string Variant, string Alt, StickerImage Image);

public static partial class StickerPacks {
    public const int MaxTotal = 24 * 1024 * 1024;
    public const int MaxFiles = 32;
    private static readonly JsonSerializerOptions Options = new() {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        MaxDepth = 8
    };
    private sealed record Manifest(string Format, int Schema, string Key, string Name, int Version, Item[] Items);
    private sealed record Item(string Key, string Label, Dictionary<string, Variant> Variants);
    private sealed record Variant(string Image, string Poster, string Alt);

    [GeneratedRegex(@"\A[a-z][a-z0-9-]{0,47}\z")]
    private static partial Regex Key();

    public static IReadOnlyList<StickerUpload> Read(byte[] bytes, CancellationToken ct) {
        var files = PrivateArchive.Read(bytes, StickerImages.MaxBytes, MaxTotal, MaxFiles);
        const string message = "表情包清单无效，请使用 ccstickers 第 1 版并检查动作、角色和图片。";
        Manifest? pack;
        try {
            pack = JsonSerializer.Deserialize<Manifest>(files["manifest.json"], Options);
        } catch (JsonException) { throw new InvalidDataException(message); }
        if (pack is not { Format: "ccstickers", Schema: 1, Version: > 0 } || !Key().IsMatch(pack.Key) ||
            string.IsNullOrWhiteSpace(pack.Name) || pack.Name.Length > 32 || pack.Items.Length is < 1 or > MaxFiles)
            throw new InvalidDataException(message);

        var used = new HashSet<string> { "manifest.json" };
        var keys = new HashSet<string>();
        var labels = new HashSet<string>();
        var result = new List<StickerUpload>();
        var images = new Dictionary<(string, string), StickerImage>();
        long total = 0;
        foreach (var item in pack.Items) {
            if (item is null || !Key().IsMatch(item.Key) || !keys.Add(item.Key) || !labels.Add(item.Label.Trim()) ||
                item.Variants.Count is < 1 or > 2 || (item.Variants.ContainsKey("couple") && item.Variants.Count != 1))
                throw new InvalidDataException(message);
            foreach (var (role, v) in item.Variants) {
                ct.ThrowIfCancellationRequested();
                if (v == null || v.Image == "manifest.json" || v.Poster == "manifest.json" ||
                    !files.TryGetValue(v.Image, out var image) || !files.TryGetValue(v.Poster, out var cover) ||
                    result.Count >= MaxFiles) throw new InvalidDataException(message);
                Validate(item.Label, role, v.Alt);
                used.Add(v.Image);
                used.Add(v.Poster);
                if (!images.TryGetValue((v.Image, v.Poster), out var encoded)) {
                    encoded = StickerImages.Encode(image, Path.GetExtension(v.Image), ct, cover, Path.GetExtension(v.Poster));
                    total += encoded.Poster.Length + (encoded.Animation?.Length ?? 0);
                    if (total > MaxTotal) throw new InvalidDataException("转码后超过 24 MiB，请拆成几个小包。");
                    images[(v.Image, v.Poster)] = encoded;
                }
                result.Add(new(item.Label.Trim(), role, v.Alt.Trim(), encoded));
            }
        }
        if (used.Count != files.Count) throw new InvalidDataException("请从表情包移除清单未引用的文件。");
        return result;
    }

    public static void Validate(string? label, string? role, string? alt) {
        if (role is not ("boy" or "girl" or "couple")) throw new InvalidDataException("请选择男生、女生或双人版。");
        if (string.IsNullOrWhiteSpace(label) || label.Trim().Length > 32 || label.Any(char.IsControl) ||
            string.IsNullOrWhiteSpace(alt) || alt.Trim().Length > 64 || alt.Any(char.IsControl))
            throw new InvalidDataException("动作名限 1–32 字，图片描述限 1–64 字。");
    }
}
