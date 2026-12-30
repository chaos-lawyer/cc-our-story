// Copyright (c) 2026 Keeleycenc.
// Licensed under the MIT License.
// See LICENSE file in the project root for full license information.

using OurStory.Core;
using OurStory.Core.Models;

namespace OurStory.Web.Infrastructure;

/// <summary>
/// 心愿状态和核销方式显示
/// </summary>
public static class ShopDisplay {
    /// <summary>
    /// 获取状态的中文名
    /// </summary>
    public static string StatusName(ShopItemStatus status) => status switch {
        ShopItemStatus.Listed => "上架中",
        ShopItemStatus.Redeemed => "可以约啦",
        ShopItemStatus.PendingConfirm => "待确认",
        ShopItemStatus.Used => "已完成",
        ShopItemStatus.ListingExpired => "未兑换且过期",
        ShopItemStatus.Expired => "已过期",
        ShopItemStatus.Withdrawn => "已收回",
        _ => "未知"
    };

    public static string WishStatus(ShopItemCard item, int? userId) {
        if (item.Status != ShopItemStatus.Redeemed) return StatusName(item.Status);
        if (item.ProposedById is { } proposer) return proposer == userId ? "等对方回应" : "等你回应";
        return item.AgreedDate.HasValue ? "约好了" : StatusName(item.Status);
    }

    /// <summary>
    /// 获取状态对应的图标
    /// </summary>
    public static string StatusIcon(ShopItemStatus status) => status switch {
        ShopItemStatus.Listed => "store",
        ShopItemStatus.Redeemed => "ticket",
        ShopItemStatus.PendingConfirm => "hourglass",
        ShopItemStatus.Used => "circle-check",
        _ => "ban"
    };

    /// <summary>
    /// 获取状态标签的样式后缀，配色写在样式表里
    /// </summary>
    public static string StatusTone(ShopItemStatus status) => status switch {
        ShopItemStatus.Listed => "listed",
        ShopItemStatus.Redeemed => "redeemed",
        ShopItemStatus.PendingConfirm => "pending",
        ShopItemStatus.Used => "used",
        _ => "dead"
    };

    /// <summary>
    /// 获取核销方式的中文名
    /// </summary>
    public static string RedeemName(ShopRedeemMode mode) =>
        mode == ShopRedeemMode.Instant ? "直接完成" : "双方确认";

    /// <summary>
    /// 获取核销方式的说明
    /// </summary>
    public static string RedeemHint(ShopRedeemMode mode) => mode == ShopRedeemMode.Instant
        ? "收到心愿的人可以直接标记完成"
        : "两个人都确认后，心愿就实现了";

    /// <summary>
    /// 获取一条心意流水的名称
    /// </summary>
    public static string ReasonName(HeartPointReason reason) => reason switch {
        HeartPointReason.DailyVisit => "每天都上线，爱你不掉线",
        HeartPointReason.DailyHeartbeat => "每多想你一次，就多喜欢你一点",
        HeartPointReason.DailyHeartbeatFull => "今天也没什么特别，只是想了你好多次",
        HeartPointReason.MomentPublished => "点点滴滴",
        HeartPointReason.AnniversaryPublished => "纪念日",
        HeartPointReason.Purchase => "兑换心愿",
        HeartPointReason.AffinityAnswer => "心有灵犀答题",
        HeartPointReason.AnniversaryDay => "为今天留下一点心意",
        _ => "藏在心里的爱"
    };

    /// <summary>
    /// 获取一条心意流水的图标
    /// </summary>
    public static string ReasonIcon(HeartPointReason reason) => reason switch {
        HeartPointReason.DailyVisit => "sun",
        HeartPointReason.DailyHeartbeat => "heart",
        HeartPointReason.DailyHeartbeatFull => "sparkles",
        HeartPointReason.MomentPublished => "camera",
        HeartPointReason.AnniversaryPublished => "calendar-heart",
        HeartPointReason.Purchase => "hand-heart",
        HeartPointReason.AffinityAnswer => "sparkles",
        HeartPointReason.AnniversaryDay => "calendar-heart",
        _ => "coins"
    };

    /// <summary>
    /// 没有封面时，按标题挑一格底色，同一件心愿每次看到的都一样
    /// </summary>
    public static string CoverTone(int id) => (id % 6) switch {
        0 => "peach",
        1 => "mint",
        2 => "blue",
        3 => "rose",
        4 => "lilac",
        _ => "gold"
    };
}
