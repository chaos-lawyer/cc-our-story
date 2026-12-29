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
        UserRole? author = null, int? year = null) {
        var site = await settings.GetAsync(cancellationToken);
        var pageSize = site.MomentsPageSize;
        page = page < 1 ? 1 : page;

        var query = Visible(viewer);
        if (author is UserRole.Boy or UserRole.Girl) {
            query = query.Where(m => m.Author != null && m.Author.Role == author);
        }
        if (year is >= 2 and <= 9998) {
            var first = new DateTime(year.Value, 1, 1);
            var start = clock.ToUtc(first);
            var end = clock.ToUtc(first.AddYears(1));
            query = query.Where(m => m.MomentDate >= start && m.MomentDate < end);
        }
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

    public async Task<IReadOnlyList<MomentCard>> GetLatestAsync(int count, MomentViewer viewer, CancellationToken cancellationToken = default) {
        var site = await settings.GetAsync(cancellationToken);

        var moments = await Visible(viewer)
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
        var moment = await Visible(viewer)
            .Include(item => item.Author)
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.Slug == slug, cancellationToken);

        if (moment is null) {
            return null;
        }

        var site = await settings.GetAsync(cancellationToken);
        var locked = viewer.IsLockedFor(moment);
        var localDate = clock.ToLocal(moment.MomentDate);

        var previous = await Visible(viewer)
            .Where(item => item.MomentDate < moment.MomentDate)
            .OrderByDescending(item => item.MomentDate)
            .Select(item => new MomentLink(item.Title, item.Slug))
            .FirstOrDefaultAsync(cancellationToken);

        var next = await Visible(viewer)
            .Where(item => item.MomentDate > moment.MomentDate)
            .OrderBy(item => item.MomentDate)
            .Select(item => new MomentLink(item.Title, item.Slug))
            .FirstOrDefaultAsync(cancellationToken);

        var commentCount = await db.Comments
            .CountAsync(comment => comment.MomentId == moment.Id && comment.IsApproved, cancellationToken);
        var author = Byline(moment, site);

        return new MomentDetail {
            Id = moment.Id,
            Title = moment.Title,
            Slug = moment.Slug,
            ContentHtml = locked ? string.Empty : SynologyPictures.Body(moment, viewer),
            Mood = Fallback(moment.Mood, "日常"),
            Location = moment.Location ?? string.Empty,
            MomentDate = localDate,
            IsLocked = locked,
            IsProtected = moment.IsProtected,
            AllowComment = moment.AllowComment && !locked,
            AuthorName = author.Name,
            AuthorRole = author.Role,
            AuthorAvatar = author.Avatar,
            LoveDay = LoveTimeline.ElapsedDays(localDate, site.LoveStartedAt),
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

    public async Task<PagedList<Moment>> ListForAdminAsync(int page, int pageSize, int? authorId = null, CancellationToken cancellationToken = default, int? viewerId = null, bool draftsOnly = false) {
        page = page < 1 ? 1 : page;
        pageSize = pageSize < 1 ? 20 : pageSize;

        var query = Readable(viewerId);
        if (draftsOnly) query = query.Where(m => m.Status == MomentStatus.Draft && m.AuthorId == viewerId);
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

        if ((wasDraft || model.Status != MomentStatus.Published) && model.EditorId != moment.AuthorId) {
            return false;
        }
        if (model.SourceVersion.HasValue && model.SourceVersion != moment.UpdatedAt.ToUnixTimeMilliseconds()) {
            throw new DbUpdateConcurrencyException();
        }
        var draft = await FindDraftAsync(model, model.EditorId, id, cancellationToken);

        await ApplyAsync(moment, model, cancellationToken);
        try {
            await SynologyPictures.AttachAsync(db, moment, model.EditorId, hadPhotos, cancellationToken, draft?.Id);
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
        var moment = await db.Moments.FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (moment is null || !SynologyPictures.CanManage(moment, editorId)) {
            return false;
        }

        // 留言之间还有父子关系，外键设成了 Restrict，所以先按层级从下往上删
        var comments = await db.Comments.Where(comment => comment.MomentId == id).ToListAsync(cancellationToken);
        db.Comments.RemoveRange(comments.Where(comment => comment.ParentId is not null));
        db.Comments.RemoveRange(comments.Where(comment => comment.ParentId is null));
        _ = db.Moments.Remove(moment);

        _ = await db.SaveChangesAsync(cancellationToken);
        return true;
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
        moment.Title = model.Title.Trim();
        moment.Content = model.Content ?? string.Empty;
        moment.ContentHtml = markdown.ToHtml(moment.Content);
        moment.Mood = Trim(model.Mood);
        moment.Location = Trim(model.Location);
        moment.IsTrip = model.IsTrip;
        moment.Password = Trim(model.Password);
        moment.Status = model.Status;
        moment.AllowComment = model.AllowComment;
        moment.MomentDate = clock.ToUtc(model.MomentDate);
        moment.UpdatedAt = DateTimeOffset.FromUnixTimeMilliseconds(Math.Max(
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), moment.UpdatedAt.ToUnixTimeMilliseconds() + 1));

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

    private IQueryable<Moment> Visible(MomentViewer viewer) =>
        Readable(viewer.IsOwner ? viewer.UserId : null);

    private IQueryable<Moment> Readable(int? viewerId) => db.Moments
        .Where(moment => moment.Status == MomentStatus.Published || moment.AuthorId == viewerId);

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
        var localDate = clock.ToLocal(moment.MomentDate);
        var author = Byline(moment, site);

        return new MomentCard {
            Id = moment.Id,
            Title = moment.Title,
            Slug = moment.Slug,
            Excerpt = locked ? "这段回忆已上锁，输入密码后才能查看" : moment.Summary ?? string.Empty,
            CoverUrl = locked || (SynologyPictures.IsPhoto(moment.CoverUrl) && !SynologyPictures.CanView(moment, viewer))
                ? string.Empty : moment.CoverUrl ?? string.Empty,
            Mood = Fallback(moment.Mood, "日常"),
            Location = moment.Location ?? string.Empty,
            MomentDate = localDate,
            IsLocked = locked,
            IsProtected = moment.IsProtected,
            AuthorName = author.Name,
            AuthorRole = author.Role,
            AuthorAvatar = author.Avatar,
            CommentCount = commentCounts.GetValueOrDefault(moment.Id),
            LoveDay = LoveTimeline.ElapsedDays(localDate, site.LoveStartedAt)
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
