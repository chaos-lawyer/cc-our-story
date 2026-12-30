// Copyright (c) 2026 Keeleycenc.
// Licensed under the MIT License.

using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Core.Models;
using OurStory.Services.Notifications;

namespace OurStory.Services.Cycles;

internal sealed partial class CycleService {
    // 同一条可见性规则用于日历、时间轴、统计、首页及外发。viewer 为 null 时只投影两人共享的事实。
    private IQueryable<CycleRecord> VisibleRecords(int relationshipId, int? viewer) =>
        db.CycleRecords.Where(row => row.RelationshipId == relationshipId
            && (row.CreatedByUserId == viewer || row.Visibility == CycleVisibility.Shared));

    private IQueryable<CycleDailyLog> VisibleLogs(int relationshipId, int? viewer, DateOnly from, DateOnly to) =>
        db.CycleDailyLogs.Where(row => row.RelationshipId == relationshipId && row.Date >= from && row.Date <= to
            && (row.CreatedByUserId == viewer || row.Visibility == CycleVisibility.Shared));

    private Task<List<CycleCare>> RequestsAsync(int relationshipId, int userId, CancellationToken token) =>
        db.CycleDailyLogs.AsNoTracking()
            .Where(row => row.RelationshipId == relationshipId && row.CareRequest != ""
                && (row.Visibility == CycleVisibility.Shared || row.Visibility == CycleVisibility.RequestOnly))
            .OrderByDescending(row => row.Id)
            .Select(row => new CycleCare(row.Id, row.Revision, row.CreatedByUserId == userId, row.CareRequest, row.CareReply))
            .Take(10)
            .ToListAsync(token);

    public async Task<CycleWriteResult> ReplyAsync(int userId, int id, int revision, bool withdraw, string? reply, CancellationToken cancellationToken = default) {
        if (await FindRelationshipAsync(userId, cancellationToken) is not { } relationshipId) {
            return Forbidden();
        }

        await using var lease = await writes.EnterAsync(relationshipId, cancellationToken);
        var row = await db.CycleDailyLogs.SingleOrDefaultAsync(item => item.RelationshipId == relationshipId
            && item.Id == id && item.CreatedByUserId != userId && item.CareRequest != ""
            && (item.Visibility == CycleVisibility.Shared || item.Visibility == CycleVisibility.RequestOnly), cancellationToken);
        if (row is null) {
            return Forbidden();
        }
        if (row.Revision != revision || withdraw != (row.CareReply.Length > 0)) {
            return Changed();
        }

        var text = withdraw ? "" : reply?.Trim();
        if (text is null || text.Length > 120 || !withdraw && text.Length == 0) {
            return Invalid("请写下 1 到 120 字的回应。");
        }

        row.CareReply = text;
        row.Revision++;
        await db.SaveChangesAsync(cancellationToken);
        if (!withdraw) {
            Notify(userId);
        }
        return new(CycleWriteStatus.Saved, withdraw ? "已收回回应。" : "已把回应送给对方。");
    }

    public async Task<CycleWriteResult> WithdrawAsync(int userId, bool day, int id, int revision, CancellationToken cancellationToken = default) {
        if (await FindRelationshipAsync(userId, cancellationToken) is not { } relationshipId) {
            return Forbidden();
        }

        await using var lease = await writes.EnterAsync(relationshipId, cancellationToken);
        CycleVisibility visibility;
        if (day) {
            var log = await db.CycleDailyLogs.SingleOrDefaultAsync(item => item.RelationshipId == relationshipId
                && item.Id == id && item.CreatedByUserId == userId, cancellationToken);
            if (log is null) {
                return Forbidden();
            }
            if (log.Revision != revision) {
                return Changed();
            }
            visibility = log.Visibility;
            db.CycleDailyLogs.Remove(log);
        } else {
            var record = await db.CycleRecords.SingleOrDefaultAsync(item => item.RelationshipId == relationshipId
                && item.Id == id && item.CreatedByUserId == userId, cancellationToken);
            if (record is null) {
                return Forbidden();
            }
            if (record.Revision != revision) {
                return Changed();
            }
            visibility = record.Visibility;
            db.CycleRecords.Remove(record);
        }

        if (visibility == CycleVisibility.Shared) {
            await ClearSummariesAsync(relationshipId, cancellationToken);
        }
        await db.SaveChangesAsync(cancellationToken);
        return new(CycleWriteStatus.Saved, day ? "已撤回这条补充和相关回应。" : "已撤回本次日期和备注。每日补充仍单独保留。");
    }

