// Licensed under the MIT License.
namespace OurStory.Core.Entities;

public sealed class LoveNote {
    public Guid Id { get; set; }
    public int SenderId { get; set; }
    public int RecipientId { get; set; }
    public string Body { get; set; } = "";
    public DateOnly OpenOn { get; set; }
    public bool AutoSend { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public bool Seen { get; set; }
    public bool ReplyLater { get; set; }
    public Guid? ReplyTo { get; set; }
    public Guid? StickerAssetId { get; set; }
    public string? StickerAlt { get; set; }
    public int Version { get; set; }
}

/// <summary>两个人的计划，可独立存在，也可关联一个纪念日。</summary>
public sealed class SharedPlan {
    public int Id { get; set; }
    public int RelationshipId { get; set; }
    public string Kind { get; set; } = "custom";
    public string Title { get; set; } = "";
    public DateOnly? TargetDate { get; set; }
    /// <summary>旅行计划明确约好的返程日。故事集的回忆范围不会改变行程。</summary>
    public DateOnly? ReturnDate { get; set; }
    public int? AnniversaryId { get; set; }
    /// <summary>0 为原始日期或一次性约定。正数为第几周年，按纪念日自身的历法计算。</summary>
    public int AnniversaryOrdinal { get; set; }
    public Anniversary? Anniversary { get; set; }
    public bool Archived { get; set; }
    public int Version { get; set; }
}

/// <summary>计划中的事项或二选一，沿用已有的存储和提醒记录。</summary>
public sealed class WeddingPlan {
    public int Id { get; set; }
    public int AuthorId { get; set; }
    public int? SharedPlanId { get; set; }
    public SharedPlan? SharedPlan { get; set; }
    public int? AnniversaryId { get; set; }
    public Anniversary? Anniversary { get; set; }
    public int? AssignedTo { get; set; }
    public DateOnly Due { get; set; }
    public string Title { get; set; } = "";
    public string Memo { get; set; } = "";
    public bool Done { get; set; }
    public bool RemindWeek { get; set; }
    public bool IsDecision { get; set; }
    public string OptionA { get; set; } = "";
    public string OptionB { get; set; } = "";
    public string? PhotoA { get; set; }
    public string? PhotoB { get; set; }
    public string? BoyChoice { get; set; }
    public string? GirlChoice { get; set; }
    public string BoyReason { get; set; } = "";
    public string GirlReason { get; set; } = "";
    public int Version { get; set; }
}

public sealed class YearMemory {
    public int UserId { get; set; }
    public int Year { get; set; }
    public string Words { get; set; } = "";
    public string? Photo { get; set; }
}

public sealed class FamilyAlbum {
    public Guid Id { get; set; }
    public int CreatorId { get; set; }
    public int? ApprovedBy { get; set; }
    // 新相册先等对方确认，确认后才按选定天数计时。旧相册保留原来的到期时间。
    public int? ShareDays { get; set; }
    public int? ReviewerId { get; set; }
    public string Title { get; set; } = "";
    public DateTimeOffset Expires { get; set; }
    public Guid? ShareKey { get; set; }
    public List<FamilyPrint> Photos { get; set; } = [];
}

public sealed class FamilyPrint {
    public int Id { get; set; }
    public Guid AlbumId { get; set; }
    public byte[] Content { get; set; } = [];
}

public sealed class PhotoCaption {
    public int AuthorId { get; set; }
    public string Photo { get; set; } = "";
    public string Caption { get; set; } = "";
}
