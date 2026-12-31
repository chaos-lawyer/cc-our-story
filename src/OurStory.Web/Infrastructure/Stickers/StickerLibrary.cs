// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Data;

namespace OurStory.Web.Infrastructure;

public sealed record StickerView(Guid Id, Guid AssetId, string Label, string Variant, string Alt,
    bool Animated, int SortOrder, bool Published, int Version) {
    // 上架位置和图像版本都要与选择时一致，禁止悄悄替换已经选好的图片。
    public string Token => $"{Id:N}:{AssetId:N}";
}

public sealed record StickerShelf(IReadOnlyList<StickerView> Entries, IReadOnlyList<Guid> Recent);
public sealed record StickerAdmin(IReadOnlyList<StickerView> Entries, IReadOnlyList<Guid> Archived, long Used, long Limit);

public sealed class StickerLibrary(OurStoryDbContext db, IConfiguration config) {
    private sealed record Pair(int RelationshipId, int PartnerId, UserRole Role);
    private long Limit => Math.Clamp(config.GetValue("Stickers:QuotaMiB", 128), 1, 1024) * 1024L * 1024L;

    private Task<Pair?> PairAsync(int me, CancellationToken ct) =>
        (from u in db.Users
         join p in db.Users on u.CoupleRelationshipId equals p.CoupleRelationshipId
         where u.Id == me && u.IsActive && p.IsActive && u.CoupleRelationshipId != null &&
             u.CoupleRelationship!.IsActive &&
             ((u.Role == UserRole.Boy && p.Role == UserRole.Girl) || (u.Role == UserRole.Girl && p.Role == UserRole.Boy))
         select new Pair(u.CoupleRelationshipId!.Value, p.Id, u.Role)).SingleOrDefaultAsync(ct);

    public async Task<bool> AllowedAsync(int me, CancellationToken ct) => await PairAsync(me, ct) != null;

    private IQueryable<StickerEntry> Entries(int relationship) =>
        db.Set<StickerEntry>().Where(e => e.RelationshipId == relationship);

    private IQueryable<StickerAsset> Assets(int relationship) =>
        db.Set<StickerAsset>().Where(a => a.RelationshipId == relationship);

    private IQueryable<StickerEntry> Selectable(Pair pair) {
        var variant = pair.Role == UserRole.Boy ? "boy" : "girl";
        return Entries(pair.RelationshipId).Where(e => e.Published && (e.Variant == variant || e.Variant == "couple"));
    }

    private static Task<List<StickerView>> Rows(IQueryable<StickerEntry> entries, CancellationToken ct) =>
        entries.AsNoTracking().Where(e => e.Asset.RelationshipId == e.RelationshipId)
            .OrderBy(e => e.SortOrder).ThenBy(e => e.Label).ThenBy(e => e.Variant)
            .Select(e => new StickerView(e.Id, e.AssetId, e.Label, e.Variant, e.Alt, e.Asset.Animation != null,
                e.SortOrder, e.Published, e.Version)).ToListAsync(ct);

    public async Task<StickerShelf> PickerAsync(int me, CancellationToken ct) {
        if (await PairAsync(me, ct) is not {} pair) return new([], []);
        var available = await Rows(Selectable(pair), ct);
        if (available.Count == 0) return new([], []);
        var used = await db.LoveNotes.Where(n => n.SenderId == me && n.RecipientId == pair.PartnerId &&
                n.SentAt != null && n.StickerAssetId != null)
            .OrderByDescending(n => n.SentAt).Take(30).Select(n => n.StickerAssetId!.Value).ToListAsync(ct);
        return new(available, used.Where(id => available.Any(e => e.AssetId == id)).Distinct().Take(8).ToList());
    }

    // 在寄信或封存的同一个事务内重新解析选择。旧信上已绑定的版本可以原样保留。
    public async Task<bool> BindAsync(LoveNote note, string? token, CancellationToken ct) {
        if (string.IsNullOrEmpty(token)) {
            note.StickerAssetId = null;
            note.StickerAlt = null;
            return true;
        }
        if (await PairAsync(note.SenderId, ct) is not {} pair || pair.PartnerId != note.RecipientId) return false;
        if (token == "keep")
            return note.StickerAssetId is Guid current && await Assets(pair.RelationshipId).AnyAsync(a => a.Id == current, ct);
        if (token.Split(':') is not [var item, var asset] ||
            !Guid.TryParseExact(item, "N", out var id) || !Guid.TryParseExact(asset, "N", out var image)) return false;
        var alt = await Selectable(pair).Where(e => e.Id == id && e.AssetId == image && e.Asset.RelationshipId == pair.RelationshipId)
            .Select(e => e.Alt).SingleOrDefaultAsync(ct);
        if (alt == null) return false;
        note.StickerAssetId = image;
        note.StickerAlt = alt;
        return true;
    }

