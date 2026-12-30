// Licensed under the MIT License.
namespace OurStory.Core.Entities;

public enum HabitPeriod { Day, Week, Month }

public sealed class CoupleHabit {
    public int Id { get; set; }
    public int RelationshipId { get; set; }
    public string Title { get; set; } = "";
    public HabitPeriod Period { get; set; }
    public int Target { get; set; }
    public DateOnly StartedOn { get; set; }
    public int Version { get; set; } = 1;
    public List<HabitMark> Marks { get; } = [];
    public List<HabitPause> Pauses { get; } = [];
}

public sealed class HabitMark {
    public int HabitId { get; set; }
    public int UserId { get; set; }
    public DateOnly Day { get; set; }
    public int Count { get; set; }
}

public sealed class HabitPause {
    public int Id { get; set; }
    public int HabitId { get; set; }
    public DateOnly From { get; set; }
    public DateOnly? ResumedOn { get; set; }
}

/// <summary>由同一对账号参加的一轮默契。数字选项使用稳定的二进制位，不依赖界面排序。</summary>
public sealed class WeekendRound {
    public int RelationshipId { get; set; }
    public DateOnly Saturday { get; set; }
    public int BoyId { get; set; }
    public int GirlId { get; set; }
    public int BoyChoices { get; set; }
    public int GirlChoices { get; set; }
    public int Version { get; set; } = 1;
    public int? ShopItemId { get; set; }
    public int? ChecklistItemId { get; set; }
}
