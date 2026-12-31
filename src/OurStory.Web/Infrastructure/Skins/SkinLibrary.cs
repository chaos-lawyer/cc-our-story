// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Entities;
using OurStory.Core.Time;
using OurStory.Data;
using System.Text.Json;

namespace OurStory.Web.Infrastructure;

public sealed record SkinChoice(string Id, SkinManifest Design, string BasePath, SkinEdition? Edition = null) {
    public string Label => Edition?.Alias ?? Design.Name;
    public string Url(string slot) => Design.Art.TryGetValue(slot, out var file) ? BasePath + file :
        slot == "calendar" ? BasePath + Design.Art["hero"] : "";
}

public sealed record SkinPreferences {
    public int Version { get; init; }
    public string Scope { get; init; } = "all";
    public string Mode { get; init; } = "auto";
    public string Level { get; init; } = "full";
    public string Fixed { get; init; } = "pumpkin";
    public bool KeepFestivalAuto { get; init; }
    public bool ExtendSpring { get; init; }
    public Dictionary<string,string> Rules { get; init; } = [];
    public Dictionary<string,int> Priorities { get; init; } = [];

    public string? Resolve(DateOnly day, IEnumerable<string> available) {
        if (Mode == "off") return null;
        var ids = available as ICollection<string> ?? available.ToHashSet(StringComparer.Ordinal);
        if (Mode == "fixed" && !KeepFestivalAuto) return ids.Contains(Fixed) ? Fixed : null;
        var festivals = ChineseAlmanac.FestivalIds(day).OrderBy(k => Priorities.GetValueOrDefault(k, 50)).ToList();
        if (festivals.Any(f => Rules.GetValueOrDefault(f) == "off")) return null;
        var chosen = festivals.Select(f => Rules.GetValueOrDefault(f)).FirstOrDefault(id => id != null && ids.Contains(id));
        if (chosen != null) return chosen;
        var builtIn = festivals.Select(SkinLibrary.DefaultFor).FirstOrDefault(id => id != null);
        if (builtIn != null) return builtIn;
        if (ExtendSpring && day.Year > 1 && Enumerable.Range(1,2).Any(n => ChineseAlmanac.FestivalIds(day.AddDays(-n)).Contains("spring-festival"))) {
            var spring = Rules.GetValueOrDefault("spring-festival");
            if (spring == "off") return null;
            return spring != null && ids.Contains(spring) ? spring : SkinLibrary.DefaultFor("spring-festival");
        }
        return Mode == "fixed" && ids.Contains(Fixed) ? Fixed : null;
    }
}

public sealed class SkinLibrary(OurStoryDbContext db, SiteClock clock) {
    public const int Capacity = 128 * 1024 * 1024;
    private const string SharedKey = "appearance.shared";
    public static IReadOnlyList<SkinChoice> BuiltIns { get; } = Load();
    private static SkinChoice[] Load() {
        using var stream = typeof(SkinLibrary).Assembly.GetManifestResourceStream("OurStory.Web.Infrastructure.Skins.Festivals.json");
        return JsonSerializer.Deserialize<SkinManifest[]>(stream!, SkinManifest.Json)!
            .Select(m => new SkinChoice(m.Key, m.Validate(), $"/assets/season/{m.Key}/")).ToArray();
    }
    public static string? DefaultFor(string festival) =>
        BuiltIns.FirstOrDefault(c => c.Design.SuggestedFestivals?.Contains(festival) == true)?.Id;
    private static string Key(int viewer) => $"appearance.{viewer}";
    private static SkinPreferences? Decode(string? saved, string scope) {
        if (saved == null) return null;
        try {
            if (JsonSerializer.Deserialize<SkinPreferences>(saved) is { Fixed: not null, Rules: not null, Priorities: not null } prefs)
                return prefs with { Scope = scope };
        } catch (JsonException) { }
        return null;
    }
    private Task<int?> Relation(int viewer, CancellationToken ct) => db.Users
        .Where(u => u.Id == viewer && u.IsActive && u.CoupleRelationship!.IsActive).Select(u => u.CoupleRelationshipId)
        .SingleOrDefaultAsync(ct);
    private IQueryable<SkinEdition> Allowed(int viewer) => db.Set<SkinEdition>().AsNoTracking()
        .Where(e => e.Current && e.Enabled && (e.OwnerId == viewer || e.Shared) &&
            db.Users.Any(u => u.Id == viewer && u.IsActive && u.CoupleRelationshipId == e.RelationshipId && u.CoupleRelationship!.IsActive) &&
            db.Users.Any(u => u.Id == e.OwnerId && u.IsActive && u.CoupleRelationshipId == e.RelationshipId));

    public Task<byte[]?> Image(int viewer, Guid id, string file, CancellationToken ct) =>
        Allowed(viewer).Where(e => e.Id == id).SelectMany(e => e.Images).Where(i => i.Name == file)
            .Select(i => i.WebP).SingleOrDefaultAsync(ct);

