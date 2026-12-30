// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Services.Shop;

namespace OurStory.Web.Infrastructure;

public sealed record WeekendIdea(int Id, string Title, string Detail, string Icon);
public sealed record WeekendPlan(int Id, string Title, DateOnly? Proposed, DateOnly? Agreed, DateOnly? Finished, bool Withdrawn);
public sealed record WeekendView(DateOnly Saturday, bool Open, IReadOnlyList<WeekendIdea> Mine, IReadOnlyList<WeekendIdea> Theirs,
    IReadOnlyList<WeekendIdea> Matches, bool PartnerSubmitted, WeekendPlan? Plan, int? ChecklistId, IReadOnlyList<DateOnly> History) {
    public bool Revealed => Mine.Count != 0 && PartnerSubmitted;
}

public sealed partial class TogetherService {
    public static IReadOnlyList<WeekendIdea> Ideas { get; } = [
        new(1, "沿河走到日落", "带上两杯热饮，慢慢走。", "sun"),
        new(2, "在家开小影院", "你挑片，我准备零食。", "moon-star"),
        new(3, "逛早市做顿饭", "各挑一种没做过的食材。", "store"),
        new(4, "去看一场展览", "各自选一件最喜欢的作品。", "image"),
        new(5, "坐车去陌生街区", "逛到哪儿，就在哪儿吃午饭。", "map-pin"),
        new(6, "在书店待一下午", "给彼此挑一本想推荐的书。", "book-heart"),
        new(7, "草地上的野餐", "带点水果，躺着看云。", "heart"),
        new(8, "把老照片洗出来", "给最喜欢的一张写上日期。", "camera"),
        new(9, "一起动一动", "骑车、打球，累了就休息。", "sparkles"),
        new(10, "睡到自然醒", "不设闹钟，不赶行程。", "house")
    ];

    public static DateOnly Saturday(DateOnly day) => Start(day, HabitPeriod.Week).AddDays(5);

    private IQueryable<WeekendRound> Rounds(Pair pair) => db.WeekendRounds.Where(r => r.RelationshipId == pair.Id &&
        r.BoyId == pair.Boy && r.GirlId == pair.Girl);

    private static int OwnChoices(WeekendRound r, int me) => me == r.BoyId ? r.BoyChoices : r.GirlChoices;
    private static bool Ready(WeekendRound r) => r.BoyChoices != 0 && r.GirlChoices != 0;
    private static List<WeekendIdea> Choices(int mask) => Ideas.Where(i => (mask & (1 << i.Id)) != 0).ToList();
    private bool Open(DateOnly date) => date == Saturday(clock.Today) || date == Saturday(clock.Today).AddDays(7);

    public async Task<IReadOnlyDictionary<int, DateOnly>> WeekendDatesAsync(int me, CancellationToken ct) {
        var pair = await PairAsync(me, ct);
        if (pair == null) return new Dictionary<int, DateOnly>();
        return await Rounds(pair).Where(r => r.ShopItemId != null)
            .Select(r => new { Id = r.ShopItemId!.Value, r.Saturday }).ToDictionaryAsync(i => i.Id, i => i.Saturday, ct);
    }

    public async Task<WeekendView?> WeekendAsync(int me, DateOnly date, CancellationToken ct) {
        var pair = await PairAsync(me, ct);
        if (pair == null) return null;
        var rounds = Rounds(pair).AsNoTracking();
        var round = await rounds.SingleOrDefaultAsync(r => r.Saturday == date, ct);
        if (round == null && !Open(date)) return null;
        var mine = round == null ? 0 : OwnChoices(round, me);
        var theirs = round == null ? 0 : OwnChoices(round, pair.Other(me));
        var history = await rounds.OrderByDescending(r => r.Saturday).Select(r => r.Saturday).ToListAsync(ct);
        WeekendPlan? plan = null;
        int? checklist = null;
        if (round?.ShopItemId is { } itemId) {
            var item = await db.ShopItems.AsNoTracking().SingleOrDefaultAsync(i => i.Id == itemId &&
                ((i.SellerId == pair.Boy && i.BuyerId == pair.Girl) || (i.SellerId == pair.Girl && i.BuyerId == pair.Boy)), ct);
            if (item != null) plan = new(item.Id, item.Title, item.DateProposal, item.AgreedDate,
                item.UsedAt is { } t ? DateOnly.FromDateTime(clock.ToLocal(t)) : null, item.Status == ShopItemStatus.Withdrawn);
            if (round.ChecklistItemId is { } id && await db.ChecklistItems.AnyAsync(i => i.Id == id &&
                i.RelationshipId == pair.Id && i.RemovedAt == null, ct)) checklist = id;
        }
        return new(date, Open(date), Choices(mine), mine != 0 ? Choices(theirs) : [], Choices(mine & theirs),
            theirs != 0, plan, checklist, history);
    }

