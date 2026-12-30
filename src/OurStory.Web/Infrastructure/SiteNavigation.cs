// Licensed under the MIT License.
namespace OurStory.Web.Infrastructure;

/// <summary>前台共用的入口。Key 也用于首页常用项，改名和调整「更多」都不影响已保存的选择。</summary>
public static class SiteNavigation {
    public const int HomeLimit = 2;
    public const int DesktopLimit = 4;
    public static string[] DefaultHome => ["checklist", "plans"];
    public static string[] DefaultDesktop => ["anniversaries", "affinity"];

    public sealed record Place(string Key, string Url, string Icon, string Name, string Description,
        string? CalendarHint = null, string? Parent = null);
    public sealed record Group(string Key, string Title, IReadOnlyList<Place> Places);

    // 完整目录供自定义、旧设置、无脚本导航和日历使用。Parent 指定子页面在导航中的归属。
    public static IReadOnlyList<Place> Catalog { get; } = [
        new("checklist", "/checklist", "list-checks", "恋爱清单", "列出想一起做的事", "事项完成日"),
        new("plans", "/plans", "users-round", "一起计划", "分工与周末默契", "目标日和约定到期日"),
        new("habits", "/habits", "circle-check", "一起坚持", "给共同习惯打卡", "实际打卡记录"),
        new("pacts", "/pacts", "hand-heart", "恋爱公约", "写下我们说好的事"),
        new("letters", "/letters", "mail", "留言信箱", "寄纸条或定时信"),
        new("affinity", "/affinity", "sparkles", "心有灵犀", "每天回答同一题"),
        new("games", "/games", "gamepad", "一起玩", "双机或同屏玩一局"),
        new("shop", "/shop", "store", "心意商城", "换心愿、送情侣券", "双方确认的约会"),
        new("calendar", "/memories/calendar", "calendar-days", "双人日历", "按天看记录和安排"),
        new("anniversaries", "/anniversaries", "calendar-heart", "纪念日", "为重要日子倒数", "公历和农历纪念日"),
        new("cycles", "/cycles", "flower", "花信如期", "生理周期与预测"),
        new("weekend", "/weekend", "sun", "周末默契", "一起选周末约会", "周六的默契入口", "plans"),
        new("coupons", "/shop#coupons", "ticket", "情侣券", "写张券送给对方", "双方确认的约会", "shop"),
        new("collections", "/collections", "book-heart", "故事集", "整理主题纪念册", Parent: "memories"),
        new("tree", "/tree", "heart", "爱情树", "回看日记和清单", Parent: "memories")
    ];

    private static readonly Dictionary<string, Place> Places = Catalog.ToDictionary(item => item.Key);
    public static Place Get(string key) => Places[key];
    public static string ParentOf(string key) => Places.GetValueOrDefault(key)?.Parent ?? key;
    public static bool CanChoose(string area, string key) =>
        area is "home" or "desktop" && !string.IsNullOrEmpty(key) && Places.ContainsKey(key);

    public static IReadOnlyList<Group> Groups { get; } = [
        new("together", "一起做", [Get("checklist"), Get("plans"), Get("habits"), Get("pacts")]),
        new("heart", "互动与心意", [Get("letters"), Get("affinity"), Get("games"), Get("shop")]),
        new("dates", "重要日子", [Get("calendar"), Get("anniversaries"), Get("cycles")])
    ];

    private static readonly Place Home = new("home", "/", "house", "首页", "回到我们的小窝");
    private static readonly Place Moments = new("moments", "/moments", "camera", "点点滴滴", "翻看日记和照片", "可见的已发布日记");
    private static readonly Place GuestShop = Get("shop") with { Description = "看看公开的心愿" };

    // 仅提供链接和栏目说明。日历内容仍由 MemoryBook 和 CoupleDays 按原有权限汇总。
    public static IEnumerable<Place> CalendarDirectory => Catalog.Where(item => item.Key != "calendar").Prepend(Moments);

    // 访客只渲染公开入口，不能用样式隐藏私有链接。
    public static IReadOnlyList<Place> Desktop(bool owner, IReadOnlyList<string>? shortcuts = null) => owner
        ? [Home, Moments with { Name = "日记" }, new("memories", "/memories", "image", "回忆", "看相册、日历和年度回顾"),
            .. (shortcuts ?? DefaultDesktop).Select(Get)]
        : [Home, Moments, Get("anniversaries"), GuestShop];

    public static IReadOnlyList<Group> More(bool owner) => owner
        ? Groups
        : [new("heart", "互动与心意", [GuestShop])];
}
