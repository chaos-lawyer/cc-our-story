namespace OurStory.Core.Entities;

/// <summary>旧版的日期和补充均由双方共享。仅给对方看照顾请求时，记录本身仍是私人的。</summary>
public enum CycleVisibility {
    Shared = 0,
    Private = 1,
    RequestOnly = 2
}

/// <summary>同意只适用于当前关系和已确认的模型配置。</summary>
public sealed class CyclePreference {
    public int RelationshipId { get; set; }
    public int UserId { get; set; }
    public bool ShowHomeStatus { get; set; }
    public string ConsentScope { get; set; } = string.Empty;
}
