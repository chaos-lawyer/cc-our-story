// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Web.Pages.Memories;

namespace OurStory.Web.Infrastructure;

public sealed record CollectionInfo(string? Title, string? Description, bool IsTrip, DateOnly? StartDate, DateOnly? EndDate) {
    public string? Error =>
        string.IsNullOrWhiteSpace(Title) || Title.Length > 80 ? "请为故事集取一个 80 字以内的名字。" :
        Description?.Length > 600 ? "开篇的话请写在 600 字以内。" :
        StartDate?.Year is < 2 or > 9998 || EndDate?.Year is < 2 or > 9998 || EndDate < StartDate
            ? "请检查日期，结束日不能早于开始日。" : null;
    public void Apply(StoryCollection album) {
        album.Title = Title!.Trim();
        album.Description = Description?.Trim();
        album.IsTrip = IsTrip;
        album.StartDate = StartDate;
        album.EndDate = EndDate;
    }
}

public sealed record ShelfItem(string Kind, int Source, string Title, DateOnly? Date, string Url,
    string? Picture = null, string? Note = null, MemoryEntry? Diary = null, int SelectionId = 0) {
    public string Key => $"{Kind}:{Source}:" + (Kind == "photo" ? Picture : "");
    public string Label => Kind switch { "photo" => "照片", "diary" => "日记", "check" => "清单", _ => "纪念日" };
    public StorySelection Select(int album) => new() {
        CollectionId = album,
        MomentId = Diary?.Id,
        Photo = Kind == "photo" ? Picture! : "",
        ChecklistItemId = Kind == "check" ? Source : null,
        AnniversaryId = Kind == "date" ? Source : null
    };
}
public sealed record ShelfPage(IReadOnlyList<ShelfItem> Items, int Page, int Last);
public sealed record StoryVolume(IReadOnlyList<ShelfItem> Items, IReadOnlyList<MemoryPlace> Places,
    IReadOnlyDictionary<int, Reading> Readings, IReadOnlyDictionary<string, PhotoNote[]> Captions);
public sealed record ShelfLink(int ItemId, int DiaryId, string Title, string Url);

/// <summary>每次读都从有效来源解析引用，不把正文、位置、视频地址或照片复制进故事集。</summary>
public sealed partial class StoryShelf(OurStoryDbContext db, MemoryBook book, MemoryLocations locations, SiteClock clock) {
    public IQueryable<int> Relationships(int me) => db.Users.Where(u => u.Id == me && u.IsActive &&
        (u.Role == UserRole.Boy || u.Role == UserRole.Girl) && u.CoupleRelationshipId != null && u.CoupleRelationship!.IsActive)
        .Select(u => u.CoupleRelationshipId!.Value);
    public IQueryable<StoryCollection> Albums(int me) =>
        db.StoryCollections.Where(x => Relationships(me).Contains(x.RelationshipId));
    public IQueryable<ChecklistItem> Checks(int me) =>
        db.ChecklistItems.Where(x => x.RemovedAt == null && Relationships(me).Contains(x.RelationshipId));
    private IQueryable<Anniversary> Dates(int me) => db.Anniversaries.Where(a =>
        Relationships(me).Any() && (a.AuthorId == null || (a.Author!.IsActive &&
            Relationships(me).Contains(a.Author.CoupleRelationshipId!.Value))));
    private IQueryable<ChecklistMoment> Links(int me) => db.ChecklistMoments.AsNoTracking().Where(x =>
        Checks(me).Any(c => c.Id == x.ChecklistItemId) && book.Published(me).Any(m => m.Id == x.MomentId));

    public Task<List<ShelfLink>> ByChecklistAsync(int me, int[] ids, CancellationToken ct) =>
        Links(me).Where(l => ids.Contains(l.ChecklistItemId)).OrderByDescending(l => l.Moment.MomentDate)
            .Select(l => new ShelfLink(l.ChecklistItemId, l.MomentId, l.Moment.Title, "/moments/" + l.Moment.Slug)).ToListAsync(ct);

    public async Task<List<ShelfLink>> ByDiaryAsync(int me, int diary, CancellationToken ct) {
        var links = await Links(me).Where(l => l.MomentId == diary)
            .Select(l => new ShelfLink(l.ChecklistItemId, diary, l.Item.Title, "/checklist?focus=" + l.ChecklistItemId)).ToListAsync(ct);
        var ids = db.StorySelections.Where(s => s.MomentId == diary && s.Photo == "").Select(s => s.CollectionId);
        var collections = await Albums(me).Where(a => ids.Contains(a.Id) && book.Published(me).Any(m => m.Id == diary))
            .Select(a => new ShelfLink(0, diary, a.Title, "/collections/" + a.Id)).ToListAsync(ct);
        links.AddRange(collections);
        return links;
    }

