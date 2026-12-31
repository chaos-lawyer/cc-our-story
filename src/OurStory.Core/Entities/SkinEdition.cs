// Licensed under the MIT License.
namespace OurStory.Core.Entities;

/// <summary>每次更新创建新的资源地址，保留上次安装的版本用于回退。</summary>
public sealed class SkinEdition {
    public Guid Id { get; set; } = Guid.NewGuid();
    public int OwnerId { get; set; }
    public int RelationshipId { get; set; }
    public string Key { get; set; } = "";
    public string Manifest { get; set; } = "";
    public int Version { get; set; }
    public string Digest { get; set; } = "";
    public int Size { get; set; }
    public bool Current { get; set; } = true;
    public bool Enabled { get; set; } = true;
    public bool Shared { get; set; }
    public string? Alias { get; set; }
    public int Revision { get; set; } = 1;
    public ICollection<SkinImage> Images { get; set; } = [];
}

public sealed class SkinImage {
    public Guid EditionId { get; set; }
    public string Name { get; set; } = "";
    public byte[] WebP { get; set; } = [];
}
