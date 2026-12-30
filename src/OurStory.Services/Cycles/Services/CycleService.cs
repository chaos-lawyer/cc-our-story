// Copyright (c) 2026 Keeleycenc.
// Licensed under the MIT License.

using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Core.Models;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Services.Notifications;
using OurStory.Services.Settings;

namespace OurStory.Services.Cycles;

internal sealed partial class CycleService(
    OurStoryDbContext db,
    SiteClock clock,
    ISettingsService settings,
    ICycleAnalysisService analysis,
    ICycleInsightService insight,
    CycleAnalysisOptions options,
    CycleWriteCoordinator writes,
    INotificationQueue notifications) : ICycleService {
    /// <summary>
    /// 获取花信如期通知的目标页面路径
    /// </summary>
    private const string CyclePage = "/cycles";

    /// <summary>
    /// 获取所有已定义的不适标记，用于校验非页面来源请求中的组合值
    /// </summary>
    private static readonly CycleSymptom KnownSymptoms =
        CycleLabels.AllSymptoms.Aggregate(CycleSymptom.None, (all, item) => all | item);

    public async Task<CycleDashboard> GetDashboardAsync(
        int userId,
        int page,
        int pageSize,
        int year,
        int month,
        CancellationToken cancellationToken = default) {
        var relationshipId = await RequireRelationshipAsync(userId, cancellationToken);
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 50);
        var selectedMonth = SafeMonth(year, month, clock.Today);

        var records = await RecordsAsync(relationshipId, userId, cancellationToken);
        var total = records.Count;
        var pageRecords = records
            .OrderByDescending(item => item.StartDate)
            .ThenByDescending(item => item.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToArray();

        var projection = await ProjectAsync(
            relationshipId,
            userId,
            records,
            Span(selectedMonth, records),
            cancellationToken);

        var site = await settings.GetAsync(cancellationToken);
        return new CycleDashboard(
            projection.Current(),
            projection.Statistics,
            projection.Calendar(selectedMonth),
            new PagedList<CycleRecordItem>(
                [.. pageRecords.Select(projection.Item)],
                page,
                pageSize,
                total),
            await ShowHomeAsync(relationshipId, userId, cancellationToken),
            await RequestsAsync(relationshipId, userId, cancellationToken),
            $"{site.RoleName(UserRole.Boy)}和{site.RoleName(UserRole.Girl)}",
            site.RoleName(UserRole.Girl));
    }

    public async Task<CycleCalendarMonth> GetCalendarAsync(
        int userId,
        int year,
        int month,
        CancellationToken cancellationToken = default) {
        var relationshipId = await RequireRelationshipAsync(userId, cancellationToken);
        var selectedMonth = SafeMonth(year, month, clock.Today);
        var records = await RecordsAsync(relationshipId, userId, cancellationToken);
        var projection = await ProjectAsync(relationshipId, userId, records, Span(selectedMonth, records), cancellationToken);
        return projection.Calendar(selectedMonth);
    }

    public async Task<IReadOnlyList<CycleCalendarMark>> GetCalendarMarksAsync(int userId, DateOnly first, DateOnly last,
        CancellationToken cancellationToken = default) {
        if (first > last || last.Year < 1900 || first.Year > 2200 || last.DayNumber - first.DayNumber > 92 ||
            await FindRelationshipAsync(userId, cancellationToken) is not int relationshipId) return [];

        // 一次取完整区间，沿用花信页的可见范围，不加载备注、亲密细节或照顾请求正文。
        var records = await VisibleRecords(relationshipId, userId)
            .OrderBy(row => row.StartDate).ThenBy(row => row.Id)
            .Select(row => new { row.StartDate, row.EndDate, row.Visibility }).ToListAsync(cancellationToken);
        var logs = await VisibleLogs(relationshipId, userId, first, last)
            .Select(row => new { row.Date, row.Visibility }).ToListAsync(cancellationToken);
        if (records.Count == 0 && logs.Count == 0) return [];

        var today = clock.Today;
        var marks = new List<CycleCalendarMark>();
        var byDate = logs.ToLookup(row => row.Date, row => row.Visibility);
        for (var date = first; date <= last; date = date.AddDays(1)) {
            if (date.Year is < 1900 or > 2200) continue;
            var period = records.Find(row => row.StartDate <= date && date <= (row.EndDate ?? today));
            var entries = byDate[date];
            if (period != null) {
                var kind = period.StartDate == date ? CycleMarkKind.Start :
                    period.EndDate == date ? CycleMarkKind.End : CycleMarkKind.Record;
                marks.Add(new(date, kind, period.Visibility != CycleVisibility.Shared));
            } else if (entries.Any(v => v != CycleVisibility.RequestOnly)) {
                marks.Add(new(date, CycleMarkKind.Record, !entries.Contains(CycleVisibility.Shared)));
            }
            // 只分享照顾时，日期标记仅出现在记录者自己的日历里。
            if (entries.Contains(CycleVisibility.RequestOnly)) marks.Add(new(date, CycleMarkKind.Care, true));
        }

        if (last < today || records.Count == 0) return marks;
        DateOnly? Predict(bool sharedOnly) => analysis.Analyze(records
            .Where(row => !sharedOnly || row.Visibility == CycleVisibility.Shared)
            .Select(row => new CycleFact(row.StartDate, row.EndDate)).ToArray(), today).NextPrediction?.ExpectedStart;
        if (Predict(false) is { } expected && expected >= today && expected >= first && expected <= last &&
            expected.Year is >= 1900 and <= 2200 &&
            !records.Any(row => row.StartDate <= expected && expected <= (row.EndDate ?? today))) {
            var onlyMine = records.Any(row => row.Visibility != CycleVisibility.Shared) && Predict(true) != expected;
            marks.Add(new(expected, CycleMarkKind.Prediction, onlyMine));
        }
        return marks;
    }

    public async Task<string> GetHomeStatusAsync(int userId, CancellationToken cancellationToken = default) {
        var relationshipId = await FindRelationshipAsync(userId, cancellationToken);
        if (relationshipId is null) {
            return "仅双方可查看";
        }

        if (!await ShowHomeAsync(relationshipId.Value, userId, cancellationToken)) {
            return "点击查看";
        }
        var facts = await FactsAsync(relationshipId.Value, userId, cancellationToken);
        if (facts.Count == 0) {
            return "记下第一封花信";
        }

        // 首页只在本人主动开启后显示当期进度，预测留在花信页。
        var active = facts.FirstOrDefault(item => item.EndDate is null);
        return active == null ? "查看花信记录" : $"本次经期第 {Math.Max(1, clock.Today.DayNumber - active.StartDate.DayNumber + 1)} 天";
    }

    public async Task<CycleWriteResult> StartAsync(
        int userId,
        string requestKey,
        bool confirmSuspicious,
        CancellationToken cancellationToken = default) =>
        await CreateAsync(
            userId,
            new CycleRecordSubmission(clock.Today, null, string.Empty, requestKey, confirmSuspicious),
            cancellationToken);

    public async Task<CycleWriteResult> EndAsync(int userId, int? id = null, int? revision = null, CancellationToken cancellationToken = default) {
        var relationshipId = await FindRelationshipAsync(userId, cancellationToken);
        if (relationshipId is null) {
            return Forbidden();
        }

        await using var lease = await writes.EnterAsync(relationshipId.Value, cancellationToken);
        var active = await VisibleRecords(relationshipId.Value, userId)
            .Where(item => item.EndDate == null && (id == null || item.Id == id))
            .OrderByDescending(item => item.CreatedByUserId == userId)
            .FirstOrDefaultAsync(cancellationToken);
        if (active is not null && revision.HasValue && active.Revision != revision) {
            return Changed();
        }
        if (active is null) {
            return Conflict("当前没有正在进行的记录。");
        }

        if (clock.Today < active.StartDate) {
            return Invalid("结束日期不能早于开始日期。");
        }

        active.EndDate = clock.Today;
        Touch(active, userId);
        _ = await db.SaveChangesAsync(cancellationToken);

        if (active.Visibility == CycleVisibility.Shared) {
            Notify(userId);
        }
        return new(CycleWriteStatus.Saved, "本次花信已完整记录。", active.Id);
    }

    public async Task<CycleWriteResult> CreateAsync(
        int userId,
        CycleRecordSubmission submission,
        CancellationToken cancellationToken = default) {
        ArgumentNullException.ThrowIfNull(submission);
        var relationshipId = await FindRelationshipAsync(userId, cancellationToken);
        if (relationshipId is null) {
            return Forbidden();
        }

        await using var lease = await writes.EnterAsync(relationshipId.Value, cancellationToken);
        if (!ValidRequestKey(submission.RequestKey)) {
            return Invalid("请求已失效，请刷新页面后重试。");
        }

        if (submission.Visibility is not (CycleVisibility.Private or CycleVisibility.Shared)) {
            return Invalid("请选择这段日期的可见范围。");
        }
        if (Validate(submission.StartDate, submission.EndDate, submission.Note, options.MaximumNoteLength) is { } invalid) {
            return invalid;
        }

        CycleRecord record;
        if (submission.EditId != 0) {
            var existing = await db.CycleRecords.SingleOrDefaultAsync(item => item.Id == submission.EditId
                && item.RelationshipId == relationshipId && item.CreatedByUserId == userId, cancellationToken);
            if (existing is null) {
                return Forbidden();
            }
            if (existing.Revision != submission.Revision) {
                return Changed();
            }
            record = existing;
        } else {
            if (await WasProcessedAsync(relationshipId.Value, submission.RequestKey, cancellationToken)) {
                return new(CycleWriteStatus.AlreadyProcessed, "本次登记已保存，无需重复提交。");
            }
            record = new CycleRecord {
                RelationshipId = relationshipId.Value,
                CreatedByUserId = userId,
                RequestKey = submission.RequestKey,
                CreatedAt = SiteClock.UtcNow
            };
        }

        var unchangedDates = submission.EditId != 0 && submission.StartDate == record.StartDate
            && submission.EndDate == record.EndDate;
        var facts = await FactsAsync(relationshipId.Value, userId, cancellationToken, submission.EditId);
        if (!unchangedDates && facts.Any(row => row.EndDate == null)
            && (submission.EditId == 0 || submission.EndDate == null)) {
            return Conflict("已有一条正在进行的记录，请先登记结束日期。");
        }
        if (!unchangedDates && !submission.ConfirmSuspicious
            && Doubt(facts, submission.StartDate, submission.EndDate) is { } warning) {
            return new(CycleWriteStatus.RequiresConfirmation, warning);
        }

        if (submission.EditId == 0) {
            db.CycleRecords.Add(record);
        } else if (record.Visibility == CycleVisibility.Shared) {
            await ClearSummariesAsync(relationshipId.Value, cancellationToken);
        }
        record.StartDate = submission.StartDate;
        record.EndDate = submission.EndDate;
        record.Note = Normalize(submission.Note, options.MaximumNoteLength);
        record.Visibility = submission.Visibility;
        Touch(record, userId);

        try {
            await db.SaveChangesAsync(cancellationToken);
        } catch (DbUpdateException) {
            db.Entry(record).State = EntityState.Detached;
            return Changed();
        }
        if (record.Visibility == CycleVisibility.Shared) {
            Notify(userId);
        }
        return new(CycleWriteStatus.Saved,
            record.Visibility == CycleVisibility.Private ? "日期和备注已保存，仅自己可见。" : "日期和备注已保存，两人可见。",
            record.Id);
    }

    public async Task<CycleWriteResult> SaveDayAsync(
        int userId,
        CycleDaySubmission submission,
        CancellationToken cancellationToken = default) {
        ArgumentNullException.ThrowIfNull(submission);
        var relationshipId = await FindRelationshipAsync(userId, cancellationToken);
        if (relationshipId is null) {
            return Forbidden();
        }

        if (submission.Date.Year < 1900 || !Enum.IsDefined(submission.Visibility)) {
            return Invalid("请检查补充日期和可见范围。");
        }
        var care = Normalize(submission.CareRequest, 121);
        if (care.Length > 120 || (submission.Visibility == CycleVisibility.RequestOnly && care.Length == 0)) {
            return Invalid("请用 1 至 120 个字告诉对方你需要怎样的照顾。");
        }
        if (submission.Date > clock.Today) {
            return Invalid("不能补充未来日期的记录。");
        }

        // 这些字段将直接持久化，因此需要校验非页面来源请求中的枚举值与标记组合。
        if (!Enum.IsDefined(submission.Flow)
            || !Enum.IsDefined(submission.Mood)
            || (submission.Symptoms & ~KnownSymptoms) != CycleSymptom.None) {
            return Invalid("提交的内容不在可选范围内，请刷新页面后重试。");
        }

        // 额外保留一个字符，以准确区分达到长度上限与超过长度上限的输入。
        var note = Normalize(submission.Note, options.MaximumDayNoteLength + 1);
        if (note.Length > options.MaximumDayNoteLength) {
            return Invalid($"这一天的补充说明不能超过 {options.MaximumDayNoteLength} 个字。");
        }

        await using var lease = await writes.EnterAsync(relationshipId.Value, cancellationToken);
        var now = SiteClock.UtcNow;
        var protection = submission.IsIntimate && Enum.IsDefined(submission.IntimacyProtection)
            ? submission.IntimacyProtection
            : CycleIntimacyProtection.Unset;
        var outcome = submission.IsIntimate && Enum.IsDefined(submission.IntimacyOutcome)
            ? submission.IntimacyOutcome
            : CycleIntimacyOutcome.Unset;
        var intimacyCount = submission.IsIntimate
            ? Math.Clamp(submission.IntimacyCount, 1, 20)
            : 0;
        if (submission.Flow == CycleFlow.Unset && submission.Mood == CycleMood.Unset
            && submission.Pain <= 0 && submission.Symptoms == CycleSymptom.None && !submission.IsIntimate
            && note.Length == 0 && care.Length == 0) {
            return Invalid("至少填写一项状态");
        }

        CycleDailyLog log;
        if (submission.EditId == 0) {
            log = new CycleDailyLog {
                RelationshipId = relationshipId.Value,
                CreatedByUserId = userId,
                CreatedAt = now
            };
            db.CycleDailyLogs.Add(log);
        } else {
            var existing = await db.CycleDailyLogs.SingleOrDefaultAsync(item => item.Id == submission.EditId
                && item.RelationshipId == relationshipId && item.CreatedByUserId == userId, cancellationToken);
            if (existing is null) {
                return Forbidden();
            }
            if (existing.Revision != submission.Revision) {
                return Changed();
            }
            if (existing.Visibility == CycleVisibility.Shared) {
                await ClearSummariesAsync(relationshipId.Value, cancellationToken);
            }
            log = existing;
        }

        if (log.CareRequest != care || submission.Visibility == CycleVisibility.Private) {
            log.CareReply = "";
        }
        log.Visibility = submission.Visibility;
        log.CareRequest = care;
        log.Date = submission.Date;
        log.Flow = submission.Flow;
        log.Mood = submission.Mood;
        log.Pain = Math.Clamp(submission.Pain, 0, 3);
        log.Symptoms = submission.Symptoms;
        log.IsIntimate = submission.IsIntimate;
        log.IntimacyCount = intimacyCount;
        log.IntimacyProtection = protection;
        log.IntimacyOutcome = outcome;
        log.Note = note;
        log.UpdatedByUserId = userId;
        log.UpdatedAt = now;
        log.Revision++;
        try {
            await db.SaveChangesAsync(cancellationToken);
        } catch (DbUpdateException) {
            return Conflict("这条补充暂时没有保存成功，请刷新后重试。");
        }

        if (log.Visibility != CycleVisibility.Private) {
            Notify(userId);
        }
        return new CycleWriteResult(CycleWriteStatus.Saved, log.Visibility switch {
            CycleVisibility.Private => "补充已保存，仅自己可见。",
            CycleVisibility.RequestOnly => "已把照顾请求送给对方，其余仅自己可见。",
            _ => "补充已保存，两人可见。"
        }, log.Id);
    }

    public async Task<IReadOnlyList<CycleReminder>> GetDueRemindersAsync(
        int userId,
        CancellationToken cancellationToken = default) {
        var relationshipId = await FindRelationshipAsync(userId, cancellationToken);
        if (relationshipId is null) {
            return [];
        }

        var facts = await FactsAsync(relationshipId.Value, null, cancellationToken);
        return facts.Count == 0 ? [] : Due(facts, clock.Today);
    }

    public async Task<int> RefreshSummariesAsync(int limit, CancellationToken cancellationToken = default) {
        if (!insight.UsesModel || limit <= 0) {
            return 0;
        }

        var relationshipIds = await db.CycleRecords
            .Where(item => item.Visibility == CycleVisibility.Shared && item.EndDate != null)
            .Select(item => item.RelationshipId)
            .Distinct()
            .ToListAsync(cancellationToken);
        var written = 0;

        foreach (var relationshipId in relationshipIds) {
            if (written >= limit) {
                break;
            }

            written += await RefreshOneAsync(relationshipId, limit - written, cancellationToken);
        }

        return written;
    }

    #region 私有方法

    private async Task<int> RefreshOneAsync(int relationshipId, int limit, CancellationToken cancellationToken) {
        if (await ApprovedScopeAsync(relationshipId, cancellationToken) is not { } scope) {
            return 0;
        }

        var records = await RecordsAsync(relationshipId, null, cancellationToken);
        var projection = await ProjectAsync(relationshipId, null, records, Span(clock.Today, records), cancellationToken);
        var written = 0;
        foreach (var record in records.Where(item => item.EndDate != null).OrderByDescending(item => item.StartDate)) {
            if (written >= limit) {
                break;
            }
            var context = projection.Context(record);
            var stamp = CycleNarrative.Stamp(context, scope);
            if (record.SummarySource == CycleSummarySource.Model && record.Summary.Length > 0 && record.SummaryStamp == stamp) {
                continue;
            }

            // 在发起请求和写回结果前，分别检查双方同意与完整共享上下文。等待外部服务时允许撤回。
            Task<CycleSummaryText> pending;
            await using (await writes.EnterAsync(relationshipId, cancellationToken)) {
                if (!await StillApprovedAsync(relationshipId, record.Id, scope, stamp, cancellationToken)) {
                    break;
                }
                pending = insight.WriteAsync(context, scope, cancellationToken);
            }
            var summary = await pending;
            if (!summary.FromModel) {
                continue;
            }

            await using var lease = await writes.EnterAsync(relationshipId, cancellationToken);
            if (!await StillApprovedAsync(relationshipId, record.Id, scope, stamp, cancellationToken)) {
                break;
            }
            var tracked = await db.CycleRecords.SingleAsync(item => item.Id == record.Id, cancellationToken);
            tracked.Summary = summary.Text;
            tracked.SummarySource = CycleSummarySource.Model;
            tracked.SummaryStamp = stamp;
            tracked.SummaryUpdatedAt = summary.UpdatedAt;
            await db.SaveChangesAsync(cancellationToken);
            written++;
        }
        return written;
    }

    private async Task<bool> StillApprovedAsync(int relationshipId, int recordId, string scope, string stamp, CancellationToken token) {
        if (await ApprovedScopeAsync(relationshipId, token) != scope) {
            return false;
        }
        var records = await RecordsAsync(relationshipId, null, token);
        var record = records.Find(item => item.Id == recordId && item.EndDate != null);
        if (record is null) {
            return false;
        }
        var projection = await ProjectAsync(relationshipId, null, records, Span(clock.Today, records), token);
        return CycleNarrative.Stamp(projection.Context(record), scope) == stamp;
    }

    private List<CycleReminder> Due(IReadOnlyList<CycleFact> facts, DateOnly today) {
        var due = new List<CycleReminder>();

        if (facts.FirstOrDefault(item => item.EndDate is null) is { } active) {
            var days = today.DayNumber - active.StartDate.DayNumber + 1;
            if (days > options.LongPeriodDays && days <= options.MaximumPeriodDays) {
                due.Add(new CycleReminder(
                    CycleReminderKind.ActiveTooLong,
                    "请确认本次花信是否结束",
                    $"本次花信已记录至第 {days} 天。如已结束，请补充结束日期。",
                    $"cycle-active-{active.StartDate:yyyy-MM-dd}"));
            }

            // 当前经期尚未结束时，不生成下一周期的预测提醒。
            return due;
        }

        if (analysis.Analyze(facts, today).NextPrediction is not { } prediction) {
            return due;
        }

        var until = prediction.WindowStart.DayNumber - today.DayNumber;
        if (until == options.ReminderLeadDays) {
            due.Add(new CycleReminder(
                CycleReminderKind.PredictionNear,
                "花信预测窗口临近",
                $"预计花信将在 {prediction.ExpectedStart:M 月 d 日}前后到来，并于 {until} 天后进入预测窗口。",
                $"cycle-predict-{prediction.WindowStart:yyyy-MM-dd}"));
        } else if (until == 0) {
            due.Add(new CycleReminder(
                CycleReminderKind.PredictionStart,
                "花信预测窗口今日开始",
                $"预计花信将在 {prediction.ExpectedStart:M 月 d 日}前后到来。如已开始，请及时登记。",
                $"cycle-window-{prediction.WindowStart:yyyy-MM-dd}"));
        }

        return due;
    }

    private async Task<CycleProjection> ProjectAsync(
        int relationshipId,
        int? viewer,
        IReadOnlyList<CycleRecord> records,
        (DateOnly From, DateOnly To) span,
        CancellationToken cancellationToken) {
        var logs = await VisibleLogs(relationshipId, viewer, span.From, span.To)
            .Include(item => item.CreatedByUser)
            .Include(item => item.UpdatedByUser)
            .AsNoTracking()
            .ToListAsync(cancellationToken);
        var site = await settings.GetAsync(cancellationToken);
        var scope = viewer.HasValue ? await ApprovedScopeAsync(relationshipId, cancellationToken) : null;
        return new CycleProjection(analysis, options, site, clock, records, logs, viewer, scope);
    }

    private Task<List<CycleRecord>> RecordsAsync(int relationshipId, int? viewer, CancellationToken cancellationToken) =>
        VisibleRecords(relationshipId, viewer)
            .Include(item => item.CreatedByUser)
            .Include(item => item.UpdatedByUser)
            .OrderBy(item => item.StartDate)
            .ThenBy(item => item.Id)
            .AsNoTracking()
            .ToListAsync(cancellationToken);

    // 小结的事实指纹覆盖目标周期之前的历史，因此每日记录需要一次取全，
    // 否则同一条记录在不同页面算出的指纹会不一致，已保存的模型小结将无法命中。
    private (DateOnly From, DateOnly To) Span(DateOnly month, List<CycleRecord> records) {
        var first = new DateOnly(month.Year, month.Month, 1);
        var from = first.AddDays(-(7 + options.MaximumPeriodDays));
        var to = first.AddMonths(1).AddDays(7 + options.MaximumPeriodDays);

        if (records.Count > 0) {
            var earliest = records.Min(item => item.StartDate);
            var latest = records.Max(item => item.EndDate ?? clock.Today);
            from = from < earliest ? from : earliest;
            to = to > latest ? to : latest;
        }

        return (from, to);
    }

    private CycleWriteResult? Validate(DateOnly startDate, DateOnly? endDate, string? note, int noteLimit) {
        if (startDate.Year < 1900) {
            return Invalid("请检查开始日期。");
        }
        if (endDate is { } end) {
            if (startDate > end) {
                return Invalid("结束日期不能早于开始日期。");
            }

            if (end.DayNumber - startDate.DayNumber + 1 > options.MaximumPeriodDays) {
                return Invalid($"单次记录不能超过 {options.MaximumPeriodDays} 天，请检查日期。");
            }
        }

        if ((endDate ?? startDate) > clock.Today) {
            return Invalid("不能登记未来日期。");
        }

        return Normalize(note, noteLimit + 1).Length > noteLimit
            ? Invalid($"备注不能超过 {noteLimit} 个字。")
            : null;
    }

    private string? Doubt(IReadOnlyList<CycleFact> facts, DateOnly startDate, DateOnly? endDate) {
        var end = endDate ?? startDate;
        if (facts.Any(item => Overlaps(startDate, end, item.StartDate, item.EndDate ?? clock.Today))) {
            return "所填日期与已有记录重叠，可能是双方重复登记。";
        }

        return analysis.IsSuspiciousStart(facts, startDate, out var reason) ? reason : null;
    }

    private async Task<int> RequireRelationshipAsync(int userId, CancellationToken cancellationToken) =>
        await FindRelationshipAsync(userId, cancellationToken)
        ?? throw new UnauthorizedAccessException("花信如期仅对当前情侣关系中的双方开放。");

    private async Task<int?> FindRelationshipAsync(int userId, CancellationToken cancellationToken) =>
        await db.Users
            .Where(user => user.Id == userId
                && user.IsActive
                && user.CoupleRelationshipId != null
                && user.CoupleRelationship!.IsActive
                && (user.Role == UserRole.Boy || user.Role == UserRole.Girl))
            .Select(user => user.CoupleRelationshipId)
            .SingleOrDefaultAsync(cancellationToken);

    private async Task<List<CycleFact>> FactsAsync(int relationshipId, int? viewer, CancellationToken cancellationToken, int exceptId = 0) =>
        await VisibleRecords(relationshipId, viewer)
            .Where(item => item.Id != exceptId)
            .OrderBy(item => item.StartDate)
            .Select(item => new CycleFact(item.StartDate, item.EndDate))
            .AsNoTracking()
            .ToListAsync(cancellationToken);

    private Task<bool> WasProcessedAsync(int relationshipId, string requestKey, CancellationToken cancellationToken) =>
        db.CycleRecords.AnyAsync(item => item.RelationshipId == relationshipId && item.RequestKey == requestKey, cancellationToken);

    private static void Touch(CycleRecord record, int userId) {
        record.Revision++;
        record.UpdatedByUserId = userId;
        record.UpdatedAt = SiteClock.UtcNow;
        record.SummaryStamp = string.Empty;
    }

    private static DateOnly SafeMonth(int year, int month, DateOnly fallback) =>
        year is >= 1900 and <= 2200 && month is >= 1 and <= 12
            ? new DateOnly(year, month, 1)
            : new DateOnly(fallback.Year, fallback.Month, 1);

    private static bool Overlaps(DateOnly firstStart, DateOnly firstEnd, DateOnly secondStart, DateOnly secondEnd) =>
        firstStart <= secondEnd && secondStart <= firstEnd;

    private static bool ValidRequestKey(string? requestKey) => Guid.TryParse(requestKey, out _);

    private static string Normalize(string? note, int limit) {
        var trimmed = (note ?? string.Empty).Trim();
        return trimmed.Length <= limit ? trimmed : trimmed[..limit];
    }

    private static CycleWriteResult Forbidden() => new(CycleWriteStatus.Forbidden, "此操作仅对当前情侣关系中的双方开放。");

    private static CycleWriteResult Conflict(string message) => new(CycleWriteStatus.Conflict, message);

    private static CycleWriteResult Invalid(string message) => new(CycleWriteStatus.Invalid, message);

    #endregion
}