    public async Task<bool> LinkAsync(int me, int item, int moment, bool remove, CancellationToken ct) {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await Checks(me).AnyAsync(c => c.Id == item, ct) ||
            !await book.Published(me).AnyAsync(m => m.Id == moment, ct)) return false;
        var link = await db.ChecklistMoments.FindAsync([item, moment], ct);
        if (remove && link != null) db.Remove(link);
        if (!remove && link == null) db.Add(new ChecklistMoment { ChecklistItemId = item, MomentId = moment });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<int?> CreateAsync(int me, CollectionInfo info, CancellationToken ct) {
        if (info.Error != null) return null;
        var relationship = await Relationships(me).SingleOrDefaultAsync(ct);
        if (relationship == 0) return null;
        var album = new StoryCollection { RelationshipId = relationship, CreatedById = me };
        info.Apply(album);
        db.Add(album);
        await db.SaveChangesAsync(ct);
        return album.Id;
    }

    private static ShelfItem Check(ChecklistRow c) => new("check", c.Id, c.Title, c.CompletedOn,
        $"/checklist?focus={c.Id}#item-{c.Id}", c.HasPicture ? $"/checklist?handler=Photo&id={c.Id}&v={c.Version}" : null, c.Note);
    private static ShelfItem Date(Anniversary a) => new("date", a.Id, a.Title, a.AnniversaryDate, $"/anniversaries/{a.Id}");
    private static ShelfItem Diary(MemoryEntry m, string? image = null) => new(image == null ? "diary" : "photo",
        m.Id, m.Title, m.Date, m.Url, image ?? m.Thumbnail, m.Location, m);

    private static IQueryable<ChecklistRow> CheckRows(IQueryable<ChecklistItem> q, int[]? linked = null) {
        var ordered = linked == null
            ? q.OrderByDescending(c => c.CompletedOn).ThenBy(c => c.SortOrder).ThenBy(c => c.Id)
            : q.OrderByDescending(c => linked.Contains(c.Id)).ThenBy(c => c.CompletedOn).ThenBy(c => c.Id);
        return ordered.Select(c => new ChecklistRow(c.Id, c.Version, c.Title, c.Note, c.Done, c.CompletedOn, c.Picture != null));
    }

    // 挑选只读当前页的照片。按日记分页，保证同一篇中的照片始终相邻。
    public async Task<ShelfPage> ChoicesAsync(int me, string kind, string? search, int page,
        DateOnly? from, DateOnly? to, CancellationToken ct) {
        const int size = 18;
        var term = search?.Trim().ToLowerInvariant() ?? "";
        int last = 1;
        async Task<List<T>> Slice<T>(IQueryable<T> query) {
            last = Math.Max(1, (await query.CountAsync(ct) + size - 1) / size);
            page = Math.Clamp(page, 1, last);
            return await query.Skip((page - 1) * size).Take(size).ToListAsync(ct);
        }
        List<ShelfItem> options = [];
        if (kind == "check") {
            var checks = Checks(me).Where(c => c.Done);
            if (from != null) checks = checks.Where(c => c.CompletedOn >= from);
            if (to != null) checks = checks.Where(c => c.CompletedOn <= to);
            if (term.Length > 0) checks = checks.Where(c => c.Title.ToLower().Contains(term) || c.Note.ToLower().Contains(term));
            options = (await Slice(CheckRows(checks))).Select(Check).ToList();
        } else if (kind == "date") {
            var dates = Dates(me).AsNoTracking();
            if (from != null) dates = dates.Where(a => a.AnniversaryDate >= from);
            if (to != null) dates = dates.Where(a => a.AnniversaryDate <= to);
            if (term.Length > 0) dates = dates.Where(a => a.Title.ToLower().Contains(term));
            options = (await Slice(dates.OrderByDescending(a => a.AnniversaryDate).ThenBy(a => a.Id))).Select(Date).ToList();
        } else if (kind is "diary" or "photo") {
            var q = book.Published(me);
            if (from is { } first) {
                var lower = clock.ToUtc(first.ToDateTime(TimeOnly.MinValue));
                q = q.Where(m => m.MomentDate >= lower);
            }
            if (to is { } end) {
                var upper = clock.ToUtc(end.AddDays(1).ToDateTime(TimeOnly.MinValue));
                q = q.Where(m => m.MomentDate < upper);
            }
            if (term.Length > 0) q = q.Where(m => m.Title.ToLower().Contains(term) ||
                (m.Location != null && m.Location.ToLower().Contains(term)) ||
                (m.Tags != null && m.Tags.ToLower().Contains(term)) || m.Content.ToLower().Contains(term));
            if (kind == "photo") {
                var images = book.Pictures(me);
                q = q.Where(m => images.Any(r => r.MomentId == m.Id) ||
                    (m.CoverUrl != null && m.CoverUrl.StartsWith("/uploads/")) || m.ContentHtml.Contains("/uploads/"));
            }
            var ids = await Slice(q.OrderByDescending(m => m.MomentDate).ThenByDescending(m => m.Id).Select(m => m.Id));
            var rows = await book.SelectedAsync(me, ids.ToArray(), ct);
            foreach (var row in rows) {
                if (kind == "diary") options.Add(Diary(row));
                else options.AddRange(row.Images.Select(i => Diary(row, i.Url)));
            }
        }
        return new ShelfPage(options, page, last);
    }

