// Copyright (c) 2026 Keeleycenc.
// Licensed under the MIT License.
// See LICENSE file in the project root for full license information.

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Core.Models;
using OurStory.Core.Text;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Services.HeartPoints;
using OurStory.Services.LlmAtmosphere;
using OurStory.Services.Notifications;
using OurStory.Services.Settings;

namespace OurStory.Services.Moments;

public sealed class AudienceChangedException() : Exception("访客访问设置已变更，请重新核对可见范围。");

internal class MomentService(
    OurStoryDbContext db,
    ISettingsService settings,
    IMarkdownRenderer markdown,
    IHeartPointService heartPoints,
    INotificationQueue notifications,
    ILlmAtmosphereScheduler atmosphere,
    SiteClock clock) : IMomentService {
    public async Task<PagedList<MomentCard>> GetPageAsync(int page, MomentViewer viewer, CancellationToken cancellationToken = default,
        UserRole? author = null, int? year = null, string? search = null, DateOnly? date = null, string? tag = null) {
        var site = await settings.GetAsync(cancellationToken);
        var pageSize = site.MomentsPageSize;
        page = page < 1 ? 1 : page;

        // 访客只沿用已有的年份、作者筛选，不能用条目数量试探受保护的内容。
        var member = viewer.IsOwner && viewer.UserId.HasValue;
        if (!member && (date.HasValue || !string.IsNullOrWhiteSpace(search) || !string.IsNullOrWhiteSpace(tag)))
            return PagedList<MomentCard>.Empty(pageSize);
        var query = Filtered(PublishedFor(viewer), author, year, search, tag);
        if (date is { } day) query = Between(query, day, day);
        var total = await query.CountAsync(cancellationToken);

        var moments = await query
            .OrderByDescending(moment => moment.MomentDate)
            .ThenByDescending(moment => moment.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Include(moment => moment.Author)
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        var counts = await CommentCountsAsync(moments, cancellationToken);
        var cards = moments.Select(moment => ToCard(moment, viewer, site, counts)).ToList();

        return new PagedList<MomentCard>(cards, page, pageSize, total);
    }

    public async Task<IReadOnlyDictionary<DateOnly, int>> GetCalendarAsync(
        DateOnly first, DateOnly last, MomentViewer viewer, UserRole? author = null, int? year = null,
        string? search = null, string? tag = null, CancellationToken cancellationToken = default) {
        var counts = new Dictionary<DateOnly, int>();
        if (!viewer.IsOwner || viewer.UserId is not { } id || first > last) return counts;
        var query = Filtered(Shared(id), author, year, search, tag);
        // 只读取时间戳。按站点时区逐条归日，避免固定 UTC 偏移导致跨夏令时统计错误。
        var times = Between(query, first, last).Select(m => m.MomentDate).AsAsyncEnumerable();
        await foreach (var instant in times.WithCancellation(cancellationToken)) {
            var day = DateOnly.FromDateTime(clock.ToLocal(instant));
            counts[day] = counts.GetValueOrDefault(day) + 1;
        }
        return counts;
    }

    public async Task<IReadOnlyList<MomentCard>> GetLatestAsync(int count, MomentViewer viewer, CancellationToken cancellationToken = default) {
        var site = await settings.GetAsync(cancellationToken);

        var moments = await PublishedFor(viewer)
            .OrderByDescending(moment => moment.MomentDate)
            .ThenByDescending(moment => moment.Id)
            .Take(count)
            .Include(moment => moment.Author)
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        var counts = await CommentCountsAsync(moments, cancellationToken);
        return [.. moments.Select(moment => ToCard(moment, viewer, site, counts))];
    }

    public Task<int> CountPublishedAsync(CancellationToken cancellationToken = default) =>
        db.Moments.CountAsync(moment => moment.Status == MomentStatus.Published, cancellationToken);

    public Task<int> CountAsync(CancellationToken cancellationToken = default, int? viewerId = null) =>
        Readable(viewerId).CountAsync(cancellationToken);

    public async Task<MomentDetail?> GetDetailAsync(string slug, MomentViewer viewer, CancellationToken cancellationToken = default) {
        var moment = await Readable(viewer.IsOwner ? viewer.UserId : null)
            .Include(item => item.Author)
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.Slug == slug, cancellationToken);

        if (moment is null) {
            return null;
        }

        var site = await settings.GetAsync(cancellationToken);
        var locked = viewer.IsLockedFor(moment);
        var localDate = clock.ToLocal(moment.MomentDate);

        var previous = await Published()
            .Where(item => item.MomentDate < moment.MomentDate ||
                (item.MomentDate == moment.MomentDate && item.Id < moment.Id))
            .OrderByDescending(item => item.MomentDate).ThenByDescending(item => item.Id)
            .Select(item => new MomentLink(item.Title, item.Slug))
            .FirstOrDefaultAsync(cancellationToken);

        var next = await Published()
            .Where(item => item.MomentDate > moment.MomentDate ||
                (item.MomentDate == moment.MomentDate && item.Id > moment.Id))
            .OrderBy(item => item.MomentDate).ThenBy(item => item.Id)
            .Select(item => new MomentLink(item.Title, item.Slug))
            .FirstOrDefaultAsync(cancellationToken);

        var commentCount = await db.Comments
            .CountAsync(comment => comment.MomentId == moment.Id && comment.IsApproved, cancellationToken);
        var author = Byline(moment, site);

        var draft = moment.Status == MomentStatus.Draft;
        var showMetadata = viewer.IsOwner && viewer.UserId is { } memberId &&
            (moment.Weather != null || moment.Tags != null) &&
            (moment.AuthorId == memberId || await Shared(memberId).AnyAsync(m => m.Id == moment.Id, cancellationToken));
        return new MomentDetail {
            IsDraft = draft,
            IsMine = viewer.IsOwner && moment.AuthorId == viewer.UserId,
            OtherStories = !draft && viewer.IsOwner && viewer.UserId is { } userId
                ? await DayStoriesAsync(moment, userId, site, cancellationToken) : [],
            Id = moment.Id,
            Title = moment.Title,
            Slug = moment.Slug,
            ContentHtml = locked ? string.Empty : SynologyPictures.Body(moment, viewer),
            Mood = locked ? string.Empty : Fallback(moment.Mood, "日常"),
            Location = locked ? string.Empty : moment.Location ?? string.Empty,
            Weather = showMetadata ? moment.Weather ?? string.Empty : string.Empty,
            Tags = showMetadata ? moment.Tags?.Split(',', StringSplitOptions.RemoveEmptyEntries) ?? [] : [],
            MomentDate = localDate,
            IsLocked = locked,
            IsProtected = moment.IsProtected,
            AllowComment = !draft && moment.AllowComment && !locked,
            AuthorName = author.Name,
            AuthorRole = author.Role,
            AuthorAvatar = author.Avatar,
            LoveDay = LoveTimeline.DayNumber(localDate, site.LoveStartedAt),
            CommentCount = commentCount,
            Previous = previous,
            Next = next
        };
    }

    public async Task<int?> UnlockAsync(string slug, string password, CancellationToken cancellationToken = default) {
        var moment = await db.Moments.AsNoTracking()
            .FirstOrDefaultAsync(item => item.Slug == slug && item.Status == MomentStatus.Published, cancellationToken);

        if (moment is null || !moment.IsProtected) {
            return null;
        }

        // 访问密码是给自己人用的暗号，不是账号口令，比对明文即可
        return string.Equals(moment.Password, password, StringComparison.Ordinal) ? moment.Id : null;
    }

    public async Task<PagedList<Moment>> ListForAdminAsync(int page, int pageSize, int? authorId = null, CancellationToken cancellationToken = default, int? viewerId = null, bool draftsOnly = false, bool trashedOnly = false) {
        page = page < 1 ? 1 : page;
        pageSize = pageSize < 1 ? 20 : pageSize;

        var query = draftsOnly || trashedOnly
            ? db.Moments.Where(m => m.AuthorId == viewerId && m.Status == (trashedOnly ? MomentStatus.Trashed : MomentStatus.Draft))
            : Published();
        if (authorId is { } id) query = query.Where(moment => moment.AuthorId == id);

        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(moment => moment.MomentDate)
            .ThenByDescending(moment => moment.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Include(moment => moment.Author)
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        return new PagedList<Moment>(items, page, pageSize, total);
    }

    public Task<Moment?> GetByIdAsync(int id, CancellationToken cancellationToken = default, int? viewerId = null) =>
        Readable(viewerId).AsNoTracking().FirstOrDefaultAsync(moment => moment.Id == id, cancellationToken);

    public async Task<Moment> CreateAsync(MomentEditModel model, int authorId, CancellationToken cancellationToken = default) {
        ArgumentNullException.ThrowIfNull(model);

        await using var transaction = await BeginSubmissionAsync(model, cancellationToken);
        var draft = await FindDraftAsync(model, authorId, null, cancellationToken);
        var moment = new Moment {
            AuthorId = authorId,
            CreatedAt = DateTimeOffset.UtcNow
        };

        await ApplyAsync(moment, model, cancellationToken);
        await SynologyPictures.AttachAsync(db, moment, authorId, false, cancellationToken, draft?.Id);
        _ = db.Moments.Add(moment);
        // 关联随本次提交一起写入。副本和正式草稿不会通过清单提前展示。
        if (model.ChecklistItemId is int item && model.EditorId == authorId &&
            await db.ChecklistItems.AnyAsync(c => c.Id == item && c.RemovedAt == null &&
                db.Users.Any(u => u.Id == authorId && u.IsActive && u.CoupleRelationshipId == c.RelationshipId &&
                    u.CoupleRelationship!.IsActive), cancellationToken)) {
            db.ChecklistMoments.Add(new ChecklistMoment { ChecklistItemId = item, Moment = moment });
        }
        RecordSubmission(model, moment, null);
        CompleteDraft(draft);
        _ = await db.SaveChangesAsync(cancellationToken);
        if (transaction != null) await transaction.CommitAsync(cancellationToken);
        await AwardAsync(moment, cancellationToken);
        await NotifyAsync(moment, cancellationToken);
        Stir(moment);
        return moment;
    }

    public async Task<bool> UpdateAsync(int id, MomentEditModel model, CancellationToken cancellationToken = default) {
        ArgumentNullException.ThrowIfNull(model);

        await using var transaction = await BeginSubmissionAsync(model, cancellationToken);
        var moment = await db.Moments.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (moment is null) {
            return false;
        }

        var wasDraft = moment.Status == MomentStatus.Draft;
        var hadPhotos = SynologyPictures.HasPhotos(moment);

        if (hadPhotos && model.EditorId != moment.AuthorId) {
            throw new PhotoSelectionException("含群晖照片的记录只能由原作者编辑和发布。");
        }

        if (!SynologyPictures.CanManage(moment, model.EditorId)) {
            return false;
        }
        if (model.SourceVersion.HasValue && model.SourceVersion != moment.UpdatedAt.ToUnixTimeMilliseconds()) {
            throw new DbUpdateConcurrencyException();
        }
        var draft = await FindDraftAsync(model, model.EditorId, id, cancellationToken);

        var previousDay = clock.ToLocal(moment.MomentDate).Date;
        await ApplyAsync(moment, model, cancellationToken);
        try {
            await SynologyPictures.AttachAsync(db, moment, model.EditorId, hadPhotos, cancellationToken, draft?.Id);
            if (moment.Status != MomentStatus.Published || clock.ToLocal(moment.MomentDate).Date != previousDay)
                await UnpairAsync(moment, cancellationToken);
            RecordSubmission(model, moment, id);
            CompleteDraft(draft);
        } catch (PhotoSelectionException) {
            var entry = db.Entry(moment);
            entry.CurrentValues.SetValues(entry.OriginalValues);
            throw;
        }
        _ = await db.SaveChangesAsync(cancellationToken);

        if (transaction != null) await transaction.CommitAsync(cancellationToken);

        // 只有「草稿转正」才算一次发布
        if (wasDraft) {
            await AwardAsync(moment, cancellationToken);
            await NotifyAsync(moment, cancellationToken);
            Stir(moment);
        }

        return true;
    }

    public async Task<bool> DeleteAsync(int id, int? editorId, CancellationToken cancellationToken = default) {
        var moment = await db.Moments.SingleOrDefaultAsync(m => m.Id == id, cancellationToken);
        if (moment == null || !SynologyPictures.CanManage(moment, editorId)) return false;

        await UnpairAsync(moment, cancellationToken);
        // 保留原文、留言树、照片绑定及提交回执。已导入的地图位置需要作者再次授权。
        var tagged = await db.SynologyReferences
            .Where(r => r.MomentId == id && r.ProtectedLocation != null).ToListAsync(cancellationToken);
        foreach (var photo in tagged) photo.ProtectedLocation = null;
        moment.Status = MomentStatus.Trashed;
        Touch(moment);
        return await SaveChangeAsync(cancellationToken);
    }

    public async Task<bool> RestoreAsync(int id, int userId, CancellationToken ct = default) {
        var moment = await db.Moments.SingleOrDefaultAsync(m =>
            m.Id == id && m.AuthorId == userId && m.Status == MomentStatus.Trashed, ct);
        if (moment == null) return false;
        moment.Status = MomentStatus.Draft;
        Touch(moment);
        return await SaveChangeAsync(ct);
    }

    public async Task<bool> PairAsync(int id, int otherId, int userId, bool unlink, CancellationToken ct = default) {
        if (id == otherId) return false;
        var rows = await Shared(userId).Where(m => m.Id == id || m.Id == otherId).ToListAsync(ct);
        if (rows.Count != 2) return false;
        var a = rows[0];
        var b = rows[1];
        if (a.AuthorId == b.AuthorId || (a.AuthorId != userId && b.AuthorId != userId)) return false;
        if (unlink) {
            if (a.PairedMomentId != b.Id || b.PairedMomentId != a.Id) return false;
            a.PairedMomentId = b.PairedMomentId = null;
        } else {
            if (a.PairedMomentId.HasValue || b.PairedMomentId.HasValue ||
                clock.ToLocal(a.MomentDate).Date != clock.ToLocal(b.MomentDate).Date) return false;
            a.PairedMomentId = b.Id;
            b.PairedMomentId = a.Id;
        }
        // 两条关联同一次 SaveChanges 落库，配对字段和正文版本都是并发令牌。
        return await SaveChangeAsync(ct);
    }

    private async Task<bool> SaveChangeAsync(CancellationToken ct) {
        try {
            await db.SaveChangesAsync(ct);
            return true;
        } catch (DbUpdateConcurrencyException) {
            return false;
        }
    }

    private async Task UnpairAsync(Moment moment, CancellationToken ct) {
        if (moment.PairedMomentId is not { } otherId) return;
        var other = await db.Moments.SingleOrDefaultAsync(m => m.Id == otherId && m.PairedMomentId == moment.Id, ct);
        moment.PairedMomentId = null;
        if (other != null) other.PairedMomentId = null;
    }

    private static void Touch(Moment moment) =>
        moment.UpdatedAt = DateTimeOffset.FromUnixTimeMilliseconds(Math.Max(
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), moment.UpdatedAt.ToUnixTimeMilliseconds() + 1));

    private async Task<IReadOnlyList<DayStory>> DayStoriesAsync(Moment moment, int userId, SiteSettings site, CancellationToken ct) {
        var day = clock.ToLocal(moment.MomentDate).Date;
        if (day.Year is < 2 or > 9998) return [];
        var from = clock.ToUtc(day);
        var to = clock.ToUtc(day.AddDays(1));
        var readable = Shared(userId);
        var rows = await readable.Where(m => m.AuthorId != moment.AuthorId && m.MomentDate >= from && m.MomentDate < to &&
                readable.Any(source => source.Id == moment.Id))
            .OrderByDescending(m => m.Id == moment.PairedMomentId)
            .ThenByDescending(m => m.MomentDate).ThenByDescending(m => m.Id)
            .Select(m => new { m.Id, m.Title, m.Slug, m.Author!.Role, m.Summary, m.PairedMomentId })
            .ToListAsync(ct);
        return [.. rows.Select(m => new DayStory(m.Id, m.Title, m.Slug, site.RoleName(m.Role), m.Summary ?? "",
            m.PairedMomentId == moment.Id && moment.PairedMomentId == m.Id,
            !moment.PairedMomentId.HasValue && !m.PairedMomentId.HasValue))];
    }

    #region 私有方法

    // SQLite 写事务中复核站点可见性，正式记录、照片归属、副本移交和回执一次提交。
    // 奖励与通知只在回执落库后触发，输掉唯一键竞争的请求不能再触发副作用。
    private async Task<IDbContextTransaction?> BeginSubmissionAsync(
        MomentEditModel model, CancellationToken ct) {
        if (!model.SubmissionId.HasValue) return null;
        var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        try {
            if (model.Status == MomentStatus.Published) {
                var isPrivate = !await db.Settings.AnyAsync(s => s.Key == "site.private" && s.Value == "false", ct);
                if (isPrivate != model.ReviewedPrivate) throw new AudienceChangedException();
            }
            return transaction;
        } catch {
            if (transaction != null) await transaction.DisposeAsync();
            throw;
        }
    }

    private void RecordSubmission(MomentEditModel model, Moment moment, int? sourceId) {
        if (model.SubmissionId is not { } id) return;
        db.MomentSubmissions.Add(new MomentSubmission {
            Id = id,
            UserId = model.EditorId ?? throw new InvalidOperationException(),
            SourceId = sourceId,
            Moment = moment,
            Intent = model.Intent ?? throw new InvalidOperationException()
        });
    }

    private async Task<EditorDraft?> FindDraftAsync(MomentEditModel model, int? editorId, int? momentId, CancellationToken ct) {
        if (model.EditorDraftId is not { } id) {
            if (model.DraftRevision != 0) throw new DbUpdateConcurrencyException();
            return null;
        }
        var draft = await db.EditorDrafts.SingleOrDefaultAsync(d => d.Id == id, ct);
        if (draft == null && model.DraftRevision == 0) return null;
        if (draft == null || draft.UserId != editorId || draft.MomentId != momentId ||
            draft.Revision != model.DraftRevision || draft.SourceVersion != model.SourceVersion) {
            throw new DbUpdateConcurrencyException();
        }
        return draft;
    }

    private void CompleteDraft(EditorDraft? draft) {
        if (draft == null) return;
        // 先让 EF 识别已经转为正式引用的照片，未采用的临时引用再随副本级联删除。
        db.ChangeTracker.DetectChanges();
        db.EditorDrafts.Remove(draft);
    }

    private async Task AwardAsync(Moment moment, CancellationToken cancellationToken) {
        if (moment.Status != MomentStatus.Published) {
            return;
        }

        _ = await heartPoints.AwardDailyAsync(
            moment.AuthorId,
            HeartPointReason.MomentPublished,
            clock.TodayKey,
            cancellationToken);
    }

    private async Task NotifyAsync(Moment moment, CancellationToken cancellationToken) {
        if (moment.Status != MomentStatus.Published) {
            return;
        }

        var site = await settings.GetAsync(cancellationToken);
        var author = site.RoleName(await AuthorRoleAsync(moment.AuthorId, cancellationToken));

        var body = moment.IsProtected
            ? $"「{moment.Title}」上了锁，打开看看吧"
            : Preview(moment);

        _ = notifications.Enqueue(NotificationRequest.ToPartner(
            NotificationTopic.Moment,
            moment.AuthorId,
            new PushMessage(
                $"{author}写了新的点点滴滴",
                body,
                $"/moments/{moment.Slug}",
                $"moment-{moment.Id}")));
    }

    private void Stir(Moment moment) {
        if (moment.Status != MomentStatus.Published || !moment.AllowComment) {
            return;
        }

        atmosphere.OnMomentPublished(moment.Id, moment.IsProtected);
    }

    private async Task<UserRole> AuthorRoleAsync(int authorId, CancellationToken cancellationToken) =>
        await db.Users
            .Where(user => user.Id == authorId)
            .Select(user => user.Role)
            .FirstOrDefaultAsync(cancellationToken);

    private static string Preview(Moment moment) {
        var summary = (moment.Summary ?? HtmlText.Excerpt(moment.ContentHtml, 60)).Trim();
        return summary.Length == 0 ? moment.Title : $"{moment.Title} · {summary}";
    }

    private async Task ApplyAsync(Moment moment, MomentEditModel model, CancellationToken cancellationToken) {
        if (model.Status is not (MomentStatus.Draft or MomentStatus.Published))
            throw new ArgumentOutOfRangeException(nameof(model));
        if (MomentMetadata.Validate(model.Weather, model.Tags) is { } error)
            throw new ArgumentException(error, nameof(model));
        moment.Title = model.Title.Trim();
        moment.Content = model.Content ?? string.Empty;
        moment.ContentHtml = markdown.ToHtml(moment.Content);
        moment.Mood = Trim(model.Mood);
        moment.Weather = Trim(model.Weather);
        moment.Tags = MomentMetadata.NormalizeTags(model.Tags);
        moment.Location = Trim(model.Location);
        moment.IsTrip = model.IsTrip;
        moment.Password = Trim(model.Password);
        moment.Status = model.Status;
        moment.AllowComment = model.AllowComment;
        moment.MomentDate = clock.ToUtc(model.MomentDate);
        Touch(moment);

        moment.Summary = Trim(model.Summary) ?? HtmlText.Excerpt(moment.ContentHtml, 140);
        moment.CoverUrl = Trim(model.CoverUrl) ?? NullIfEmpty(HtmlText.FirstImage(moment.ContentHtml));

        var desired = SlugFactory.Normalize(model.Slug);
        if (desired.Length == 0) {
            desired = SlugFactory.FromTitle(moment.Title, model.MomentDate);
        }

        if (!string.Equals(desired, moment.Slug, StringComparison.Ordinal)) {
            moment.Slug = await UniqueSlugAsync(desired, moment.Id, cancellationToken);
        }
    }

    private async Task<string> UniqueSlugAsync(string desired, int selfId, CancellationToken cancellationToken) {
        var candidate = desired;
        var suffix = 2;

        while (await db.Moments.AnyAsync(moment => moment.Slug == candidate && moment.Id != selfId, cancellationToken)) {
            candidate = $"{desired}-{suffix++}";
        }

        return candidate;
    }

    private IQueryable<Moment> Published() => db.Moments.Where(m => m.Status == MomentStatus.Published);

    private IQueryable<Moment> PublishedFor(MomentViewer viewer) =>
        viewer.IsOwner && viewer.UserId is { } id ? Shared(id) : Published();

    // SQLite 的 lower() 仅转换 ASCII。检索词要按同一规则转换，才能搜回原样输入的「Été」等标签。
    private static string SearchKey(string text) =>
        new(text.Select(c => char.IsAsciiLetterUpper(c) ? char.ToLowerInvariant(c) : c).ToArray());

    private IQueryable<Moment> Filtered(IQueryable<Moment> query, UserRole? author, int? year, string? search, string? tag) {
        if (author is UserRole.Boy or UserRole.Girl)
            query = query.Where(m => m.Author != null && m.Author.Role == author);
        if (year is >= 2 and <= 9998)
            query = Between(query, new DateOnly(year.Value, 1, 1), new DateOnly(year.Value, 12, 31));
        if (!string.IsNullOrWhiteSpace(search)) {
            var term = SearchKey(search.Trim());
            query = query.Where(m => m.Title.ToLower().Contains(term) || m.Content.ToLower().Contains(term) ||
                (m.Tags != null && m.Tags.ToLower().Contains(term)) ||
                (m.Weather != null && m.Weather.Contains(term)) ||
                (m.Mood != null && m.Mood.ToLower().Contains(term)) ||
                (m.Location != null && m.Location.ToLower().Contains(term)) ||
                m.Comments.Any(c => c.IsApproved && c.Content.ToLower().Contains(term)));
        }
        if (!string.IsNullOrWhiteSpace(tag)) {
            if (MomentMetadata.Validate(null, tag) != null ||
                MomentMetadata.NormalizeTags(tag) is not { } single || single.Contains(','))
                return query.Where(_ => false);
            // 补齐两端边界，避免「旅行」匹配「毕业旅行」或把多个相邻标签当成一个。
            var exact = "," + SearchKey(single) + ",";
            query = query.Where(m => m.Tags != null && ("," + m.Tags.ToLower() + ",").Contains(exact));
        }
        return query;
    }

    private IQueryable<Moment> Between(IQueryable<Moment> query, DateOnly first, DateOnly last) {
        if (first != DateOnly.MinValue) {
            var start = clock.ToUtc(first.ToDateTime(TimeOnly.MinValue));
            query = query.Where(m => m.MomentDate >= start);
        }
        if (last != DateOnly.MaxValue) {
            var end = clock.ToUtc(last.AddDays(1).ToDateTime(TimeOnly.MinValue));
            query = query.Where(m => m.MomentDate < end);
        }
        return query;
    }

    private IQueryable<Moment> Shared(int viewerId) => Published()
        .Where(m => m.Author != null && m.Author.IsActive && m.Author.Role != UserRole.Guest &&
            db.Users.Any(u => u.Id == viewerId && u.IsActive && u.Role != UserRole.Guest &&
                (u.Id == m.AuthorId || (u.CoupleRelationshipId != null &&
                 u.CoupleRelationshipId == m.Author.CoupleRelationshipId && u.CoupleRelationship!.IsActive &&
                 u.Role != m.Author.Role))));

    private IQueryable<Moment> Readable(int? viewerId) => db.Moments
        .Where(moment => moment.Status == MomentStatus.Published ||
            (moment.Status == MomentStatus.Draft && moment.AuthorId == viewerId));

    private async Task<Dictionary<int, int>> CommentCountsAsync(List<Moment> moments, CancellationToken cancellationToken) {
        if (moments.Count == 0) {
            return [];
        }

        var ids = moments.Select(moment => moment.Id).ToList();
        return await db.Comments
            .Where(comment => ids.Contains(comment.MomentId) && comment.IsApproved)
            .GroupBy(comment => comment.MomentId)
            .Select(group => new { MomentId = group.Key, Count = group.Count() })
            .ToDictionaryAsync(item => item.MomentId, item => item.Count, cancellationToken);
    }

    private MomentCard ToCard(Moment moment, MomentViewer viewer, SiteSettings site, Dictionary<int, int> commentCounts) {
        var locked = viewer.IsLockedFor(moment);
        var showMetadata = viewer.IsOwner && viewer.UserId.HasValue;
        var localDate = clock.ToLocal(moment.MomentDate);
        var author = Byline(moment, site);

        return new MomentCard {
            Id = moment.Id,
            Title = moment.Title,
            Slug = moment.Slug,
            Excerpt = locked ? "这段回忆已上锁，输入密码后才能查看" : moment.Summary ?? string.Empty,
            CoverUrl = locked || (SynologyPictures.IsPhoto(moment.CoverUrl) && !SynologyPictures.CanView(moment, viewer))
                ? string.Empty : moment.CoverUrl ?? string.Empty,
            Mood = locked ? string.Empty : Fallback(moment.Mood, "日常"),
            Location = locked ? string.Empty : moment.Location ?? string.Empty,
            Weather = showMetadata ? moment.Weather ?? string.Empty : string.Empty,
            Tags = showMetadata ? moment.Tags?.Split(',', StringSplitOptions.RemoveEmptyEntries) ?? [] : [],
            MomentDate = localDate,
            IsLocked = locked,
            IsProtected = moment.IsProtected,
            AuthorName = author.Name,
            AuthorRole = author.Role,
            AuthorAvatar = author.Avatar,
            CommentCount = commentCounts.GetValueOrDefault(moment.Id),
            LoveDay = LoveTimeline.DayNumber(localDate, site.LoveStartedAt)
        };
    }

    private static (UserRole Role, string Name, string Avatar) Byline(Moment moment, SiteSettings site) =>
        moment.Author is { Role: var role }
            ? (role, site.RoleName(role), site.RoleAvatar(role))
            : (UserRole.Guest, "我们", string.Empty);

    private static string Fallback(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value;

    private static string? Trim(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    #endregion
}