    public async Task<byte[]?> ImageAsync(int me, string scope, Guid id, bool motion, CancellationToken ct) {
        if (await PairAsync(me, ct) is not {} pair) return null;
        var assets = Assets(pair.RelationshipId);
        switch (scope) {
            case "admin":
                // 两人均可管理这一关系的全部版本，地址本身不透露任何信件信息。
                assets = assets.Where(a => a.Id == id);
                break;
            case "pick":
                var entries = Selectable(pair);
                assets = assets.Where(a => entries.Any(e => e.Id == id && e.AssetId == a.Id));
                break;
            case "note":
                assets = assets.Where(a => db.LoveNotes.Any(n => n.Id == id && n.StickerAssetId == a.Id &&
                    ((n.SenderId == me && n.RecipientId == pair.PartnerId) ||
                     (n.RecipientId == me && n.SenderId == pair.PartnerId && n.SentAt != null && n.Seen))));
                break;
            default: return null;
        }
        return await assets.Select(a => motion ? a.Animation ?? a.Poster : a.Poster).SingleOrDefaultAsync(ct);
    }

    private IQueryable<StickerAsset> Unlisted(int relationship) =>
        Assets(relationship).Where(a => !db.Set<StickerEntry>().Any(e => e.AssetId == a.Id));

    private Task<long> UsedAsync(int relationship, CancellationToken ct) =>
        Assets(relationship).SumAsync(a => (long)a.Poster.Length + (a.Animation == null ? 0 : a.Animation.Length), ct);

    public async Task<StickerAdmin?> ManageAsync(int me, CancellationToken ct) {
        if (await PairAsync(me, ct) is not {} pair) return null;
        var relationship = pair.RelationshipId;
        return new(await Rows(Entries(relationship), ct),
            await Unlisted(relationship).Select(a => a.Id).ToListAsync(ct),
            await UsedAsync(relationship, ct), Limit);
    }

    public async Task<int> ImportAsync(int me, IReadOnlyList<StickerUpload> uploads, bool publish, CancellationToken ct) {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var relationship = await RequireAsync(me, ct);
        var entries = await Entries(relationship).AsNoTracking().ToListAsync(ct);
        var images = await Assets(relationship).Select(a => new { a.Id, a.Digest }).ToDictionaryAsync(a => a.Digest, a => a.Id, ct);
        var next = entries.Select(e => e.SortOrder).DefaultIfEmpty(0).Max();
        var added = 0;
        foreach (var upload in uploads) {
            StickerPacks.Validate(upload.Label, upload.Variant, upload.Alt);
            var label = upload.Label.Trim();
            var role = upload.Variant;
            var group = entries.Where(e => e.Label == label).ToList();
            if (group.FirstOrDefault(e => e.Variant == role) is {} existing &&
                images.TryGetValue(upload.Image.Digest, out var known) && known == existing.AssetId) continue;
            EnsurePair(group, role);
            if (entries.Count >= 256) throw new InvalidDataException("表情库最多收录 256 张，请先整理。");
            var asset = AddImage(relationship, images, upload.Image);
            var entry = new StickerEntry {
                Id = Guid.NewGuid(), RelationshipId = relationship, Label = label, Variant = role,
                Alt = upload.Alt.Trim(), SortOrder = group.FirstOrDefault()?.SortOrder ?? Math.Min(++next, 9999),
                Published = publish, Version = 1, AssetId = asset
            };
            db.Add(entry);
            entries.Add(entry);
            added++;
        }
        await SaveAsync(relationship, ct);
        await tx.CommitAsync(ct);
        return added;
    }

    private static void EnsurePair(IEnumerable<StickerEntry> group, string role) {
        if (group.Any(e => e.Variant == role || role == "couple" || e.Variant == "couple"))
            throw new InvalidDataException("已有同名版本，或这个动作已用作双人表情。请换个动作名，或直接替换现有版本。");
    }

    private async Task<int> RequireAsync(int me, CancellationToken ct) =>
        (await PairAsync(me, ct))?.RelationshipId ?? throw new InvalidDataException("仅两位有效主人可以管理专属表情。");

