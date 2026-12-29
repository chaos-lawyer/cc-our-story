// Licensed under the MIT License.
namespace OurStory.Core.Entities;

/// <summary>一次正式提交的回执。只记录操作和归属，删除日记后仍阻止旧请求再次创建它。</summary>
public sealed class MomentSubmission {
    public Guid Id { get; set; }
    public int UserId { get; set; }
    public int? SourceId { get; set; }
    public int? MomentId { get; set; }
    public Moment? Moment { get; set; }
    public string Intent { get; set; } = string.Empty;
}
