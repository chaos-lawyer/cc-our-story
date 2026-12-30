// Licensed under the MIT License.
namespace OurStory.Core.Entities;

/// <summary>由一段关系中的两个人共同维护，是否实现独立于关联计划的进度。</summary>
public sealed class ChecklistItem {
    public int Id { get; set; }
    public int RelationshipId { get; set; }
    public int? IdeaId { get; set; }
    public string Title { get; set; } = "";
    public string Note { get; set; } = "";
    public int SortOrder { get; set; }
    public int Version { get; set; } = 1;

    // 以前勾过的事可能记不清具体日期，导入时允许留空。
    public bool Done { get; set; }
    public DateOnly? CompletedOn { get; set; }
    public DateTimeOffset? RemovedAt { get; set; }
    public ChecklistPicture? Picture { get; set; }
}

/// <summary>与条目分开存储，浏览清单只查是否有照片。</summary>
public sealed class ChecklistPicture {
    public int ItemId { get; set; }
    public byte[] Content { get; set; } = [];
}

/// <summary>一份计划可以承载多个心愿，每个心愿只归入一份计划。</summary>
public sealed class ChecklistPlan {
    public int ChecklistItemId { get; set; }
    public ChecklistItem Item { get; set; } = null!;
    public int SharedPlanId { get; set; }
    public SharedPlan Plan { get; set; } = null!;
}
