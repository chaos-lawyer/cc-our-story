// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Services.Moments;
using OurStory.Services.Storage;
using OurStory.Web.Synology;
using System.Net;
using System.Text.RegularExpressions;

namespace OurStory.Web.Infrastructure;

public sealed record MemoryEntry(int Id, string Title, string Slug, DateOnly Date, string Location,
    bool IsTrip, UserRole Author, string Cover) {
    public string Url => "/moments/" + Slug;
    public List<MemoryImage> Images { get; } = [];
    public string? Thumbnail => Images.FirstOrDefault(i => i.Url == Cover)?.Url ?? Images.FirstOrDefault()?.Url;
}

public sealed record MemoryImage(string Url, string Identity);
public sealed record MemoryPhoto(string Url, IReadOnlyList<MemoryEntry> Stories) {
    public MemoryEntry Story => Stories[0];
}
public sealed record MemoryAnniversary(int Id, DateOnly Date, string Title, bool IsLunar,
    DateOnly Origin, int Years, bool IsLove);
public sealed record MemoryPlace(int MomentId, string Title, string Url, DateOnly Date, string Label,
    double Latitude, double Longitude, int PhotoCount);

/// <summary>复用已发布日记的照片引用。浏览回忆时只访问站内数据库，不扫描 NAS 相册。</summary>
public sealed partial class MemoryBook(OurStoryDbContext db, SiteClock clock, SynologyLibrary library, SynologyOptions options) {
    public IQueryable<Moment> Published(int viewerId) => db.Moments.AsNoTracking()
        .Where(m => m.Status == MomentStatus.Published && m.Author != null && m.Author.IsActive &&
            (m.Author.Role == UserRole.Boy || m.Author.Role == UserRole.Girl) &&
            db.Users.Any(u => u.Id == viewerId && u.IsActive && (u.Role == UserRole.Boy || u.Role == UserRole.Girl) &&
                (u.Id == m.AuthorId || (u.CoupleRelationshipId != null &&
                    u.CoupleRelationshipId == m.Author.CoupleRelationshipId && u.CoupleRelationship!.IsActive &&
                    u.Role != m.Author.Role))));

    public IQueryable<SynologyReference> Pictures(int viewerId) {
        var server = options.Server?.AbsoluteUri;
        var published = Published(viewerId);
        return db.SynologyReferences.AsNoTracking().Where(r => r.EditorDraftId == null && r.MomentId != null &&
            r.Binding.Server == server && r.Binding.ProtectedSession != "" &&
            published.Any(m => m.Id == r.MomentId && m.AuthorId == r.Binding.UserId));
    }

    public async Task<IReadOnlyList<int>> YearsAsync(int viewerId, CancellationToken ct) {
        var dates = await Published(viewerId).Select(m => m.MomentDate).Distinct().ToListAsync(ct);
        return dates.Select(d => clock.ToLocal(d).Year).Append(clock.Today.Year).Distinct().OrderDescending().ToArray();
    }

    public async Task<IReadOnlyList<MemoryEntry>> OnThisDayAsync(int viewerId, DateOnly today, CancellationToken ct) {
        // 只投影索引中的日期和编号。按站点日历比较，2 月 29 日只匹配真实的闰日。
        var past = Published(viewerId).Where(m => m.MomentDate < clock.ToUtc(new DateTime(today.Year, 1, 1)));
        var candidates = await past.Select(m => new { m.Id, m.MomentDate }).ToListAsync(ct);
        var ids = candidates.Where(m => {
            var date = clock.ToLocal(m.MomentDate);
            return date.Day == today.Day && date.Month == today.Month;
        }).Select(m => m.Id).ToArray();
        if (ids.Length == 0) return [];
        return await ReadAsync(viewerId, past.Where(m => ids.Contains(m.Id)), false, ct);
    }

    public Task<IReadOnlyList<MemoryEntry>> EntriesAsync(int viewerId, int? year, int? month, CancellationToken ct,
        bool groupPhotos = true, DateOnly? date = null) {
        var query = Published(viewerId);
        if (date is { } day) {
            var start = clock.ToUtc(day.ToDateTime(TimeOnly.MinValue));
            var end = clock.ToUtc(day.AddDays(1).ToDateTime(TimeOnly.MinValue));
            query = query.Where(m => m.MomentDate >= start && m.MomentDate < end);
        } else if (year.HasValue) {
            var first = new DateTime(year.Value, month ?? 1, 1);
            var start = clock.ToUtc(first);
            var end = clock.ToUtc(month.HasValue ? first.AddMonths(1) : first.AddYears(1));
            query = query.Where(m => m.MomentDate >= start && m.MomentDate < end);
        }
        return ReadAsync(viewerId, query, groupPhotos, ct);
    }