    public async Task<List<SkinChoice>> Choices(int viewer, CancellationToken ct) {
        var result = BuiltIns.ToList();
        foreach (var row in await Allowed(viewer).OrderBy(e => e.Key).ToListAsync(ct)) {
            try {
                if (JsonSerializer.Deserialize<SkinManifest>(row.Manifest, SkinManifest.Json)?.Validate() is {} design)
                    result.Add(new($"p-{row.OwnerId}-{design.Key}", design, $"/private/skins/{row.Id:N}/",row));
            } catch (Exception ex) when (ex is JsonException or InvalidDataException) {
                // 损坏的清单不影响内置皮肤及日记浏览。
            }
        }
        return result;
    }

    public async Task<SkinPreferences> Read(int viewer, CancellationToken ct) {
        var personal = Key(viewer);
        var values = await db.Settings.AsNoTracking()
            .Where(x => x.Key == personal || x.Key == SharedKey)
            .ToDictionaryAsync(x => x.Key, x => x.Value, ct);
        return Decode(values.GetValueOrDefault(personal), "self")
            ?? Decode(values.GetValueOrDefault(SharedKey), "all")
            ?? new();
    }

    public async Task<SkinPreferences> ReadShared(CancellationToken ct) {
        var saved = await db.Settings.AsNoTracking().Where(x => x.Key == SharedKey).Select(x => x.Value).SingleOrDefaultAsync(ct);
        return Decode(saved, "all") ?? new();
    }

