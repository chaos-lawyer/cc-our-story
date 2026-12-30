// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Core.Time;
using OurStory.Data;

namespace OurStory.Web.Infrastructure;

public sealed record ChecklistLine(string Title, bool Done = false, int? IdeaId = null);
public sealed record ChecklistChange(string Message, int? Focus = null, bool Saved = false);
public sealed record ChecklistEdit(string Title, string Note, DateOnly? CompletedOn, byte[]? Picture, bool RemovePicture);
public sealed record ChecklistRow(int Id, int Version, string Title, string Note, bool Done, DateOnly? CompletedOn, bool HasPicture) {
    public int? IdeaId { get; init; }
}
public sealed record ChecklistPlanLink(int Project, string Title, string Kind, bool Archived);

/// <summary>所有读写（包括缩略图和回收站）均以当前账号所属的有效关系为界。</summary>
public sealed class CoupleChecklist(OurStoryDbContext db, SiteClock clock) {
    private IQueryable<int> Relationships(int me) =>
        db.Users.Where(u => u.Id == me && u.IsActive && (u.Role == UserRole.Boy || u.Role == UserRole.Girl)
            && u.CoupleRelationshipId != null && u.CoupleRelationship!.IsActive)
            .Select(u => u.CoupleRelationshipId!.Value);

    private IQueryable<ChecklistItem> Items(int me) =>
        db.ChecklistItems.Where(i => Relationships(me).Contains(i.RelationshipId));

    public Task<bool> AllowedAsync(int me, CancellationToken ct) => Relationships(me).AnyAsync(ct);

    public async Task<(int Done, int Total)> ProgressAsync(int me, CancellationToken ct) {
        var result = await Items(me).Where(i => i.RemovedAt == null).GroupBy(i => i.RelationshipId)
            .Select(g => new { Total = g.Count(), Done = g.Count(x => x.Done) }).SingleOrDefaultAsync(ct);
        return result == null ? (0, 0) : (result.Done, result.Total);
    }

    public Task<List<ChecklistRow>> RowsAsync(int me, bool trash, CancellationToken ct) =>
        Items(me).AsNoTracking().Where(i => (i.RemovedAt != null) == trash)
            .OrderByDescending(i => i.RemovedAt).ThenBy(i => i.SortOrder).ThenBy(i => i.Id)
            .Select(i => new ChecklistRow(i.Id, i.Version, i.Title, i.Note, i.Done, i.CompletedOn, i.Picture != null) { IdeaId = i.IdeaId })
            .ToListAsync(ct);

    public async Task<Dictionary<int, ChecklistPlanLink>?> PlansAsync(int me, int[] ids, CancellationToken ct) {
        if (await new TogetherService(db, clock).PairAsync(me, ct) is not { } pair) return null;
        return await PlanBook.Wishes(db, pair.Id).Where(l => ids.Contains(l.ChecklistItemId))
            .Select(l => new { l.ChecklistItemId, l.SharedPlanId, l.Plan.Title, l.Plan.Kind, l.Plan.Archived })
            .ToDictionaryAsync(l => l.ChecklistItemId,
                l => new ChecklistPlanLink(l.SharedPlanId, l.Title, l.Kind, l.Archived), ct);
    }

    public Task<byte[]?> PhotoAsync(int me, int id, int version, CancellationToken ct) =>
        Items(me).AsNoTracking().Where(i => i.Id == id && i.Version == version && i.RemovedAt == null && i.Picture != null)
            .Select(i => i.Picture!.Content).SingleOrDefaultAsync(ct);

    public async Task<HashSet<int>> UsedIdeasAsync(int me, CancellationToken ct) {
        var active = await Items(me).Where(i => i.RemovedAt == null).Select(i => new { i.IdeaId, i.Title }).ToListAsync(ct);
        var ids = active.Where(i => i.IdeaId != null).Select(i => i.IdeaId!.Value).ToHashSet();
        var names = active.Select(i => i.Title).ToHashSet(StringComparer.OrdinalIgnoreCase);
        ids.UnionWith(ChecklistIdeas.All.Where(i => names.Contains(i.Title)).Select(i => i.Id));
        return ids;
    }