    [GeneratedRegex("""<img\b[^>]*?\ssrc=["'](?<url>/uploads/[^"']+)["']""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LegacyImages();

    public Task<IReadOnlyList<MemoryEntry>> SelectedAsync(int viewerId, int[] ids, CancellationToken ct, bool groupPhotos = false) =>
        ReadAsync(viewerId, Published(viewerId).Where(m => ids.Contains(m.Id)), groupPhotos, ct);

    private async Task<IReadOnlyList<MemoryEntry>> ReadAsync(int viewerId, IQueryable<Moment> query, bool groupPhotos,
        CancellationToken ct) {
        var entries = new List<MemoryEntry>();
        // 外链可能带跟踪参数，回忆页只汇总站内旧附件与有权限的群晖照片。
        await foreach (var row in query.OrderByDescending(m => m.MomentDate).ThenByDescending(m => m.Id)
            .Select(m => new { m.Id, m.Title, m.Slug, m.MomentDate, m.Location, m.IsTrip, m.Author!.Role,
                m.CoverUrl, Legacy = m.ContentHtml.Contains("/uploads/") ? m.ContentHtml : null })
            .AsAsyncEnumerable().WithCancellation(ct)) {
            var entry = new MemoryEntry(row.Id, row.Title, row.Slug, DateOnly.FromDateTime(clock.ToLocal(row.MomentDate)),
                row.Location ?? "", row.IsTrip, row.Role, row.CoverUrl ?? "");
            var urls = new HashSet<string>(StringComparer.Ordinal);
            void AddLocal(string url) {
                if (url.StartsWith("/uploads/", StringComparison.Ordinal) && ObjectKeyFactory.IsSafe(url[9..]) && urls.Add(url)) {
                    entry.Images.Add(new MemoryImage(url, url));
                }
            }
            AddLocal(entry.Cover);
            if (row.Legacy != null) {
                foreach (Match match in LegacyImages().Matches(row.Legacy)) AddLocal(WebUtility.HtmlDecode(match.Groups["url"].Value));
            }
            entries.Add(entry);
        }
        if (entries.Count == 0 || !options.Enabled) return entries;
        var byId = entries.ToDictionary(e => e.Id);
        var photos = Pictures(viewerId).Where(r => query.Any(m => m.Id == r.MomentId));
        if (groupPhotos) {
            // Pictures 已按发布状态、作者和当前服务器授权。不要为每张照片都加载绑定会话和位置。
            // 分页仍在按来源归并后进行，确保同图关联的日记完整。
            var authorized = photos.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
                .Select(r => new { r.Id, r.MomentId, r.BindingId, r.ProtectedPhoto });
            await foreach (var photo in authorized.AsAsyncEnumerable().WithCancellation(ct)) {
                if (!byId.TryGetValue(photo.MomentId!.Value, out var entry)) continue;
                var url = SynologyPictures.Url(photo.Id);
                var identity = library.PublishedPhotoIdentity(photo.BindingId, photo.Id, photo.ProtectedPhoto);
                entry.Images.Add(new MemoryImage(url, identity ?? url));
            }
        } else {
            // 日历、首页只需要封面，不解密图库标识。
            var rows = await photos.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
                .Select(r => new { r.Id, r.MomentId }).ToListAsync(ct);
            foreach (var photo in rows) {
                if (!byId.TryGetValue(photo.MomentId!.Value, out var entry)) continue;
                var url = SynologyPictures.Url(photo.Id);
                entry.Images.Add(new MemoryImage(url, url));
            }
        }
        return entries;
    }

    public static IReadOnlyList<MemoryPhoto> Album(IEnumerable<MemoryEntry> entries) =>
        entries.SelectMany(e => e.Images.Select(i => (Image: i, Story: e)))
            .GroupBy(pair => pair.Image.Identity, StringComparer.Ordinal)
            .Select(g => new MemoryPhoto(g.First().Image.Url, g.Select(p => p.Story).DistinctBy(e => e.Id).ToArray()))
            .ToArray();

    public async Task<IReadOnlyList<MemoryAnniversary>> AnniversariesAsync(int year, CancellationToken ct) {
        var events = await db.Anniversaries.AsNoTracking()
            .Select(a => new { a.Id, a.Title, a.AnniversaryDate, a.RepeatYearly, a.CalendarType, a.Kind }).ToListAsync(ct);
        var dates = new List<MemoryAnniversary>();
        foreach (var item in events) {
            var origin = item.AnniversaryDate;
            if (origin.Year > year) continue;
            var lunar = item.CalendarType == AnniversaryCalendarType.Lunar;
            void Add(DateOnly date, int years = 0) {
                if (date.Year == year && date >= origin) dates.Add(new(item.Id, date, item.Title, lunar,
                    origin, years, !lunar && item.Kind == AnniversaryKind.Love));
            }
            if (!item.RepeatYearly) Add(origin);
            else if (!lunar) Add(new DateOnly(year, origin.Month, Math.Min(origin.Day, DateTime.DaysInMonth(year, origin.Month))), year - origin.Year);
            else {
                // 一个公历年可能跨两个农历年，同一个农历纪念日也可能出现两次。
                var original = ChineseLunarCalendar.FromSolar(origin);
                for (var y = Math.Max(year - 1, original.Year); y <= Math.Min(year, ChineseLunarCalendar.MaximumYear); y++) {
                    Add(ChineseLunarCalendar.RecurrenceInYear(original, y), y - original.Year);
                }
            }
        }
        return dates.OrderBy(a => a.Date).ThenBy(a => a.Id).ToArray();
    }
}
