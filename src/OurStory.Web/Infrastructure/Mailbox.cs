// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Core.Models;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Services.Notifications;

namespace OurStory.Web.Infrastructure;

public sealed class Mailbox(OurStoryDbContext db, SiteClock clock, INotificationQueue queue) {
    public Task<int?> PartnerAsync(int me, CancellationToken ct) =>
        db.Users.Where(p => p.IsActive && p.Id != me && p.CoupleRelationshipId != null &&
            p.CoupleRelationship!.IsActive && db.Users.Any(u => u.Id == me && u.IsActive &&
            u.Role != p.Role && u.CoupleRelationshipId == p.CoupleRelationshipId))
            .Select(p => (int?)p.Id).SingleOrDefaultAsync(ct);

    // 同一对账号重新建立关系后，旧关系绑定的图和待寄信不会带到新关系。
    private IQueryable<LoveNote> Current(int me) => db.LoveNotes.Where(n =>
        n.StickerAssetId == null || db.Set<StickerAsset>().Any(a => a.Id == n.StickerAssetId &&
            db.Users.Any(u => u.Id == me && u.IsActive && u.CoupleRelationshipId == a.RelationshipId &&
                u.CoupleRelationship!.IsActive)));

    public IQueryable<LoveNote> Shared(int me, int partner) => Current(me).AsNoTracking()
        .Where(n => n.SentAt != null && ((n.SenderId == me && n.RecipientId == partner)
            || (n.RecipientId == me && n.SenderId == partner)));

    public IQueryable<LoveNote> Sealed(int me) => Current(me).Where(n => n.SentAt == null && n.SenderId == me);

    // 拆信与「晚点回」只认收件人和当前的另一半，浏览或翻页不会改变状态。
    public IQueryable<LoveNote> Received(int me, int partner) => Current(me).AsNoTracking()
        .Where(n => n.SentAt != null && n.SenderId == partner && n.RecipientId == me);

    public async Task<bool> OpenAsync(int me, int partner, Guid id, CancellationToken ct) {
        var note = Received(me, partner).Where(n => n.Id == id);
        var changed = await note.Where(n => !n.Seen)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.Seen, true), ct);
        return changed == 1 || await note.AnyAsync(ct);
    }

    public async Task<bool> SetLaterAsync(int me, int partner, Guid id, int version, bool later, CancellationToken ct) =>
        await Received(me, partner).Where(n => n.Id == id && n.Seen && n.Version == version)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReplyLater, later)
                .SetProperty(n => n.Version, n => n.Version + 1), ct) == 1;

    // 寄出才算回复，定时信封存和撤回都要保留原标记。与寄信在同一事务内执行。
    public Task ClearLaterAsync(int me, int partner, Guid original, CancellationToken ct) =>
        Received(me, partner).Where(n => n.Id == original && n.Seen)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReplyLater, false)
                .SetProperty(n => n.Version, n => n.Version + 1), ct);

    public void Notify(int recipient) =>
        queue.Enqueue(NotificationRequest.ToUser(NotificationTopic.MissYou, recipient,
            new PushMessage("你收到一封信", "回到小窝，慢慢读。", "/letters", "letters")));

    public async Task DeliverDueAsync(CancellationToken ct) {
        var due = await db.LoveNotes.AsNoTracking().Where(n => n.SentAt == null && n.AutoSend && n.OpenOn <= clock.Today)
            .Select(n => new { n.Id, n.SenderId, n.RecipientId, n.Version, n.ReplyTo }).ToListAsync(ct);
        foreach (var note in due) {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            if (await PartnerAsync(note.SenderId, ct) != note.RecipientId) continue;
            var sent = SiteClock.UtcNow;
            // 编辑、撤回和自动投递只能有一方赢得这次更新。
            var changed = await Sealed(note.SenderId).Where(n => n.Id == note.Id && n.Version == note.Version)
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.SentAt, sent)
                    .SetProperty(n => n.Version, note.Version + 1), ct);
            if (changed != 1) continue;
            if (note.ReplyTo is Guid original) await ClearLaterAsync(note.SenderId, note.RecipientId, original, ct);
            await tx.CommitAsync(ct);
            Notify(note.RecipientId);
        }
    }
}

internal sealed class LetterScheduler(IServiceScopeFactory scopes, ILogger<LetterScheduler> log) : BackgroundService {
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do {
            try {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<Mailbox>().DeliverDueAsync(stoppingToken);
            } catch (Exception ex) when (ex is not OperationCanceledException) {
                log.LogError(ex, "检查信箱时出错，下次继续");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
