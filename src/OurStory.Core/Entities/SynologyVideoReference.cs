// Licensed under the MIT License.
namespace OurStory.Core.Entities;

/// <summary>发布到故事集的短视频。仅保存来源凭据，不复制原片，移出故事集立即撤销引用。</summary>
public sealed class SynologyVideoReference {
    public Guid Id { get; set; } = Guid.NewGuid();
    public int CollectionId { get; set; }
    public StoryCollection Collection { get; set; } = null!;
    public Guid BindingId { get; set; }
    public SynologyBinding Binding { get; set; } = null!;
    public string SourceKey { get; set; } = "";
    public string ProtectedVideo { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
