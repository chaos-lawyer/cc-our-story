// Licensed under the MIT License.
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Core.Models;
using OurStory.Data;
using OurStory.Services.Anniversaries;

namespace OurStory.Web.Infrastructure;

public sealed record PlanKind(string Key, string Name, string Icon, string Example, string DateLabel,
    string Hint, string[] Ideas, AnniversaryKind Anniversary);

/// <summary>计划类型只提供填写灵感。分工、共同选择和提醒在所有计划中共用。</summary>
public static class PlanBook {
    public static IReadOnlyList<PlanKind> Kinds { get; } = [
        new("travel", "一起旅行", "map-pin", "去大理看一场日落", "出发日",
            "各挑一个想去的地方，再留半天随便走走。",
            ["各选一个最想去的地方", "比较车次和住处", "一起列行李清单"], AnniversaryKind.Travel),
        new("study", "一起备考", "book-heart", "一起准备春天的考试", "考试日",
            "约好各自的复习时间，也留一点互相打气的时间。",
            ["核对报名时间和材料", "约好这周的自习时间", "做一套题，互相讲讲错题"], AnniversaryKind.Milestone),
        new("wedding", "一起备婚", "heart", "一起去领证", "约定的日子",
            "忙着筹备的日子里，也给彼此留一个不聊婚礼的晚上。",
            ["选一个对我们有意义的日子", "商量两个人都舒服的预算", "穿着婚礼那天的鞋走一走"], AnniversaryKind.Promise),
        new("custom", "自定义", "plus", "把阳台变成小花园", "目标日",
            "给想一起做的事起个名字，第一步可以很小。",
            ["各说一个最期待的画面", "商量第一步和分工", "约个时间看看进展"], AnniversaryKind.Promise)
    ];

    public static PlanKind? Find(string? key) => Kinds.FirstOrDefault(k => k.Key == key);
    public static PlanKind KindOf(SharedPlan plan) => Find(plan.Kind) ?? Find("custom")!;
    public static string SuggestedKind(AnniversaryKind kind) => kind switch {
        AnniversaryKind.Wedding => "wedding",
        AnniversaryKind.Travel => "travel",
        _ => "custom"
    };
    // 只建议默认值。清单手写内容和改过的灵感都可以在建计划时换类型。
    public static string SuggestedKind(int? ideaId, string title) {
        var idea = ideaId.HasValue ? ChecklistIdeas.All.FirstOrDefault(i => i.Id == ideaId && i.Title == title) : null;
        if (idea?.Group == "旅行路上") return "travel";
        if (idea?.Group == "领证备婚") return "wedding";
        bool Has(params string[] words) => words.Any(word => title.Contains(word, StringComparison.Ordinal));
        if (Has("婚礼", "婚纱", "领证", "备婚", "婚宴")) return "wedding";
        if (Has("备考", "考试", "考研", "自习", "考证", "复习")) return "study";
        if (Has("旅行", "旅游", "自驾", "出游", "行程", "度假", "看海", "露营") ||
            (idea == null && (Has("想去", "一起去") || title.StartsWith('去')))) return "travel";
        return "custom";
    }

    public static string WishLink(int item) => $"/checklist?focus={item}#item-{item}";

    internal static IQueryable<ChecklistPlan> Wishes(OurStoryDbContext db, int relationship) =>
        db.ChecklistPlans.Where(l => l.Item.RelationshipId == relationship && l.Plan.RelationshipId == relationship &&
            l.Item.RemovedAt == null);

    public static DateOnly? Date(SharedPlan plan) => plan.AnniversaryOrdinal > 0
        ? plan.TargetDate : plan.Anniversary?.AnniversaryDate ?? plan.TargetDate;

    internal static string? TravelReturnError(DateOnly? departure, DateOnly? returnDate) {
        if (returnDate == null) return null;
        if (departure == null) return "填写返程日之前，请先定好出发日。";
        if (returnDate.Value.Year is < 1902 or > 2099) return "返程日请选 1902 至 2099 年之间的一天。";
        return returnDate < departure ? "返程日不能早于出发日。当天往返可以选同一天。" : null;
    }

    public static int NextOrdinal(AnniversaryOccurrence day) => day.RepeatYearly ? day.Years : 0;

    internal static Task<Anniversary> RememberAsync(IAnniversaryService dates, PlanKind kind, string title,
        DateOnly date, int me, CancellationToken ct) => dates.CreateAsync(new AnniversaryEditModel {
            Title = title, AnniversaryDate = date, Kind = kind.Anniversary, IsPrivate = true, RepeatYearly = false
        }, me, ct);

    public static string Link(int? project, int? item = null) => "/plans/detail" +
        (project.HasValue ? $"?project={project}" : "") + (item.HasValue ? $"#plan-{item}" : "");

    // 未分组的旧事项只有作者信息。已归入计划的事项还必须属于当前关系。
    internal static IQueryable<WeddingPlan> Items(OurStoryDbContext db, TogetherService.Pair pair) =>
        db.WeddingPlans.Where(p => (p.AuthorId == pair.Boy || p.AuthorId == pair.Girl) &&
            (p.SharedPlanId == null || p.SharedPlan!.RelationshipId == pair.Id));
    internal static IQueryable<WeddingPlan> ActiveItems(OurStoryDbContext db, TogetherService.Pair pair) =>
        Items(db, pair).Where(p => p.SharedPlanId == null || !p.SharedPlan!.Archived);
}
