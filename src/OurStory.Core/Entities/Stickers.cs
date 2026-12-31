// Licensed under the MIT License.
namespace OurStory.Core.Entities;

/// <summary>一个上架位置。动作名相同的男、女生版本在后台成对展示。</summary>
public sealed class StickerEntry {
    public Guid Id { get; set; }
    public int RelationshipId { get; set; }
    public string Label { get; set; } = "";
    public string Variant { get; set; } = "couple";
    public string Alt { get; set; } = "";
    public int SortOrder { get; set; }
    public bool Published { get; set; }
    public int Version { get; set; }
    public Guid AssetId { get; set; }
    public StickerAsset Asset { get; set; } = null!;
}

/// <summary>不可变的图像版本。信件直接引用它，更新上架位置不会改变旧信。</summary>
public sealed class StickerAsset {
    public Guid Id { get; set; }
    public int RelationshipId { get; set; }
    public string Digest { get; set; } = "";
    public byte[] Poster { get; set; } = [];
    public byte[]? Animation { get; set; }
}
