// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Entities;

namespace OurStory.Web.Infrastructure;

public sealed record TravelSource(SharedPlan Plan, DateOnly SuggestedDate, IReadOnlySet<int> Wishes);
public sealed record TravelPreview(IReadOnlyList<ShelfItem> Items, bool Limited);

public sealed partial class StoryShelf {
    public Task<int?> TravelAlbumAsync(int me, int project, CancellationToken ct) =>
        Albums(me).Where(a => a.SharedPlanId == project).Select(a => (int?)a.Id).SingleOrDefaultAsync(ct);

    public async Task<TravelSource?> TravelAsync(int me, int project, CancellationToken ct) {
        var plan = await db.SharedPlans.AsNoTracking().Include(p => p.Anniversary)
            .SingleOrDefaultAsync(p => p.Id == project && p.Kind == "travel" && Relationships(me).Contains(p.RelationshipId), ct);
        if (plan == null) return null;
        var wishes = await PlanBook.Wishes(db, plan.RelationshipId).Where(w => w.SharedPlanId == project && w.Item.Done)
            .Select(w => new { w.ChecklistItemId, w.Item.CompletedOn }).ToListAsync(ct);
        var date = PlanBook.Date(plan) ?? wishes.Select(w => w.CompletedOn).Min() ?? clock.Today;
        return new(plan, date, wishes.Select(w => w.ChecklistItemId).ToHashSet());
    }

    // 按站点日期取双方已经发布的内容。日期不符的关联心愿单独标记，由两人自己决定要不要收进来。
    public async Task<TravelPreview> PreviewAsync(int me, TravelSource source, DateOnly from, DateOnly to, CancellationToken ct) {
        const int limit = 200;
        var lower = clock.ToUtc(from.ToDateTime(TimeOnly.MinValue));
        var upper = clock.ToUtc(to.AddDays(1).ToDateTime(TimeOnly.MinValue));
        var ids = await book.Published(me).Where(m => m.MomentDate >= lower && m.MomentDate < upper)
            .OrderBy(m => m.MomentDate).ThenBy(m => m.Id).Select(m => m.Id).Take(limit + 1).ToArrayAsync(ct);
        var diaries = (await book.SelectedAsync(me, ids, ct, groupPhotos: true)).Reverse().ToList();
        var pictures = MemoryBook.Album(diaries).Select(p => Diary(p.Story, p.Url));
        var linked = source.Wishes.ToArray();
        var checks = await CheckRows(Checks(me).Where(c => c.Done &&
                (linked.Contains(c.Id) || (c.CompletedOn >= from && c.CompletedOn <= to))), linked)
            .Take(limit + 1).ToListAsync(ct);
        var items = checks.Select(Check).Concat(diaries.Select(m => Diary(m))).Concat(pictures)
            .Take(limit + 1).ToList();
        return new(items.Take(limit).ToArray(), items.Count > limit);
    }

    // 预览不落库。确认时在同一事务内重新查来源及权限，同伴已收好则直接回到那一本。
    public async Task<(int Id, bool Created)?> CreateTravelAsync(int me, int project, int version, CollectionInfo info,
        string[] picked, CancellationToken ct) {
        if (info.Error != null || !info.IsTrip || info.StartDate is not { } from || info.EndDate is not { } to ||
            picked.Length is 0 or > 200) return null;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await TravelAlbumAsync(me, project, ct) is int existing) return (existing, false);
        if (await TravelAsync(me, project, ct) is not { } source || source.Plan.Version != version) return null;
        var preview = await PreviewAsync(me, source, from, to, ct);
        var options = preview.Items.ToDictionary(i => i.Key);
        if (picked.Any(k => !options.ContainsKey(k))) return null;
        var album = new StoryCollection { RelationshipId = source.Plan.RelationshipId, SharedPlanId = project, CreatedById = me };
        info.Apply(album);
        db.Add(album);
        await db.SaveChangesAsync(ct);
        foreach (var key in picked.Distinct()) db.Add(options[key].Select(album.Id));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (album.Id, true);
    }
}