    private Guid AddImage(int relationship, Dictionary<string, Guid> known, StickerImage image) {
        if (known.TryGetValue(image.Digest, out var id)) return id;
        var asset = new StickerAsset {
            Id = Guid.NewGuid(), RelationshipId = relationship, Digest = image.Digest,
            Poster = image.Poster, Animation = image.Animation
        };
        db.Add(asset);
        known.Add(asset.Digest, asset.Id);
        return asset.Id;
    }

    public async Task UpdateAsync(int me, Guid id, int version, string label, string role, string alt,
        int order, bool publish, StickerImage? replacement, CancellationToken ct) {
        StickerPacks.Validate(label, role, alt);
        if (order is < 0 or > 9999) throw new InvalidDataException("顺序请填 0 到 9999。");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var relationship = await RequireAsync(me, ct);
        var entry = await RequireEntryAsync(relationship, id, version, ct);
        var group = await Entries(relationship).Where(e => e.Label == label.Trim() && e.Id != id).ToListAsync(ct);
        EnsurePair(group, role);
        foreach (var other in group.Where(e => e.SortOrder != order)) {
            other.SortOrder = order;
            other.Version++;
        }
        entry.Label = label.Trim();
        entry.Variant = role;
        entry.Alt = alt.Trim();
        entry.SortOrder = order;
        entry.Published = publish;
        entry.Version++;
        if (replacement != null) {
            var known = await Assets(relationship).Where(a => a.Digest == replacement.Digest)
                .Select(a => new { a.Id, a.Digest }).ToDictionaryAsync(a => a.Digest, a => a.Id, ct);
            entry.AssetId = AddImage(relationship, known, replacement);
        }
        await SaveAsync(relationship, ct);
        await tx.CommitAsync(ct);
    }

    private async Task<StickerEntry> RequireEntryAsync(int relationship, Guid id, int version, CancellationToken ct) =>
        await Entries(relationship).AsTracking().SingleOrDefaultAsync(e => e.Id == id && e.Version == version, ct)
            ?? throw new InvalidDataException("表情已变动，请刷新后再试。");

    public async Task<int> PublishAsync(int me, IReadOnlyDictionary<Guid, int> selected, bool publish, CancellationToken ct) {
        if (selected.Count is < 1 or > 256) throw new InvalidDataException("请先勾选要调整的版本。");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var relationship = await RequireAsync(me, ct);
        var ids = selected.Keys.ToArray();
        var entries = await Entries(relationship).AsTracking().Where(e => ids.Contains(e.Id)).ToListAsync(ct);
        if (entries.Count != selected.Count || entries.Any(e => e.Version != selected[e.Id]))
            throw new InvalidDataException("表情已变动，请刷新后再试。");
        var changed = 0;
        foreach (var entry in entries.Where(e => e.Published != publish)) {
            entry.Published = publish;
            entry.Version++;
            changed++;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return changed;
    }

    public async Task RemoveAsync(int me, Guid id, int version, CancellationToken ct) {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var relationship = await RequireAsync(me, ct);
        db.Remove(await RequireEntryAsync(relationship, id, version, ct));
        await SaveAsync(relationship, ct);
        await tx.CommitAsync(ct);
    }

    public async Task RevokeAsync(int me, Guid assetId, CancellationToken ct) {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var relationship = await RequireAsync(me, ct);
        if (!await Unlisted(relationship).AnyAsync(a => a.Id == assetId, ct))
            throw new InvalidDataException("请先移除使用这张图的所有上架位置。");
        await db.LoveNotes.Where(n => n.StickerAssetId == assetId)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.StickerAssetId, (Guid?)null)
                .SetProperty(n => n.StickerAlt, "表情已撤下").SetProperty(n => n.Version, n => n.Version + 1), ct);
        await Assets(relationship).Where(a => a.Id == assetId).ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task CleanupAsync(int me, CancellationToken ct) {
        var relationship = await RequireAsync(me, ct);
        await CleanupForPairAsync(relationship, ct);
    }

    private Task<int> CleanupForPairAsync(int relationship, CancellationToken ct) =>
        Unlisted(relationship).Where(a => !db.LoveNotes.Any(n => n.StickerAssetId == a.Id)).ExecuteDeleteAsync(ct);

    private async Task SaveAsync(int relationship, CancellationToken ct) {
        await db.SaveChangesAsync(ct);
        await CleanupForPairAsync(relationship, ct);
        if (await UsedAsync(relationship, ct) > Limit)
            throw new InvalidDataException("表情库空间不足，请先清理或减少导入数量。");
    }
}
