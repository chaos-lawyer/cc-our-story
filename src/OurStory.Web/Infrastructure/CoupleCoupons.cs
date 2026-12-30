// Licensed under the MIT License.
namespace OurStory.Web.Infrastructure;

public sealed record CoupleCoupon(string Key, string Title, string Message, string Icon) {
    public static IReadOnlyList<CoupleCoupon> All { get; } = [
        new("breakfast", "睡懒觉早餐券", "你多睡一会儿，我去买你爱吃的早餐。醒了再告诉我。", "sun"),
        new("dishes", "洗碗休假券", "今天吃完就去歇着，碗筷和灶台都交给我。", "house"),
        new("movie", "电影陪伴券", "你挑电影，我来准备零食，今晚一起把它看完。", "moon-star"),
        new("hug", "拥抱券", "想抱抱时就拿出这张券，等我们都准备好了再松手。", "heart"),
        new("massage", "肩颈按摩券", "挑个你想放松的晚上，我来给你揉揉肩。", "sparkles"),
        new("chores", "免做家务券", "今天的家务我包了。多出来的时间，留给你自己。", "house"),
        new("walk", "饭后散步券", "牵着手散步半小时，手机放进口袋，听你讲今天的事。", "map-pin"),
        new("listen", "只听你说券", "留一段不被打扰的时间。你慢慢说，我先听，不急着给建议。", "message-circle-heart"),
        new("snack", "夜宵跑腿券", "选一样你想吃的，我负责买回来，还会多带一双筷子。", "moon-star"),
        new("photo", "专属摄影券", "下次出门我来拍照，陪你挑到满意的那一张。", "camera"),
        new("rest", "独处一小时券", "这一小时你想怎么过都好，家里的小事先交给我。", "clock"),
        new("date", "约会全包券", "时间由你选，路线、订位和回家的安排让我来。", "calendar-heart")
    ];

    public string Url => "/admin/shop/publish?gift=true&coupon=" + Key;
}
