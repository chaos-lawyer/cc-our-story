// Licensed under the MIT License.
namespace OurStory.Core.Entities;

/// <summary>作者的编辑副本。自动保存不会改动线上正文、状态或正式照片引用。</summary>
public sealed class EditorDraft {
    public Guid Id { get; set; }
    public int UserId { get; set; }
    public int? MomentId { get; set; }
    public long? SourceVersion { get; set; }
    public int Revision { get; set; }
    public Guid? LastWriteId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string ProtectedInput { get; set; } = string.Empty;
}
