// Licensed under the MIT License.
namespace OurStory.Core.Entities;

/// <summary>一次绑定只属于一位站内用户。更换账号必须解绑，旧引用不能指向新图库。</summary>
public sealed class SynologyBinding {
    public Guid Id { get; set; } = Guid.NewGuid();
    public int UserId { get; set; }
    public string Server { get; set; } = string.Empty;
    public string Account { get; set; } = string.Empty;
    public string? NasUserId { get; set; }
    public string ProtectedSession { get; set; } = string.Empty;
    /// <summary>日记上传时预选的私人手动相册。只保存编号，上传前重新确认归属和共享状态。</summary>
    public long? DefaultUploadAlbumId { get; set; }
}

/// <summary>选中时创建，保存时关联一篇日记。浏览器只持有随机编号。</summary>
public sealed class SynologyReference {
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BindingId { get; set; }
    public SynologyBinding Binding { get; set; } = null!;
    public string ProtectedPhoto { get; set; } = string.Empty;
    /// <summary>仅按原作者的单篇授权保存加密的约略位置。</summary>
    public string? ProtectedLocation { get; set; }
    public Guid? EditorDraftId { get; set; }
    public int? MomentId { get; set; }
    public Moment? Moment { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