    public static IEnumerable<ChecklistLine> ParseLines(string input) {
        foreach (var raw in input.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)) {
            var text = raw.StartsWith("- ") || raw.StartsWith("* ") ? raw[2..].TrimStart() : raw;
            var done = text.StartsWith("[x]", StringComparison.OrdinalIgnoreCase);
            if (done || text.StartsWith("[ ]", StringComparison.Ordinal)) text = text[3..].Trim();
            yield return new ChecklistLine(text, done);
        }
    }

    private static bool ValidTitle(string title) => title.Length is > 0 and <= 100 && !title.Any(char.IsControl);

    public async Task<ChecklistChange> AddAsync(int me, IEnumerable<ChecklistLine> lines, CancellationToken ct) {
        var input = lines.Take(101).ToArray();
        if (input.Length == 0) return new("先写下或选中一件想做的事。");
        if (input.Length > 100) return new("一次最多添加 100 件事，请分批添加。");
        foreach (var (index, line) in input.Index()) {
            if (!ValidTitle(line.Title.Trim())) return new($"第 {index + 1} 件事需要 1 到 100 个字。请修改后再试。");
        }

        // SQLite 写事务覆盖去重、分配顺序和保存，双方同时选同一组灵感也只写入一份。
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var relation = await Relationships(me).SingleOrDefaultAsync(ct);
        if (relation == 0) return new("当前无法访问清单。");
        var existing = await Items(me).Select(i => new { i.SortOrder, i.IdeaId, i.Title, i.RemovedAt }).ToListAsync(ct);
        var active = existing.Where(i => i.RemovedAt == null);
        var names = active.Select(i => i.Title).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ids = active.Select(i => i.IdeaId).ToHashSet();
        var order = existing.Select(i => i.SortOrder).DefaultIfEmpty().Max();
        var added = new List<ChecklistItem>();
        foreach (var line in input) {
            var title = line.Title.Trim();
            if (line.IdeaId.HasValue && ids.Contains(line.IdeaId) || !names.Add(title)) continue;
            ids.Add(line.IdeaId);
            added.Add(new ChecklistItem { RelationshipId = relation, Title = title, IdeaId = line.IdeaId,
                Done = line.Done, SortOrder = ++order });
        }
        if (added.Count == 0) return new("清单里已经有了，没有重复添加。");
        db.AddRange(added);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        var skipped = input.Length - added.Count;
        return new($"已添加 {added.Count} 件事。" + (skipped == 0 ? "" : $"跳过 {skipped} 件重复项。"), added[0].Id, true);
    }

    public async Task<ChecklistChange> ChangeAsync(int me, int id, int version, string action,
        ChecklistEdit? edit, CancellationToken ct) {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var item = await Items(me).SingleOrDefaultAsync(i => i.Id == id, ct);
        if (item == null) return new("没有找到这件事，请刷新清单。");
        if (item.Version != version) return new("另一边刚改过这件事。已保留最新版本，请核对后再保存。", id);
        if ((item.RemovedAt != null) != (action is "restore" or "purge")) return new("这件事已不在当前列表。");
        var active = Items(me).Where(i => i.RemovedAt == null && i.Id != id);
        int? focus = id;
        string message;
        switch (action) {
            case "edit" when edit != null:
                var title = edit.Title.Trim();
                if (!ValidTitle(title) || edit.Note.Length > 500) return new("标题需要 1 到 100 个字，备注最多 500 字。", id);
                if (edit.CompletedOn > clock.Today || edit.CompletedOn?.Year < 1900) return new("请选择从 1900 年到今天之间的日期。", id);
                if ((await active.Select(i => i.Title).ToListAsync(ct)).Contains(title, StringComparer.OrdinalIgnoreCase))
                    return new("这件事已经在清单里了，换一个名字吧。", id);
                if (edit.RemovePicture && edit.Picture != null) return new("更换和移除照片只能选一项。", id);
                item.Title = title;
                item.Note = edit.Note.Trim();
                item.CompletedOn = edit.CompletedOn;
                if (edit.CompletedOn.HasValue) item.Done = true;
                if (edit.RemovePicture || edit.Picture != null) {
                    await db.Entry(item).Reference(i => i.Picture).LoadAsync(ct);
                    if (edit.Picture != null) {
                        item.Picture ??= new ChecklistPicture();
                        item.Picture.Content = edit.Picture;
                    } else if (item.Picture != null) db.Remove(item.Picture);
                }
                message = "修改已保存。";
                break;
            case "toggle":
                item.Done = !item.Done;
                item.CompletedOn = item.Done ? clock.Today : null;
                message = item.Done ? "又一起完成了一件事。" : "已放回想做的事，备注和照片都还在。";
                break;
            case "up" or "down":
                var neighbor = action == "up"
                    ? await active.Where(i => i.SortOrder < item.SortOrder).OrderByDescending(i => i.SortOrder).FirstOrDefaultAsync(ct)
                    : await active.Where(i => i.SortOrder > item.SortOrder).OrderBy(i => i.SortOrder).FirstOrDefaultAsync(ct);
                if (neighbor == null) return new("已经到头了。", id);
                (item.SortOrder, neighbor.SortOrder) = (neighbor.SortOrder, item.SortOrder);
                neighbor.Version++;
                message = "顺序已更新。";
                break;
            case "remove":
                item.RemovedAt = SiteClock.UtcNow;
                message = "已移入回收站，随时可以恢复。";
                focus = null;
                break;
            case "restore":
                if ((await active.Select(i => i.Title).ToListAsync(ct)).Contains(item.Title, StringComparer.OrdinalIgnoreCase))
                    return new("清单里已有同名的事。请先改名再恢复这条。");
                item.RemovedAt = null;
                message = "已恢复到清单。";
                break;
            case "purge":
                db.Remove(item);
                message = "已永久删除这件事和对应照片。";
                focus = null;
                break;
            default: return new("请重新选择操作。");
        }
        item.Version++;
        try {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        } catch (DbUpdateConcurrencyException) {
            return new("另一边刚刚修改了清单，请重新核对。");
        }
        return new(message, focus, true);
    }
}
