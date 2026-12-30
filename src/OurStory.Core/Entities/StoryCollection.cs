// Licensed under the MIT License.
namespace OurStory.Core.Entities;

/// <summary>双人共同整理的主题。行程日期只用于挑选候选项，不自动公开新内容。</summary>
public sealed class StoryCollection {
    public int Id { get; set; }
    public int RelationshipId { get; set; }
    public int CreatedById { get; set; }
    /// <summary>旅行计划生成的故事集只保留来源关联，删除计划不删除回忆。</summary>
    public int? SharedPlanId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public int Version { get; set; } = 1;
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public bool IsTrip { get; set; }
    public DateOnly? StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
}

/// <summary>只引用来源。日记与单张精选照片可以单独加入，撤回后的内容不再展示。</summary>
public sealed class StorySelection {
    public int Id { get; set; }
    public int CollectionId { get; set; }
    public int? MomentId { get; set; }
    public string Photo { get; set; } = "";
    public int? ChecklistItemId { get; set; }
    public int? AnniversaryId { get; set; }
}

public sealed class ChecklistMoment {
    public int ChecklistItemId { get; set; }
    public ChecklistItem Item { get; set; } = null!;
    public int MomentId { get; set; }
    public Moment Moment { get; set; } = null!;
}