    public async Task<TogetherChange> VoteAsync(int me, DateOnly date, int[] choices, CancellationToken ct) {
        if (!Open(date) || choices.Length != 3 || choices.Distinct().Count() != 3 || choices.Any(c => !Ideas.Any(i => i.Id == c)))
            return new(false, "请在这个周末或下个周末选出三件不同的事。");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var pair = await PairAsync(me, ct);
        if (pair == null) return Unavailable;
        var round = await db.WeekendRounds.SingleOrDefaultAsync(r => r.RelationshipId == pair.Id && r.Saturday == date, ct);
        if (round == null) {
            round = new() { RelationshipId = pair.Id, Saturday = date, BoyId = pair.Boy, GirlId = pair.Girl };
            db.WeekendRounds.Add(round);
        }
        if (round.BoyId != pair.Boy || round.GirlId != pair.Girl || OwnChoices(round, me) != 0) return Unavailable;
        var mask = choices.Sum(id => 1 << id);
        if (pair.Boy == me) round.BoyChoices = mask;
        else round.GirlChoices = mask;
        round.Version++;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(true, Ready(round) ? "两个人都选好了。" : "已收好你的三个选择。");
    }

    public async Task<TogetherChange> PlanAsync(int me, DateOnly date, int idea, DateOnly when, IShopService shop, CancellationToken ct) {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var pair = await PairAsync(me, ct);
        if (pair == null || !Open(date) || when < clock.Today || (when != date && when != date.AddDays(1))) return Unavailable;
        var round = await Rounds(pair).SingleOrDefaultAsync(r => r.Saturday == date, ct);
        if (round == null || !Ready(round)) return Unavailable;
        if (round.ShopItemId is { } previous &&
            await db.ShopItems.AnyAsync(i => i.Id == previous && i.Status != ShopItemStatus.Withdrawn, ct))
            return new(false, "已经加入约会了，请到我的心愿确认或改期。");
        var match = Choices(round.BoyChoices & round.GirlChoices).SingleOrDefault(i => i.Id == idea);
        if (match == null) return new(false, "只能约双方都选中的活动。");
        var gift = await shop.PublishAsync(new ShopPublishModel {
            Title = match.Title, Description = $"周末默契 · {match.Detail}", Gift = true, OfferedDate = when
        }, me, ct);
        if (!gift.Success || gift.ItemId is not { } id) return new(false, gift.Message);
        round.ShopItemId = id;
        round.Version++;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(true, "已加入约会，等对方确认时间。", id);
    }

    public async Task<TogetherChange> KeepAsync(int me, DateOnly date, CancellationToken ct) {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var pair = await PairAsync(me, ct);
        if (pair == null) return Unavailable;
        var round = await Rounds(pair).SingleOrDefaultAsync(r => r.Saturday == date, ct);
        if (round?.ShopItemId is not { } id) return Unavailable;
        var item = await db.ShopItems.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id && i.Status == ShopItemStatus.Used &&
            ((i.SellerId == pair.Boy && i.BuyerId == pair.Girl) || (i.SellerId == pair.Girl && i.BuyerId == pair.Boy)), ct);
        if (item?.UsedAt is not { } finished) return Unavailable;
        var entries = db.ChecklistItems.Where(i => i.RelationshipId == pair.Id);
        if (round.ChecklistItemId is { } linked) {
            if (!await entries.AnyAsync(i => i.Id == linked && i.RemovedAt == null, ct))
                return new(false, "原来的记录在清单回收站里，可以先恢复。");
            return new(true, "这件事已经记在清单里了。", linked);
        }
        var day = DateOnly.FromDateTime(clock.ToLocal(finished));
        var title = $"{item.Title} · {day:yyyy-MM-dd}";
        var row = await entries.FirstOrDefaultAsync(i => i.Title == title && i.RemovedAt == null, ct);
        if (row == null) {
            row = new ChecklistItem { RelationshipId = pair.Id, Title = title, Done = true, CompletedOn = day,
                SortOrder = (await entries.MaxAsync(i => (int?)i.SortOrder, ct) ?? 0) + 1 };
            db.ChecklistItems.Add(row);
            await db.SaveChangesAsync(ct);
        } else if (!row.Done || row.CompletedOn != day) return new(false, "清单里已有同名记录，请先核对。");
        round.ChecklistItemId = row.Id;
        round.Version++;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(true, "已记入恋爱清单，可补一张照片。", row.Id);
    }
}