    private async Task ClearSummariesAsync(int relationshipId, CancellationToken token) {
        // 后续各次小结可能引用这条记录。撤回后连同衍生文本一起清除。
        var cached = await db.CycleRecords.Where(item => item.RelationshipId == relationshipId && item.Summary != "")
            .ToListAsync(token);
        foreach (var item in cached) {
            item.Summary = "";
            item.SummaryStamp = "";
            item.SummaryUpdatedAt = null;
            item.SummarySource = CycleSummarySource.Rule;
        }
    }

    public async Task<CycleWriteResult> SetHomeAsync(int userId, bool show, CancellationToken cancellationToken = default) {
        if (await FindRelationshipAsync(userId, cancellationToken) is not { } relationshipId) {
            return Forbidden();
        }

        await using var lease = await writes.EnterAsync(relationshipId, cancellationToken);
        var preference = await PreferenceAsync(relationshipId, userId, cancellationToken);
        preference.ShowHomeStatus = show;
        await db.SaveChangesAsync(cancellationToken);
        return new(CycleWriteStatus.Saved, show ? "把花信如期固定到首页常用后，就能看到当期状态。" : "已在我的首页收起花信状态。");
    }

    private Task<bool> ShowHomeAsync(int relationshipId, int userId, CancellationToken token) =>
        db.Set<CyclePreference>().AnyAsync(p => p.RelationshipId == relationshipId && p.UserId == userId && p.ShowHomeStatus, token);

    private async Task<CyclePreference> PreferenceAsync(int relationshipId, int userId, CancellationToken token) {
        var preferences = db.Set<CyclePreference>();
        return await preferences.FindAsync([relationshipId, userId], token)
            ?? preferences.Add(new CyclePreference { RelationshipId = relationshipId, UserId = userId }).Entity;
    }

    public async Task<CycleConsent> GetConsentAsync(int userId, CancellationToken cancellationToken = default) {
        var relationshipId = await RequireRelationshipAsync(userId, cancellationToken);
        var scope = insight.ConsentScope;
        var approved = await ApprovedAsync(relationshipId, scope, cancellationToken);
        return new(scope, approved.Contains(userId), approved.Any(id => id != userId));
    }

    public async Task<CycleWriteResult> SetConsentAsync(int userId, string scope, bool granted, CancellationToken cancellationToken = default) {
        if (await FindRelationshipAsync(userId, cancellationToken) is not { } relationshipId) {
            return Forbidden();
        }

        await using var lease = await writes.EnterAsync(relationshipId, cancellationToken);
        if (granted && (!insight.UsesModel || scope != insight.ConsentScope)) {
            return Conflict("请刷新页面，确认已启用的服务和模型。");
        }
        var preference = await PreferenceAsync(relationshipId, userId, cancellationToken);
        preference.ConsentScope = granted ? scope : "";
        if (!granted) {
            await ClearSummariesAsync(relationshipId, cancellationToken);
        }
        await db.SaveChangesAsync(cancellationToken);
        return new(CycleWriteStatus.Saved, granted ? "已记录你的同意。两人都确认后才会发送共享资料。" : "已暂停外发并移除模型小结。");
    }

    private Task<List<int>> ApprovedAsync(int relationshipId, string scope, CancellationToken token) => (
        from user in db.Users
        join pref in db.Set<CyclePreference>() on user.Id equals pref.UserId
        where pref.RelationshipId == relationshipId && pref.ConsentScope == scope && pref.ConsentScope != ""
            && user.CoupleRelationshipId == relationshipId && user.CoupleRelationship!.IsActive && user.IsActive
            && (user.Role == UserRole.Boy || user.Role == UserRole.Girl)
        select user.Id).ToListAsync(token);

    private async Task<string?> ApprovedScopeAsync(int relationshipId, CancellationToken token) {
        var scope = insight.ConsentScope;
        return insight.UsesModel && (await ApprovedAsync(relationshipId, scope, token)).Count == 2 ? scope : null;
    }

    private void Notify(int userId) => notifications.Enqueue(NotificationRequest.ToPartner(
        NotificationTopic.Cycle,
        userId,
        new PushMessage("小窝有新消息", "打开小窝查看。", CyclePage, "private-update")));

    private static CycleWriteResult Changed() => Conflict("这条记录刚刚有变化，请刷新后再操作。");
}
