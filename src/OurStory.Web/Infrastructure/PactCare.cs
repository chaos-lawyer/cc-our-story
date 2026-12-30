// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Core.Models;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Services.Notifications;

namespace OurStory.Web.Infrastructure;

public sealed record PactCareChange(string Message, bool Saved = false);
public sealed record PactCareForm(PactRevision Revision, int ReminderVersion, int GiftVersion) {
    public bool CanOffer => Revision.Category == "fun" && !string.IsNullOrWhiteSpace(Revision.Treat);
}

public sealed record PactCareRow(int Id, int Version, int PactId, bool Mine, bool IsGift, bool Accepted,
    Guid? LetterId, string Title, string Treat, string? Letter) {
    public bool NeedsMe => Mine == Accepted;
}

/// <summary>公约提醒使用双方的信箱。补偿券只在两人的仓库里展示，不上架、不记账。</summary>
public sealed class PactCare(OurStoryDbContext db, CouplePacts pacts, Mailbox box, SiteClock clock,
    INotificationQueue queue) {
    public const string LetterLead = "来自恋爱公约的纸条";
    private static readonly PactCareChange Changed = new("这里已经有了变化，请回到公约确认最新内容。");

    // 只认当前两个人签过的最新生效版。暂停、换人、归档之后的旧表单不能接着操作。
    private IQueryable<PactGesture> Open(int me) =>
        from g in db.PactGestures
        join p in pacts.Active(me) on g.PactId equals p.Id
        where g.Open && g.RelationshipId == p.RelationshipId &&
            ((g.ActorId == p.BoyId && g.PartnerId == p.GirlId) || (g.ActorId == p.GirlId && g.PartnerId == p.BoyId)) &&
            p.Revisions.Where(r => r.CoSignedAt != null).OrderByDescending(r => r.Number).Select(r => r.Id).First() == g.RevisionId
        select g;

    public Task<int> PendingAsync(int me, CancellationToken ct) =>
        Open(me).CountAsync(g => g.Accepted ? g.ActorId == me : g.PartnerId == me, ct);

    public async Task<PactCareForm?> FormAsync(int me, int id, CancellationToken ct) {
        var revision = await pacts.ActiveAsync(me, id, 0, ct);
        if (revision == null) return null;
        var slots = await db.PactGestures.AsNoTracking().Where(g => g.RevisionId == revision.Id && g.ActorId == me)
            .ToDictionaryAsync(g => g.IsGift, g => g.Version, ct);
        return new(revision, slots.GetValueOrDefault(false), slots.GetValueOrDefault(true));
    }

    public Task<List<PactCareRow>> RowsAsync(int me, CancellationToken ct, int? pactId = null, bool? gifts = null) {
        var query = Open(me).AsNoTracking();
        if (pactId.HasValue) query = query.Where(g => g.PactId == pactId);
        if (gifts.HasValue) query = query.Where(g => g.IsGift == gifts);
        return (from g in query
                join r in db.PactRevisions on g.RevisionId equals r.Id
                orderby (g.Accepted ? g.ActorId == me : g.PartnerId == me) descending, g.Id descending
                select new PactCareRow(g.Id, g.Version, g.PactId, me == g.ActorId, g.IsGift, g.Accepted,
                    g.LetterId, r.Title, r.Treat, db.LoveNotes.Where(n => n.Id == g.LetterId &&
                        n.SenderId == g.ActorId && n.RecipientId == g.PartnerId && n.SentAt != null && (g.ActorId == me || n.Seen))
                        .Select(n => n.Body).FirstOrDefault())).ToListAsync(ct);
    }

    public async Task<PactCareChange> StartAsync(int me, int pactId, int revisionId, int version,
        bool gift, string? message, CancellationToken ct) {
        if (revisionId < 1) return Changed;
        var text = message?.Trim();
        if (text?.Length > 500) return new("留给对方的话最多写 500 字。");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var revision = await pacts.ActiveAsync(me, pactId, revisionId, ct);
        if (revision == null || gift && (revision.Category != "fun" || string.IsNullOrWhiteSpace(revision.Treat))) return Changed;
        var partner = revision.ProposerId == me ? revision.PartnerId : revision.ProposerId;
        var slot = await db.PactGestures.SingleOrDefaultAsync(g => g.RevisionId == revisionId &&
            g.ActorId == me && g.IsGift == gift, ct);
        if (slot?.Open == true || version != (slot?.Version ?? 0)) return Changed;
        if (slot == null) {
            slot = new PactGesture {
                PactId = pactId, RevisionId = revisionId, IsGift = gift, ActorId = me, PartnerId = partner,
                RelationshipId = await db.LovePacts.Where(p => p.Id == pactId).Select(p => p.RelationshipId).SingleAsync(ct)
            };
            db.Add(slot);
        }
        slot.Open = true;
        slot.Version++;
        if (!gift) {
            var body = $"{LetterLead}\n还记得我们一起答应的「{revision.Title}」吗？\n" +
                (string.IsNullOrEmpty(text) ? "我想和你聊聊。等你准备好了，我们再说。" : text);
            slot.LetterId = Send(me, partner, body);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (gift) NotifyGift(partner);
        else box.Notify(partner);
        return new(gift ? "心意送到了。对方可以接受，也可以免除。" : "已把你的话放进两个人的信箱。", true);
    }

    public async Task<PactCareChange> RespondAsync(int me, int id, int version, string action,
        string? message, CancellationToken ct) {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var slot = await Open(me).AsTracking().SingleOrDefaultAsync(g => g.Id == id && g.Version == version, ct);
        if (slot == null) return Changed;
        var mine = slot.ActorId == me;
        string status;
        if (slot.IsGift) {
            switch (action) {
                case "accept" when !mine && !slot.Accepted:
                    slot.Accepted = true;
                    status = "收下啦。实现以后再点「我们做到了」。";
                    break;
                case "waive" when !mine:
                    status = "这份心意已免除。";
                    break;
                case "withdraw" when mine:
                    status = "这份心意已收回。";
                    break;
                case "finish" when slot.Accepted:
                    status = "我们做到了。谢谢彼此的用心。";
                    break;
                default: return Changed;
            }
        } else {
            if (mine || slot.LetterId == null) return Changed;
            var original = await db.LoveNotes.SingleOrDefaultAsync(n => n.Id == slot.LetterId &&
                n.SenderId == slot.ActorId && n.RecipientId == me && n.SentAt != null && n.Seen, ct);
            if (original == null) return Changed;
            if (action != "dismiss") {
                var reply = action switch {
                    "hug" => "抱抱你",
                    "sorry" => "对不起",
                    "talk" => "我们聊聊",
                    "rest" => "我需要冷静一下",
                    "write" => message?.Trim(),
                    _ => null
                };
                if (reply is not { Length: > 0 and <= 500 }) return new("请选一句回应，或写下 1 到 500 字的回信。");
                Send(me, slot.ActorId, LetterLead + "\n" + reply, original.Id);
                original.ReplyLater = false;
                original.Version++;
                status = "回应已经寄出。";
            } else status = "已经收好，想说的时候再写信。";
        }
        if (action != "accept") {
            slot.Open = false;
            slot.LetterId = null;
            slot.Accepted = false;
        }
        slot.Version++;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (slot.IsGift) NotifyGift(mine ? slot.PartnerId : slot.ActorId);
        else if (action != "dismiss") box.Notify(slot.ActorId);
        return new(status, true);
    }

    private Guid Send(int sender, int recipient, string body, Guid? replyTo = null) {
        var note = new LoveNote {
            Id = Guid.NewGuid(), SenderId = sender, RecipientId = recipient,
            Body = body, ReplyTo = replyTo, SentAt = SiteClock.UtcNow, OpenOn = clock.Today, Version = 1
        };
        db.Add(note);
        return note.Id;
    }

    private void NotifyGift(int recipient) =>
        queue.Enqueue(NotificationRequest.ToUser(NotificationTopic.Shop, recipient,
            new PushMessage("小窝有新消息", "回家看看吧。", "/shop/warehouse", "shop")));
}