    public async Task Save(int viewer, SkinPreferences prefs, CancellationToken ct) {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var choices = await Choices(viewer,ct);
        bool Known(string id) => choices.Any(c => c.Id == id);
        if ((await Read(viewer,ct)).Version != prefs.Version)
            throw new InvalidDataException("装扮已被修改，请刷新后重试。");
        if (prefs.Scope is not ("all" or "self") || prefs.Mode is not ("off" or "fixed" or "auto") || prefs.Level is not ("color" or "pins" or "full") ||
            !Known(prefs.Fixed) || prefs.Rules.Any(x => !ChineseAlmanac.FestivalNames.ContainsKey(x.Key) || x.Value != "off" && !Known(x.Value)) ||
            prefs.Priorities.Any(x => !ChineseAlmanac.FestivalNames.ContainsKey(x.Key) || x.Value is < 1 or > 99))
            throw new InvalidDataException("请检查皮肤是否可用，节日顺序范围为 1 到 99。");
        var now = DateTimeOffset.UtcNow;
        if (prefs.Scope == "all") {
            var sharedEntry = await db.Settings.FindAsync([SharedKey], ct);
            var nextVersion = Math.Max(Decode(sharedEntry?.Value, "all")?.Version ?? 0, prefs.Version) + 1;
            if (sharedEntry == null) {
                sharedEntry = new SettingEntry { Key = SharedKey };
                db.Settings.Add(sharedEntry);
            }
            sharedEntry.Value = JsonSerializer.Serialize(prefs with { Scope = "all", Version = nextVersion });
            sharedEntry.UpdatedAt = now;

            var relation = await Relation(viewer, ct);
            var memberKeys = relation is int relId
                ? (await db.Users.AsNoTracking().Where(u => u.CoupleRelationshipId == relId).Select(u => u.Id).ToListAsync(ct))
                    .Select(Key).Append(Key(viewer)).Distinct().ToList()
                : [Key(viewer)];
            var overrides = await db.Settings.Where(x => memberKeys.Contains(x.Key)).ToListAsync(ct);
            if (overrides.Count > 0) db.Settings.RemoveRange(overrides);

            var referenced = new HashSet<string>(StringComparer.Ordinal);
            if (prefs.Mode == "fixed") referenced.Add(prefs.Fixed);
            foreach (var val in prefs.Rules.Values)
                if (val != "off") referenced.Add(val);
            if (relation is int activeRel && referenced.Any(id => id.StartsWith($"p-{viewer}-", StringComparison.Ordinal))) {
                var ownedPrivate = await db.Set<SkinEdition>()
                    .Where(e => e.OwnerId == viewer && e.RelationshipId == activeRel && e.Current && e.Enabled && !e.Shared)
                    .ToListAsync(ct);
                foreach (var edition in ownedPrivate) {
                    if (referenced.Contains($"p-{edition.OwnerId}-{edition.Key}")) {
                        edition.Shared = true;
                        edition.Revision++;
                    }
                }
            }
        } else {
            var personalKey = Key(viewer);
            var entry = await db.Settings.FindAsync([personalKey], ct);
            var nextVersion = Math.Max(Decode(entry?.Value, "self")?.Version ?? 0, prefs.Version) + 1;
            if (entry == null) {
                entry = new SettingEntry { Key = personalKey };
                db.Settings.Add(entry);
            }
            entry.Value = JsonSerializer.Serialize(prefs with { Scope = "self", Version = nextVersion });
            entry.UpdatedAt = now;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task<SkinState> State(int viewer, CancellationToken ct, string? preview = null, string? level = null) {
        var prefs = await Read(viewer, ct);
        var day = clock.Today;
        var choices = preview != null || (prefs.Mode != "off" && (prefs.Fixed.StartsWith("p-", StringComparison.Ordinal) ||
            prefs.Rules.Values.Any(v => v?.StartsWith("p-", StringComparison.Ordinal) == true))) ? await Choices(viewer,ct) : BuiltIns;
        string? id = preview ?? prefs.Resolve(day,choices.Select(c => c.Id));
        return SkinState.Create(viewer, clock, day, choices.FirstOrDefault(c => c.Id == id),
            preview != null && level is "full" or "pins" or "color" ? level : prefs.Level);
    }

    public async Task<SkinState> GuestState(CancellationToken ct) {
        var prefs = await ReadShared(ct);
        var day = clock.Today;
        string? id = prefs.Resolve(day, BuiltIns.Select(c => c.Id));
        return SkinState.Create(0, clock, day, BuiltIns.FirstOrDefault(c => c.Id == id), prefs.Level);
    }

    public async Task<List<SkinEdition>> Owned(int viewer, CancellationToken ct) {
        var relation = await Relation(viewer,ct);
        return await db.Set<SkinEdition>().AsNoTracking().Where(e => e.OwnerId == viewer && e.RelationshipId == relation)
            .OrderBy(e => e.Key).ToListAsync(ct);
    }

    public async Task<string> Install(int viewer, SkinPackage pack, bool share, CancellationToken ct) {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        int relationship = await Relation(viewer,ct) ?? throw new InvalidDataException("需要有效的双人关系。");
        var d = pack.Design;
        var editions = db.Set<SkinEdition>();
        var previous = await editions.Where(e => e.OwnerId == viewer && e.RelationshipId == relationship && e.Key == d.Key).ToListAsync(ct);
        var current = previous.SingleOrDefault(e => e.Current);
        if (current?.Digest == pack.Digest) return "已经安装该版本。";
        if (previous.Any(e => e.Version >= d.Version))
            throw new InvalidDataException("这个标识已有同版或更高版本。请提升 version 或更换 key。");
        if (current != null) {
            editions.RemoveRange(previous.Where(e => !e.Current));
            current.Current = false;
            current.Revision++;
            await db.SaveChangesAsync(ct);
        }
        if (await editions.Where(e => e.OwnerId == viewer).SumAsync(e => (long)e.Size,ct) + pack.Size > Capacity)
            throw new InvalidDataException("私人皮肤超过 128 MiB，请先卸载不用的皮肤。");
        editions.Add(new SkinEdition {
            OwnerId = viewer, RelationshipId = relationship, Key = d.Key, Version = d.Version,
            Digest = pack.Digest, Size = pack.Size, Alias = current?.Alias, Enabled = current?.Enabled ?? true,
            Shared = current?.Shared ?? share, Manifest = JsonSerializer.Serialize(d,SkinManifest.Json),
            Images = pack.Images.Select(kv => new SkinImage { Name = kv.Key, WebP = kv.Value }).ToList()
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return current == null ? "皮肤已安装。到「节日装扮」试穿或指定节日。" : "皮肤已更新，保留原来的共享与启用设置。";
    }

    public async Task Change(int viewer, Guid id, int revision, string action, string? alias, bool shared, bool enabled, CancellationToken ct) {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var relationship = await Relation(viewer,ct);
        var set = db.Set<SkinEdition>();
        var current = await set.SingleOrDefaultAsync(e => e.Id == id && e.OwnerId == viewer && e.RelationshipId == relationship &&
            e.Current && e.Revision == revision,ct) ?? throw new InvalidDataException("版本已变化，请刷新后重试。");
        var old = await set.SingleOrDefaultAsync(e => e.OwnerId == viewer && e.RelationshipId == relationship &&
            !e.Current && e.Key == current.Key, ct);
        switch (action) {
            case "update":
                if (!string.IsNullOrWhiteSpace(alias) && !SkinManifest.ValidName(alias)) throw new InvalidDataException("名称请填 1 至 24 个字。");
                current.Alias = string.IsNullOrWhiteSpace(alias) ? null : alias.Trim();
                current.Shared = shared;
                current.Enabled = enabled;
                current.Revision++;
                break;
            case "rollback" when old != null:
                old.Current = true;
                old.Revision++;
                old.Shared = current.Shared;
                old.Enabled = current.Enabled;
                old.Alias = current.Alias;
                current.Current = false;
                current.Revision++;
                break;
            case "remove":
                if (old != null) set.Remove(old);
                set.Remove(current);
                break;
            default: throw new InvalidDataException("无法完成这个操作。");
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }
}
