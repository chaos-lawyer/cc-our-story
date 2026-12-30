// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Core.Text;
using OurStory.Data;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages.Memories;

public sealed record PhotoNote(UserRole Author, bool Mine, string Text);
public sealed record YearSignature(UserRole Author, bool Mine, string Words, string? Photo);
public sealed record YearPage(IReadOnlyList<YearSignature> Signatures, IReadOnlyList<MemoryPhoto> Choices);
public sealed record Reading(MemoryEntry Story, string Body, int? PairedWith);

/// <summary>照片地址仅作引用。读取和保存均以当前有权限的已发布日记为准。</summary>
internal sealed class KeepsakeBook(OurStoryDbContext db, MemoryBook book) {
    private IQueryable<User> Authors(int me) => db.Users.AsNoTracking()
        .Where(p => p.IsActive && p.Role != UserRole.Guest && (p.Id == me ||
            (p.CoupleRelationshipId != null && p.CoupleRelationship!.IsActive &&
             db.Users.Any(u => u.Id == me && u.IsActive && u.Role != UserRole.Guest && u.Role != p.Role &&
                 u.CoupleRelationshipId == p.CoupleRelationshipId))));

    public async Task<IReadOnlyDictionary<string, PhotoNote[]>> CaptionsAsync(
        int me, IReadOnlyList<MemoryPhoto> photos, CancellationToken ct) {
        if (photos.Count == 0) return new Dictionary<string, PhotoNote[]>();
        // photos 是刚由 MemoryBook 计算的本页可见照片，绝不使用请求传来的地址批量读取。
        var urls = photos.Select(p => p.Url).Distinct().ToArray();
        var notes = await (from c in db.PhotoCaptions.AsNoTracking()
                           join author in Authors(me) on c.AuthorId equals author.Id
                           where urls.Contains(c.Photo)
                           orderby author.Role
                           select new { c.Photo, author.Role, c.AuthorId, c.Caption }).ToListAsync(ct);
        return notes.GroupBy(n => n.Photo).ToDictionary(g => g.Key,
            g => g.Select(n => new PhotoNote(n.Role, n.AuthorId == me, n.Caption)).ToArray());
    }

    public async Task<bool> CaptionAsync(int me, int? year, string photo, string? text, CancellationToken ct, DateOnly? date = null) {
        if (year is < 2 or > 9998 || string.IsNullOrEmpty(photo) || photo.Length > 500 || text?.Length > 180) return false;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var entries = await book.EntriesAsync(me, year, null, ct, groupPhotos: false, date: date);
        if (!entries.Any(e => e.Images.Any(i => i.Url == photo))) return false;
        var note = await db.PhotoCaptions.SingleOrDefaultAsync(c => c.AuthorId == me && c.Photo == photo, ct);
        if (string.IsNullOrWhiteSpace(text)) {
            if (note != null) db.PhotoCaptions.Remove(note);
        } else if (note == null) {
            db.PhotoCaptions.Add(new PhotoCaption { AuthorId = me, Photo = photo, Caption = text.Trim() });
        } else {
            note.Caption = text.Trim();
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<YearPage> FrontAsync(int me, int year, IReadOnlyList<MemoryEntry> entries, CancellationToken ct) {
        var authors = await Authors(me).OrderBy(u => u.Role).Select(u => new { u.Id, u.Role }).ToArrayAsync(ct);
        var users = authors.Select(u => u.Id).ToArray();
        var saved = await db.YearMemories.AsNoTracking().Where(m => m.Year == year && users.Contains(m.UserId))
            .ToDictionaryAsync(m => m.UserId, ct);
        var ids = entries.Where(e => e.Date.Year == year).Select(e => e.Id).ToArray();
        var owners = await book.Published(me).Where(m => ids.Contains(m.Id)).ToDictionaryAsync(m => m.Id, m => m.AuthorId, ct);
        var signatures = new List<YearSignature>();
        foreach (var author in authors) {
            var signature = saved.GetValueOrDefault(author.Id);
            var photo = signature?.Photo;
            if (photo != null && !entries.Any(e => owners.GetValueOrDefault(e.Id) == author.Id &&
                    e.Images.Any(i => i.Url == photo))) photo = null;
            signatures.Add(new YearSignature(author.Role, author.Id == me, signature?.Words ?? "", photo));
        }
        var mine = MemoryBook.Album(entries.Where(e => owners.GetValueOrDefault(e.Id) == me));
        return new YearPage(signatures, mine);
    }

    public async Task<bool> SignAsync(int me, int year, string? words, string? photo, CancellationToken ct) {
        if (year is < 2 or > 9998 || words?.Length > 240 || photo?.Length > 500) return false;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await Authors(me).AnyAsync(u => u.Id == me, ct)) return false;
        if (!string.IsNullOrEmpty(photo)) {
            var entries = await book.EntriesAsync(me, year, null, ct, groupPhotos: false);
            var ids = entries.Where(e => e.Images.Any(i => i.Url == photo)).Select(e => e.Id).ToArray();
            if (!await book.Published(me).AnyAsync(m => m.AuthorId == me && ids.Contains(m.Id), ct)) return false;
        }
        var signature = await db.YearMemories.SingleOrDefaultAsync(y => y.Year == year && y.UserId == me, ct);
        if (string.IsNullOrWhiteSpace(words) && string.IsNullOrEmpty(photo)) {
            if (signature != null) db.YearMemories.Remove(signature);
        } else {
            if (signature == null) {
                signature = new YearMemory { UserId = me, Year = year };
                db.YearMemories.Add(signature);
            }
            signature.Words = words?.Trim() ?? "";
            signature.Photo = string.IsNullOrEmpty(photo) ? null : photo;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<Reading>> ReadingsAsync(int me, IReadOnlyList<MemoryEntry> entries, CancellationToken ct) {
        var byId = entries.ToDictionary(e => e.Id);
        var ids = byId.Keys.ToArray();
        var stories = new List<Reading>();
        // 纪念册只有正文文字和主动挑选的扉页照片，避免自动请求外链或整年的群晖原图。
        var published = book.Published(me).Where(m => ids.Contains(m.Id))
            .OrderBy(m => m.MomentDate).ThenBy(m => m.Id)
            .Select(m => new { m.Id, m.ContentHtml, m.PairedMomentId });
        await foreach (var row in published.AsAsyncEnumerable().WithCancellation(ct)) {
            var paragraphs = row.ContentHtml.Split('\n').Select(s => HtmlText.Excerpt(s, int.MaxValue)).Where(s => s.Length > 0);
            stories.Add(new Reading(byId[row.Id], string.Join("\n\n", paragraphs), row.PairedMomentId));
        }
        return stories;
    }
}
