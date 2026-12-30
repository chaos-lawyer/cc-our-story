// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Entities;
using OurStory.Core.Time;
using OurStory.Data;

namespace OurStory.Web.Infrastructure;

public static class FamilySharing {
    public const int ReviewDays = 30;

    public static IQueryable<FamilyAlbum> ForPair(this IQueryable<FamilyAlbum> albums, int me, int partner) =>
        albums.Where(a => (a.CreatorId == me && (a.ReviewerId == null || a.ReviewerId == partner)
                && (a.ApprovedBy == null || a.ApprovedBy == partner)) ||
            (a.CreatorId == partner && (a.ReviewerId == null || a.ReviewerId == me)
                && (a.ApprovedBy == null || a.ApprovedBy == me)));

    // 新相册的 Expires 在确认前表示审核期限，生成链接后才表示对外分享的截止时间。
    public static bool Approve(FamilyAlbum album, int me, int partner, DateTimeOffset now) {
        if (album.CreatorId != partner || partner == me || album.ReviewerId is int reviewer && reviewer != me ||
            album.ApprovedBy != null || album.ShareKey != null || album.Expires <= now) return false;
        if (album.ShareDays is int days) {
            if (days is not (1 or 7 or 30)) return false;
            album.Expires = now.AddDays(days);
        }
        album.ApprovedBy = me;
        album.ShareKey = Guid.NewGuid();
        return true;
    }

    // 只清理曾告知自动删除的待确认副本。已分享、升级前留下的相册和源照片不动。
    public static Task<int> ClearPendingAsync(OurStoryDbContext db, DateTimeOffset now, CancellationToken ct) =>
        db.FamilyAlbums.Where(a => a.ShareDays != null && a.ApprovedBy == null && a.ShareKey == null && a.Expires <= now)
            .ExecuteDeleteAsync(ct);
}

internal sealed class FamilyReviewCleanup(IServiceScopeFactory scopes, ILogger<FamilyReviewCleanup> logger) : BackgroundService {
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do {
            try {
                await using var scope = scopes.CreateAsyncScope();
                await FamilySharing.ClearPendingAsync(scope.ServiceProvider.GetRequiredService<OurStoryDbContext>(),
                    SiteClock.UtcNow, stoppingToken);
            } catch (Exception ex) when (ex is not OperationCanceledException) {
                logger.LogError(ex, "清理过期待确认的家庭相册副本失败，稍后重试");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
