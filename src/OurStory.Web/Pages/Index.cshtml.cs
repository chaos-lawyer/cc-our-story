// Copyright (c) 2026 Keeleycenc.
// Licensed under the MIT License.
// See LICENSE file in the project root for full license information.

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Core.Time;
using OurStory.Data;
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Models;
using OurStory.Services.Heartbeats;
using OurStory.Services.Affinity;
using OurStory.Services.Anniversaries;
using OurStory.Services.Cycles;
using OurStory.Services.Moments;
using OurStory.Services.Settings;
using OurStory.Services.Shop;
using OurStory.Web.Infrastructure;
using System.Security.Cryptography;

namespace OurStory.Web.Pages;

/// <summary>
/// 表示 IndexModel
/// </summary>
public class IndexModel(
    ISettingsService settingsService,
    IMomentService moments,
    IAnniversaryService anniversaries,
    IHeartbeatService heartbeats,
    IShopService shop,
    IAffinityService affinity,
    ICycleService cycles,
    VisitorIdentityAccessor visitors,
    HeartbeatTokenService tokens,
    MomentUnlockStore unlockStore,
    MemoryBook book,
    EditorDrafts drafts,
    OurStoryDbContext db, Mailbox box, CoupleChecklist checklist, CouplePacts pacts, PactReviews reviews,
    OurStory.Core.Time.SiteClock clock) : PageModel {
    public DateTimeOffset LoveStart => Site.LoveStartedAt == default ? default : clock.ToUtc(Site.LoveStartedAt);
    public int LoveDay => LoveTimeline.DayNumber(clock.LocalNow, Site.LoveStartedAt);
    public DateTimeOffset Midnight => clock.ToUtc(clock.Today.AddDays(1).ToDateTime(TimeOnly.MinValue));
    public int DaysTogether => LoveDay == 0 ? 0 : Math.Max(0, (DateTimeOffset.UtcNow - LoveStart).Days);

    public IReadOnlyList<MemoryEntry> Memories { get; private set; } = [];

    /// <summary>
    /// 执行 Site 操作
    /// </summary>
    public SiteSettings Site { get; private set; } = new();

    /// <summary>
    /// 获取或设置 LatestMoments
    /// </summary>
    public IReadOnlyList<MomentCard> LatestMoments { get; private set; } = [];

    /// <summary>
    /// 获取或设置 MomentsCount
    /// </summary>
    public int MomentsCount { get; private set; }

    /// <summary>
    /// 获取或设置可见纪念日数量
    /// </summary>
    public int AnniversariesCount { get; private set; }

    /// <summary>
    /// 获取或设置商城里上架中的心愿数量
    /// </summary>
    public int ShopCount { get; private set; }

    /// <summary>
    /// 获取或设置首页展示的最新心愿
    /// </summary>
    public IReadOnlyList<ShopItemCard> LatestShopItems { get; private set; } = [];

    /// <summary>
    /// 执行 Heartbeat 操作
    /// </summary>
    public HeartbeatSummary Heartbeat { get; private set; } = new();

    /// <summary>
    /// 获取或设置 HeartbeatToken
    /// </summary>
    public string HeartbeatToken { get; private set; } = string.Empty;

    /// <summary>
    /// 每次打开首页随机挑一句
    /// </summary>
    public string LoveLetter { get; private set; } = string.Empty;

    public sealed record TaskLink(string Url, string Label, string Detail);
    public sealed record ReminderHeading(string Title, string Url, string LinkText) {
        public static readonly ReminderHeading Today = new("今天", "/calendar", "看今天");
        public static readonly ReminderHeading Mixed = new("近期提醒", "/calendar", "看日历");

        public static ReminderHeading ForDate(DateOnly date, DateOnly today) =>
            (date.DayNumber - today.DayNumber) switch {
                0 => Today,
                1 => new("明天", CalendarLinks.Day(date), "看明天"),
                _ => new($"{date:M 月 d 日}", CalendarLinks.Day(date), "看日历")
            };
    }

    public sealed record Reminder(string Url, string Icon, string Title, string Detail, TaskLink[]? Tasks = null) {
        public ReminderHeading Heading { get; init; } = ReminderHeading.Today;
    }
    public string HomeLine { get; private set; } = "";
    public string? HomeLineUrl { get; private set; }
    public List<Reminder> Today { get; } = [];
    public Dictionary<string, string> PinStatus { get; } = [];
    public bool Welcome { get; private set; }
    public bool HasDrafts { get; private set; }

    // 仅在访客视图加载公开商城。情侣首页只取与本次登录相关的提醒。
    private async Task LoadTodayAsync(int me, IReadOnlyList<AnniversaryOccurrence> dates, CancellationToken ct) {
        var today = clock.Today;
        var progress = await checklist.ProgressAsync(me, ct);
        if (progress.Total > 0) PinStatus["checklist"] = $"已完成 {progress.Done} / {progress.Total} 件";
        PinStatus["affinity"] = await affinity.GetTodayStatusAsync(me, User.Role(), ct);
        PinStatus["cycles"] = await cycles.GetHomeStatusAsync(me, ct);

        Welcome = await settingsService.GetRawAsync("home.new", ct) == "1"
            && await settingsService.GetRawAsync($"home.intro.{me}", ct) == null;
        Memories = await book.OnThisDayAsync(me, today, ct);
        HomeLine = Site.HomeSentence;
        HasDrafts = await drafts.HasAnyAsync(me, ct);
        var together = new TogetherService(db, clock);
        var pair = await together.PairAsync(me, ct);
        if (pair == null) return;
        var partner = pair.Other(me);

        // 有具体对象时保留带定位的链接。栏目本身的提醒可合并到同地址常用项。
        void Notify(string key, string detail) {
            var place = SiteNavigation.Get(key);
            PinStatus[key] = detail;
            Today.Add(new(place.Url, place.Icon, place.Name, detail));
        }

        var received = box.Received(me, partner);
        var unread = received.Where(n => !n.Seen);
        var letter = await unread.OrderByDescending(n => n.SentAt).ThenBy(n => n.Id)
            .Select(n => new { n.Id, Count = unread.Count() }).FirstOrDefaultAsync(ct);
        if (letter != null) {
            Today.Add(new($"/letters?focus={letter.Id}#note-{letter.Id}", "mail",
                letter.Count == 1 ? "有一封写给你的信" : $"有 {letter.Count} 封未读来信", "读一读，回一句"));
        }

        var next = dates.Where(d => d.DaysUntil is >= 0 and <= 7).MinBy(d => d.DaysUntil);
        var anniversary = dates.Where(d => d.DaysUntil is >= 0 and <= 7 && d.RepeatYearly && d.Years > 0 &&
            d.Kind is AnniversaryKind.Love or AnniversaryKind.Wedding or AnniversaryKind.FirstMeeting).MinBy(d => d.DaysUntil);
        await PersonalLineAsync(me, partner, today, anniversary, ct);
        var plans = await AgendaAsync(pair, me, today, ct);
        if (plans.Current != null) Today.Add(plans.Current);
        if (next is { IsToday: true }) Today.Add(new(next.Url, "calendar-heart", next.Title, "就是今天"));
        var pendingAlbum = await db.FamilyAlbums.ForPair(me, partner)
            .Where(a => a.CreatorId == partner && a.ApprovedBy == null && a.ShareKey == null && a.Expires > SiteClock.UtcNow)
            .OrderBy(a => a.Expires).Select(a => (Guid?)a.Id).FirstOrDefaultAsync(ct);
        if (pendingAlbum.HasValue) Today.Add(new($"/family#album-{pendingAlbum}", "image",
            "有一组照片等你确认", "一起看看，再决定是否分享"));
        var later = await received.CountAsync(n => n.Seen && n.ReplyLater, ct);
        if (later > 0) Today.Add(new("/letters?view=later#inbox", "mail", $"有 {later} 封信留着晚点回", "有空时，慢慢写"));

        var startOfDay = clock.ToUtc(today.ToDateTime(TimeOnly.MinValue));
        var gift = await db.ShopItems.AsNoTracking().Where(x => x.Status == ShopItemStatus.Redeemed
            && ((x.BuyerId == me && x.SellerId == partner) || (x.BuyerId == partner && x.SellerId == me))
            && (x.AgreedDate == today || (x.ProposedById == partner && x.DateProposal >= today)
                || (x.BuyerId == me && x.Price == 0 && x.PurchasedAt >= startOfDay && x.AgreedDate == null)))
            .OrderByDescending(x => x.AgreedDate == today).ThenByDescending(x => x.UpdatedAt)
            .Select(x => new { x.Id, x.AgreedDate, x.DateProposal, x.ProposedById }).FirstOrDefaultAsync(ct);
        if (gift != null) {
            var title = gift.AgreedDate == today ? "今天有个约会" :
                gift.ProposedById == partner && gift.DateProposal >= today ? "有个约会等你确认" : "收到一份心意";
            Today.Add(new($"/shop/warehouse?focus={gift.Id}", "gift", title, "去我的心愿看看"));
        }
        var ready = await box.Sealed(me).Where(n => n.OpenOn <= today && !n.AutoSend).OrderBy(n => n.OpenOn)
            .Select(n => (Guid?)n.Id).FirstOrDefaultAsync(ct);
        if (ready.HasValue) Today.Add(new($"/letters#sealed-{ready}", "mail", "有信等你亲手寄出", "再读一遍，准备好了就寄出"));

        var games = await Infrastructure.Games.GameRoom.Rooms(db, pair, 0)
            .CountAsync(r => (!r.Joined && r.PartnerId == me) || r.RematchBy == partner, ct);
        if (games > 0) Notify("games", $"有 {games} 个游戏邀请");
        var pending = await pacts.PendingCountAsync(me, ct);
        if (pending > 0) Today.Add(new("/pacts?view=mine", "hand-heart", "恋爱公约", $"有 {pending} 条等你商量"));
        if ((await reviews.NextAsync(me, ct))?.Date == today)
            Today.Add(new("/pacts/review", "history", "公约周年回顾", "一起读读当时的心愿"));

        var hints = await together.TodayAsync(me, ct);
        if (hints.WeekendNeedsReply) Notify("weekend", hints.WeekendText);
        else if (hints.WeekendText.Length > 0) PinStatus["weekend"] = hints.WeekendText;
        if (hints.NextWeekendInvite is {} saturday)
            Today.Add(new($"/weekend?date={saturday:yyyy-MM-dd}", "sun", "下周末，轮到你选啦", "都选好后再一起揭晓"));
        if (hints.RemainingHabits > 0) Notify("habits", $"今天可打卡 {hints.RemainingHabits} 项");
        else if (hints.ActiveHabits > 0) PinStatus["habits"] = "今天的打卡已完成";
        if (HasDrafts) Today.Add(new("/admin/moments?filter=drafts", "pen-line", "继续写", "有未完成的日记"));
        if (next is { IsToday: false, NextDate: { } nextDate })
            Today.Add(new(next.Url, "calendar-heart", next.Title, $"还有 {next.DaysUntil} 天") {
                Heading = ReminderHeading.ForDate(nextDate, today)
            });
        if (plans.Upcoming != null) Today.Add(plans.Upcoming);
        if (letter == null) {
            var hearts = await db.Heartbeats.CountAsync(h => h.UserId == partner && h.ClickDay == clock.TodayKey, ct);
            if (hearts > 0) Today.Add(new("/letters?text=我也想你#write", "heart", $"今天收到 {hearts} 次想念", "回一句「我也想你」"));
        }
    }

    private async Task<(Reminder? Current, Reminder? Upcoming)> AgendaAsync(
        TogetherService.Pair pair, int me, DateOnly today, CancellationToken ct) {
        var items = PlanBook.ActiveItems(db, pair).AsNoTracking().Where(p => !p.Done);
        var end = today.AddDays(7);
        var rows = await items.Where(p => p.Due <= today)
            .OrderByDescending(p => p.Due).ThenBy(p => p.AssignedTo == me ? 0 : p.AssignedTo == null ? 1 : 2)
            .ThenBy(p => p.Id).Select(p => new { p.Id, p.SharedPlanId, p.Due, p.AssignedTo, p.Title }).ToListAsync(ct);
        var count = rows.Count(p => p.Due == today);
        var mine = rows.Count(p => p.Due == today && p.AssignedTo == me);
        var waiting = rows.Count - count;
        var other = Site.RoleName(me == pair.Boy ? UserRole.Girl : UserRole.Boy);
        string Who(int? id) => id == me ? "我来" : id == null ? "一起" : other;
        string Detail(DateOnly due, int? assigned, ReminderHeading heading) =>
            heading.Title + (due < today ? " · 换个时间" : "") + " · " + Who(assigned);
        Reminder? current = null;
        if (rows.Count == 1) {
            var p = rows[0];
            var day = ReminderHeading.ForDate(p.Due, today);
            current = new(PlanBook.Link(p.SharedPlanId, p.Id), "users-round", p.Title,
                Detail(p.Due, p.AssignedTo, day)) { Heading = day };
        } else if (rows.Count > 1) {
            var label = count == 0 ? $"有 {waiting} 件事，换个时间吧" :
                $"今天 {count} 件" + (mine == 0 ? "" : $" · 我负责 {mine} 件");
            var detail = rows[0].Title + (waiting == 0 || count == 0 ? "" : $" · 另有 {waiting} 件待改期");
            var links = rows.Select(p => new TaskLink(PlanBook.Link(p.SharedPlanId, p.Id), p.Title,
                Detail(p.Due, p.AssignedTo, ReminderHeading.ForDate(p.Due, today)))).ToArray();
            current = new("", "users-round", label, detail, links) {
                Heading = rows[0].Due == rows[^1].Due ? ReminderHeading.ForDate(rows[0].Due, today) : ReminderHeading.Mixed
            };
        }
        if (count != 0) return (current, null);
        var soon = await items.Where(p => p.Due > today && p.Due <= end).OrderBy(p => p.Due)
            .ThenBy(p => p.AssignedTo == me ? 0 : p.AssignedTo == null ? 1 : 2).ThenBy(p => p.Id)
            .Select(p => new { p.Id, p.SharedPlanId, p.Due, p.AssignedTo, p.Title }).FirstOrDefaultAsync(ct);
        if (soon == null) return (current, null);
        var upcoming = ReminderHeading.ForDate(soon.Due, today);
        return (current, new(PlanBook.Link(soon.SharedPlanId, soon.Id), "users-round",
            soon.Title, Detail(soon.Due, soon.AssignedTo, upcoming)) { Heading = upcoming });
    }

    private async Task PersonalLineAsync(int me, int partner, DateOnly today, AnniversaryOccurrence? next, CancellationToken ct) {
        // 保留两人自己写的首页寄语。动态文案只取当前两人可见的已发布内容。
        if (Site.HomeSentence != SiteSettings.DefaultHomeSentence) return;
        if (next != null) {
            HomeLine = next.IsToday ? $"今天是「{next.Title}」{next.Years} 周年。" :
                $"还有 {next.DaysUntil} 天，「{next.Title}」就满 {next.Years} 年了。";
            HomeLineUrl = next.Url;
        } else if (Memories.MaxBy(entry => entry.Date) is {} memory) {
            var ago = today.Year - memory.Date.Year;
            HomeLine = (ago == 1 ? "去年的今天" : $"{ago} 年前的今天") + $"，我们写下了《{memory.Title}》。";
            HomeLineUrl = memory.Url;
        } else {
            var from = clock.ToUtc(today.AddDays(-1).ToDateTime(TimeOnly.MinValue));
            var until = clock.ToUtc(today.ToDateTime(TimeOnly.MinValue));
            var story = await book.Published(me).Where(m => m.AuthorId == partner && m.MomentDate >= from && m.MomentDate < until)
                .OrderByDescending(m => m.Id).Select(m => new { m.Title, m.Slug }).FirstOrDefaultAsync(ct);
            if (story == null) {
                if (!Welcome) HomeLine = "";
                return;
            }
            var name = Site.RoleName(User.Role() == UserRole.Girl ? UserRole.Boy : UserRole.Girl);
            HomeLine = $"昨天，{name}写下了《{story.Title}》。";
            HomeLineUrl = "/moments/" + story.Slug;
        }
        if (HomeLine.Length > 44) HomeLine = "有一段属于我们的故事，今天想再读一遍。";
    }

    public async Task<IActionResult> OnGetTodayAsync(CancellationToken ct) {
        if (!User.IsOwner() || User.UserId() is not int me) return Forbid();
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers["X-Viewer-Id"] = me.ToString();
        Site = await settingsService.GetAsync(ct);
        await LoadTodayAsync(me, await anniversaries.GetForViewerAsync(true, ct), ct);
        return Partial("_HomeLinks", this);
    }

    /// <summary>
    /// 获取 IsGuest
    /// </summary>
    public bool IsGuest => Heartbeat.Role == "guest";

    /// <summary>
    /// 处理 GET 请求
    /// </summary>
    public async Task OnGetAsync(CancellationToken cancellationToken) {
        Site = await settingsService.GetAsync(cancellationToken);

        var viewer = new MomentViewer(User.IsOwner(), unlockStore.UnlockedIds(), User.UserId());
        LatestMoments = await moments.GetLatestAsync(3, viewer, cancellationToken);
        var dates = await anniversaries.GetForViewerAsync(User.IsOwner(), cancellationToken);
        AnniversariesCount = dates.Count;
        if (User.IsOwner() && User.UserId() is int me) {
            await LoadTodayAsync(me, dates, cancellationToken);
        } else {
            MomentsCount = await moments.CountPublishedAsync(cancellationToken);
            var latestShop = await shop.GetPageAsync(
                new ShopQuery(PageSize: 3, Status: ShopItemStatus.Listed),
                new ShopViewer(User.Role(), User.UserId()), cancellationToken);
            LatestShopItems = latestShop.Items;
            ShopCount = latestShop.TotalCount;
        }

        var who = await visitors.GetAsync(cancellationToken);
        Heartbeat = await heartbeats.GetSummaryAsync(who, cancellationToken);
        HeartbeatToken = tokens.Issue(who);

        LoveLetter = Site.LoveLetters.Count == 0
            ? string.Empty
            : Site.LoveLetters[RandomNumberGenerator.GetInt32(Site.LoveLetters.Count)];
    }

    /// <summary>
    /// 获取当前身份在页面上的显示名称
    /// </summary>
    public string RoleName() => Heartbeat.Role switch {
        "boy" => Site.BoyName,
        "girl" => Site.GirlName,
        _ => "路过的朋友"
    };
}
