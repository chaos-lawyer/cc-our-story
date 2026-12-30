// Licensed under the MIT License.
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Web.Synology;
using System.Security.Cryptography;
using System.Text.Json;

namespace OurStory.Web.Infrastructure;

public sealed record MapChoice(int Id, string Title, DateOnly Date, long Version, int Total, int Imported, bool CanImport);

public sealed class MemoryLocations(OurStoryDbContext db, SiteClock clock, MemoryBook book,
    SynologyLibrary library, SynologyOptions options, IDataProtectionProvider protection) {
    private sealed record Point(double Latitude, double Longitude);
    private IDataProtector Key(Guid id) => protection.CreateProtector("OurStory.Map.v1", id.ToString("N"));
    private static Point Approximate(PhotoLocation point) => new(Math.Round(point.Latitude, 2), Math.Round(point.Longitude, 2));

    public async Task<IReadOnlyList<MapChoice>> ChoicesAsync(int userId, CancellationToken ct) {
        // 停用群晖集成后仍可撤回以前导入的位置。
        var server = options.Server?.AbsoluteUri;
        var refs = db.SynologyReferences.Where(r => r.Binding.UserId == userId && r.EditorDraftId == null);
        var rows = await book.Published(userId).Where(m => m.AuthorId == userId && refs.Any(r => r.MomentId == m.Id))
            .OrderByDescending(m => m.MomentDate).ThenByDescending(m => m.Id)
            .Select(m => new {
                m.Id, m.Title, m.MomentDate, m.UpdatedAt,
                Total = refs.Count(r => r.MomentId == m.Id),
                Imported = refs.Count(r => r.MomentId == m.Id && r.ProtectedLocation != null),
                Enabled = refs.Any(r => r.MomentId == m.Id && r.Binding.Server == server && r.Binding.ProtectedSession != "")
            }).ToListAsync(ct);
        return rows.Select(r => new MapChoice(r.Id, r.Title, DateOnly.FromDateTime(clock.ToLocal(r.MomentDate)),
            r.UpdatedAt.ToUnixTimeMilliseconds(), r.Total, r.Imported, r.Enabled)).ToArray();
    }

    public async Task<int> ImportAsync(int userId, int momentId, long version, CancellationToken ct) {
        var owned = book.Published(userId).Where(m => m.Id == momentId && m.AuthorId == userId);
        var current = await owned.Select(m => (DateTimeOffset?)m.UpdatedAt).SingleOrDefaultAsync(ct);
        if (current?.ToUnixTimeMilliseconds() != version) throw new DbUpdateConcurrencyException();
        var refs = book.Pictures(userId).Where(r => r.MomentId == momentId && r.Binding.UserId == userId);
        var before = await refs.Select(r => new { r.Id, r.ProtectedLocation, r.Binding.ProtectedSession }).ToListAsync(ct);
        if (before.Count == 0) throw new DbUpdateConcurrencyException();

        // 访问 DSM 期间不要持有数据库写锁。回来后核对原文、绑定和位置，撤回优先。
        var gps = await library.PublishedLocationsAsync(userId, momentId, ct);
        var points = gps.ToDictionary(p => p.ReferenceId, Approximate);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await owned.AnyAsync(m => m.UpdatedAt == current, ct)) throw new DbUpdateConcurrencyException();
        var rows = await refs.AsTracking().Include(r => r.Binding).ToListAsync(ct);
        var previous = before.ToDictionary(r => r.Id);
        if (rows.Count != previous.Count || rows.Any(r => !previous.TryGetValue(r.Id, out var old) ||
                old.ProtectedSession != r.Binding.ProtectedSession || old.ProtectedLocation != r.ProtectedLocation)) {
            throw new DbUpdateConcurrencyException();
        }
        foreach (var row in rows) {
            row.ProtectedLocation = points.TryGetValue(row.Id, out var point)
                ? Key(row.Id).Protect(JsonSerializer.Serialize(point)) : null;
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return points.Count;
    }

    public async Task<int> RevokeAsync(int userId, int momentId, CancellationToken ct) {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var refs = await db.SynologyReferences.Where(r => r.MomentId == momentId && r.Binding.UserId == userId &&
            r.Moment!.AuthorId == userId && r.ProtectedLocation != null).ToListAsync(ct);
        foreach (var row in refs) row.ProtectedLocation = null;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return refs.Count;
    }

    public async Task<IReadOnlyList<MemoryPlace>> PlacesAsync(int userId, int? year, CancellationToken ct, int[]? momentIds = null) {
        var query = book.Pictures(userId).Where(r => r.ProtectedLocation != null);
        if (momentIds != null) query = query.Where(r => momentIds.Contains(r.MomentId!.Value));
        var locations = new List<MemoryPlace>();
        await foreach (var row in query.Select(r => new { r.Id, r.ProtectedLocation, r.MomentId,
            r.Moment!.Title, r.Moment.Slug, r.Moment.MomentDate, r.Moment.Location }).AsAsyncEnumerable().WithCancellation(ct)) {
            var date = DateOnly.FromDateTime(clock.ToLocal(row.MomentDate));
            if (year.HasValue && date.Year != year) continue;
            Point? point;
            try {
                point = JsonSerializer.Deserialize<Point>(Key(row.Id).Unprotect(row.ProtectedLocation!));
            } catch (Exception ex) when (ex is CryptographicException or JsonException) {
                continue;
            }
            if (point != null) locations.Add(new(row.MomentId!.Value, row.Title, "/moments/" + row.Slug,
                date, row.Location ?? "", point.Latitude, point.Longitude, 1));
        }
        return locations.GroupBy(p => (p.MomentId, p.Latitude, p.Longitude))
            .Select(g => g.First() with { PhotoCount = g.Count() }).OrderByDescending(p => p.Date).ToArray();
    }
}