    private static string Key(StorySelection s) => s.ChecklistItemId is { } check ? $"check:{check}:" :
        s.AnniversaryId is { } date ? $"date:{date}:" :
        s.Photo.Length > 0 ? $"photo:{s.MomentId}:{s.Photo}" : $"diary:{s.MomentId}:";

    private IQueryable<StorySelection> Entries(int me, int id) => db.StorySelections.Where(s =>
        s.CollectionId == id && Albums(me).Any(a => a.Id == id));

    public async Task<HashSet<string>> SelectedKeysAsync(int me, int id, CancellationToken ct) =>
        (await Entries(me, id).AsNoTracking().ToListAsync(ct)).Select(Key).ToHashSet();

    // 重新解析本页提交的键，不能通过伪造图片地址或 ID 引用草稿和失效照片。
    public async Task<bool> AddAsync(int me, int id, int version, string kind, string? search, int page,
        bool all, string[] picked, CancellationToken ct) {
        if (picked.Length is 0 or > 200 || search?.Length > 100) return false;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var album = await Albums(me).SingleOrDefaultAsync(x => x.Id == id && x.Version == version, ct);
        if (album == null) return false;
        var choices = await ChoicesAsync(me, kind, search, page, all ? null : album.StartDate, all ? null : album.EndDate, ct);
        var available = choices.Items.ToDictionary(i => i.Key);
        var selected = await SelectedKeysAsync(me, id, ct);
        if (picked.Any(key => !available.ContainsKey(key))) return false;
        foreach (var key in picked.Distinct()) {
            if (selected.Add(key)) db.Add(available[key].Select(id));
        }
        album.Version++;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<StoryVolume> ReadAsync(int me, int id, bool print, CancellationToken ct) {
        var selections = await Entries(me, id).AsNoTracking().OrderBy(s => s.Id).ToArrayAsync(ct);
        var ids = selections.Where(s => s.MomentId.HasValue).Select(s => s.MomentId!.Value).Distinct().ToArray();
        var rows = (await book.SelectedAsync(me, ids, ct)).ToDictionary(e => e.Id);
        var todo = selections.Where(s => s.ChecklistItemId.HasValue).Select(s => s.ChecklistItemId!.Value).ToArray();
        var events = selections.Where(s => s.AnniversaryId.HasValue).Select(s => s.AnniversaryId!.Value).ToArray();
        var checks = await CheckRows(Checks(me).Where(c => c.Done && todo.Contains(c.Id))).ToDictionaryAsync(c => c.Id, ct);
        var dates = await Dates(me).AsNoTracking().Where(a => events.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var result = new List<ShelfItem>();
        foreach (var s in selections) {
            ShelfItem? item = null;
            if (s.MomentId is int m && rows.TryGetValue(m, out var entry)) {
                if (s.Photo.Length == 0) item = Diary(entry);
                else if (entry.Images.Any(i => i.Url == s.Photo)) item = Diary(entry, s.Photo);
            } else if (s.ChecklistItemId is int c && checks.TryGetValue(c, out var check)) item = Check(check);
            else if (s.AnniversaryId is int a && dates.TryGetValue(a, out var date)) item = Date(date);
            if (item != null) result.Add(item with { SelectionId = s.Id });
        }
        var diaries = result.Where(i => i.Kind == "diary").Select(i => i.Diary!).ToArray();
        var places = diaries.Length == 0 ? [] : await locations.PlacesAsync(me, null, ct, diaries.Select(m => m.Id).ToArray());
        var keepsakes = new KeepsakeBook(db, book);
        var photos = result.Where(i => i.Kind == "photo").Select(i => new MemoryPhoto(i.Picture!, [i.Diary!])).ToList();
        var notes = await keepsakes.CaptionsAsync(me, photos, ct);
        var readings = print ? await keepsakes.ReadingsAsync(me, diaries, ct) : [];
        return new StoryVolume(result.OrderBy(i => i.Date == null).ThenBy(i => i.Date).ToList(),
            places, readings.ToDictionary(r => r.Story.Id), notes);
    }
}
