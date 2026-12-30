// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Core.Models;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Services.Notifications;
using OurStory.Services.Settings;

namespace OurStory.Web.Infrastructure;

/// <summary>锁屏和邮件即使打开了详细预览，也只发送通用邀请。</summary>
public sealed class PactNotices(INotificationQueue queue) {
    public void Sent(PactChange change, string action) {
        if (!change.Saved || change.PartnerId is not int partner) return;
        var url = action == "withdraw" || !change.Id.HasValue ? "/pacts" : $"/pacts/detail?id={change.Id}";
        var body = action switch {
            "propose" or "revise" or "resume" => "有一份新的邀请，想和你一起商量。",
            "sign" => "两个人都签好名字了，回家看看吧。",
            "comment" => "有一句新留言，等你慢慢读。",
            _ => "你们商量的事有了新进展。"
        };
        _ = queue.Enqueue(NotificationRequest.ToUser(NotificationTopic.MissYou, partner,
            new PushMessage("小窝有新消息", body, url, "pact")));
    }

    public void Review(int partner, bool anniversary) {
        _ = queue.Enqueue(NotificationRequest.ToUser(anniversary ? NotificationTopic.Anniversary : NotificationTopic.MissYou,
            partner, new PushMessage("回到小窝", anniversary ? "今天，和对方一起翻翻过去的约定吧。" : "有人写下了今年的心里话。",
                "/pacts/review", "pact-review")));
    }
}

public sealed record PactAnniversary(DateOnly Date, string Label);
public sealed record PactYear(int Year, List<PactReflection> Notes, List<PactRevision> Signed, int[] Years);
public sealed record PactThoughts(string Kept, string Easier, string Wish);

public sealed class PactReviews(OurStoryDbContext db, CouplePacts pacts, SiteClock clock,
    ISettingsService settings, PactNotices notices) {
    private IQueryable<PactRevision> Signed(PactPair pair) => db.LovePacts.AsNoTracking()
        .Where(p => p.RelationshipId == pair.RelationshipId && p.BoyId == pair.BoyId && p.GirlId == pair.GirlId)
        .SelectMany(p => p.Revisions).Where(v => v.CoSignedAt != null);

    private IQueryable<PactReflection> Notes(PactPair pair) => db.PactReflections
        .Where(n => n.RelationshipId == pair.RelationshipId &&
            (n.AuthorId == pair.BoyId && n.PartnerId == pair.GirlId || n.AuthorId == pair.GirlId && n.PartnerId == pair.BoyId));

    public async Task<PactAnniversary?> NextAsync(int me, CancellationToken ct) {
        if (await pacts.PairAsync(me, ct) is not { } pair) return null;
        var first = await Signed(pair).OrderBy(v => v.CoSignedAt).Select(v => v.CoSignedAt).FirstOrDefaultAsync(ct);
        if (!first.HasValue) return null;
        var start = (await settings.GetAsync(ct)).LoveStartedAt;
        return NextDate(DateOnly.FromDateTime(clock.ToLocal(first.Value)), DateOnly.FromDateTime(start), clock.Today);
    }

    public static PactAnniversary NextDate(DateOnly signed, DateOnly together, DateOnly today) {
        // 2 月 29 日在平年按 2 月 28 日算。以原始日期推算，闰年仍回到 29 日。
        DateOnly Next(DateOnly start) {
            var years = Math.Max(1, today.Year - start.Year);
            return start.AddYears(start.AddYears(years) < today ? years + 1 : years);
        }
        var date = Next(signed);
        if (together != default && together < today) {
            var love = Next(together);
            if (love < date) return new(love, "相恋周年");
        }
        return new(date, "首次签署周年");
    }

    public async Task<PactYear?> ReadAsync(int me, int? year, CancellationToken ct) {
        if (await pacts.PairAsync(me, ct) is not { } pair) return null;
        var signed = await Signed(pair).OrderByDescending(r => r.CoSignedAt).ToListAsync(ct);
        if (signed.Count == 0) return null;
        var current = clock.Today.Year;
        var target = year ?? current;
        int Year(PactRevision r) => clock.ToLocal(r.CoSignedAt!.Value).Year;
        var visible = Notes(pair).Where(n => n.AuthorId == me || n.Kept != "" || n.Easier != "" || n.Wish != "");
        var years = signed.Select(Year).Concat(await visible.Select(n => n.Year).ToListAsync(ct))
            .Append(current).Distinct().OrderDescending().ToArray();
        if (!years.Contains(target)) return null;
        var notes = await visible.AsNoTracking().Where(n => n.Year == target).ToListAsync(ct);
        return new(target, notes, signed.Where(v => Year(v) == target).ToList(), years);
    }

    public async Task<bool> SaveAsync(int me, int year, int version, PactThoughts thoughts, bool remove, CancellationToken ct) {
        if (year < 1 || year > clock.Today.Year || !remove && year != clock.Today.Year || version < 0) return false;
        var values = new[] { thoughts.Kept.Trim(), thoughts.Easier.Trim(), thoughts.Wish.Trim() };
        if (!remove && (values.All(string.IsNullOrEmpty) || values.Any(v => v.Length > 500))) return false;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await pacts.PairAsync(me, ct) is not { } pair || !await Signed(pair).AnyAsync(ct)) return false;
        var row = await Notes(pair).SingleOrDefaultAsync(n => n.AuthorId == me && n.Year == year, ct);
        if ((row?.Version ?? 0) != version || (row == null && remove)) return false;
        if (row == null) {
            row = new PactReflection { RelationshipId = pair.RelationshipId, AuthorId = me, PartnerId = pair.Other(me), Year = year };
            db.PactReflections.Add(row);
        }
        // 收回后只留版本号，避免旧表单把已收回的文字再次寄出。
        row.Kept = remove ? "" : values[0];
        row.Easier = remove ? "" : values[1];
        row.Wish = remove ? "" : values[2];
        row.UpdatedAt = SiteClock.UtcNow;
        row.Version++;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (!remove) notices.Review(row.PartnerId, false);
        return true;
    }
}
