// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Core.Time;
using OurStory.Data;

namespace OurStory.Web.Infrastructure;

public sealed record TogetherEvent(DateOnly Date, string Title, string Url, bool Weekend);
public sealed record TogetherHint(int ActiveHabits, int RemainingHabits, string WeekendText, bool WeekendNeedsReply = false,
    DateOnly? NextWeekendInvite = null);
public sealed record TogetherChange(bool Saved, string Message, int? Id = null);
public sealed record HabitDay(int Mine = 0, int Theirs = 0) {
    public int Shared => Math.Min(Mine, Theirs);
}

public sealed record HabitProgress(CoupleHabit Habit, Dictionary<DateOnly, HabitDay> Days, int Completed, int Total, int Streak) {
    public bool Paused => Habit.Pauses.Any(p => p.ResumedOn == null);
    public int DailyLimit => Habit.Period == HabitPeriod.Day ? Habit.Target : 1;
    public string Unit => Habit.Period switch { HabitPeriod.Day => "天", HabitPeriod.Week => "周", _ => "月" };
    public string Period => Habit.Period switch { HabitPeriod.Day => "今天", HabitPeriod.Week => "本周", _ => "本月" };
    public bool CanMark(DateOnly date) => !Paused && date >= Habit.StartedOn &&
        !Habit.Pauses.Any(p => p.From <= date && date < p.ResumedOn);
    public HabitDay At(DateOnly date) => Days.GetValueOrDefault(date) ?? new();
}

/// <summary>以站点日期和有效的两人关系为准。读模型只返回当前成员可见的周末选择。</summary>
public sealed partial class TogetherService(OurStoryDbContext db, SiteClock clock) {
    internal sealed record Pair(int Id, int Boy, int Girl) {
        public int Other(int me) => me == Boy ? Girl : Boy;
    }

    internal async Task<Pair?> PairAsync(int me, CancellationToken ct) {
        var pairs = await (from a in db.Users
            join b in db.Users on a.CoupleRelationshipId equals b.CoupleRelationshipId
            where a.Id == me && a.IsActive && b.IsActive && a.CoupleRelationshipId != null && a.CoupleRelationship!.IsActive &&
                ((a.Role == UserRole.Boy && b.Role == UserRole.Girl) || (a.Role == UserRole.Girl && b.Role == UserRole.Boy))
            select new Pair(a.CoupleRelationshipId!.Value, a.Role == UserRole.Boy ? a.Id : b.Id,
                a.Role == UserRole.Girl ? a.Id : b.Id)).Take(2).ToListAsync(ct);
        return pairs.Count == 1 ? pairs[0] : null;
    }

    private static readonly TogetherChange Unavailable = new(false, "这项记录已更新或无法访问，请重新查看。");

    public async Task<TogetherHint> TodayAsync(int me, CancellationToken ct) {
        var pair = await PairAsync(me, ct);
        if (pair == null) return new(0, 0, "");
        var today = clock.Today;
        var start = Start(today, HabitPeriod.Month);
        var monday = Start(today, HabitPeriod.Week);
        if (monday < start) start = monday;
        var active = await db.CoupleHabits.AsNoTracking()
            .Where(h => h.RelationshipId == pair.Id && !h.Pauses.Any(p => p.ResumedOn == null))
            .Include(h => h.Marks.Where(m => m.Day >= start && m.Day <= today)).ToListAsync(ct);
        var remaining = active.Count(h => {
            var days = GroupDays(h.Marks, me, pair.Other(me));
            return (days.GetValueOrDefault(today)?.Mine ?? 0) < (h.Period == HabitPeriod.Day ? h.Target : 1)
                && days.Where(d => d.Key >= Start(today, h.Period)).Sum(d => d.Value.Shared) < h.Target;
        });
        var saturday = Saturday(today);
        var next = saturday.AddDays(7);
        var weekends = await Rounds(pair).AsNoTracking()
            .Where(r => r.Saturday == saturday || r.Saturday == next).ToListAsync(ct);
        var r = weekends.SingleOrDefault(r => r.Saturday == saturday);
        var invited = weekends.Any(w => w.Saturday == next && w.ShopItemId == null &&
            OwnChoices(w, me) == 0 && OwnChoices(w, pair.Other(me)) != 0);
        var hint = r == null ? "" : r.ShopItemId.HasValue ? "查看周末约会" :
            OwnChoices(r, me) == 0 ? "轮到我选三件事" : Ready(r) ? "看看周末默契" : "等对方选好再揭晓";
        return new(active.Count, remaining, hint, r is { ShopItemId: null } && OwnChoices(r, me) == 0,
            invited ? next : null);
    }

    public async Task<IReadOnlyList<TogetherEvent>> CalendarAsync(int me, DateOnly first, DateOnly last, CancellationToken ct) {
        var pair = await PairAsync(me, ct);
        return pair == null ? [] : await CalendarAsync(pair, me, first, last, ct);
    }

    internal async Task<IReadOnlyList<TogetherEvent>> CalendarAsync(Pair pair, int me, DateOnly first, DateOnly last, CancellationToken ct,
        bool showInvitations = false) {
        if (first > last || me != pair.Boy && me != pair.Girl) return [];
        var marks = await (from h in db.CoupleHabits
            from m in h.Marks
            where h.RelationshipId == pair.Id && m.Day >= first && m.Day <= last &&
                (m.UserId == me || m.UserId == pair.Other(me))
            select new { h.Id, h.Title, m.Day, m.UserId, m.Count }).ToListAsync(ct);
        var events = new List<TogetherEvent>();
        foreach (var g in marks.GroupBy(m => (m.Id, m.Title, m.Day))) {
            var status = g.Count() == 2 ? $"一起完成 {g.Min(m => m.Count)} 次" : g.First().UserId == me ? "我已打卡" : "对方已打卡";
            events.Add(new(g.Key.Day, $"{g.Key.Title} · {status}", $"/habits?day={g.Key.Day:yyyy-MM-dd}#habit-{g.Key.Id}", false));
        }
        // 双人日历另有约会入口时，周末不再重复占位。尚未揭晓的选择始终不读。
        var now = DateTimeOffset.UtcNow;
        var weekends = await Rounds(pair).Where(r => r.Saturday >= first && r.Saturday <= last &&
                !db.ShopItems.Any(i => i.Id == r.ShopItemId && i.Status != ShopItemStatus.Withdrawn &&
                    (i.AgreedDate != null || (showInvitations && i.DateProposal != null &&
                        (i.Status == ShopItemStatus.Redeemed || i.Status == ShopItemStatus.PendingConfirm) &&
                        (i.ExpiresAt == null || i.ExpiresAt > now) && (i.ProposedById == pair.Boy || i.ProposedById == pair.Girl)))))
            .Select(r => r.Saturday).ToListAsync(ct);
        events.AddRange(weekends.Select(d => new TogetherEvent(d, "周末默契", $"/weekend?date={d:yyyy-MM-dd}", true)));
        return events.OrderBy(e => e.Date).ToList();
    }

    public static DateOnly Start(DateOnly date, HabitPeriod period) => period switch {
        HabitPeriod.Week => date.AddDays(-(((int)date.DayOfWeek + 6) % 7)),
        HabitPeriod.Month => new(date.Year, date.Month, 1),
        _ => date
    };

    private static Dictionary<DateOnly, HabitDay> GroupDays(IEnumerable<HabitMark> marks, int me, int partner) =>
        marks.Where(m => m.UserId == me || m.UserId == partner).GroupBy(m => m.Day)
            .ToDictionary(g => g.Key, g => new HabitDay(g.Where(m => m.UserId == me).Sum(m => m.Count),
                g.Where(m => m.UserId == partner).Sum(m => m.Count)));

    public static HabitProgress Progress(CoupleHabit habit, int me, int partner, DateOnly today) {
        var days = GroupDays(habit.Marks, me, partner);
        var periods = days.GroupBy(d => Start(d.Key, habit.Period)).ToDictionary(g => g.Key, g => g.Sum(d => d.Value.Shared));
        var current = Start(today, habit.Period);
        var first = Start(habit.StartedOn, habit.Period);
        var streak = 0;
        // 当期尚未结束时保留上期连续数。完整暂停的周期既不增加也不打断连续数。
        var end = today.AddDays(1);
        for (var p = current; p >= first; p = Start(p.AddDays(-1), habit.Period)) {
            if (periods.GetValueOrDefault(p) >= habit.Target) streak++;
            else if (p != current && !habit.Pauses.Any(b => b.From <= p && (b.ResumedOn == null || b.ResumedOn >= end))) break;
            end = p;
        }
        return new(habit, days, periods.GetValueOrDefault(current), periods.Values.Sum(), streak);
    }

    public async Task<IReadOnlyList<HabitProgress>?> HabitsAsync(int me, CancellationToken ct) {
        var pair = await PairAsync(me, ct);
        if (pair == null) return null;
        var habits = await db.CoupleHabits.AsNoTracking().Where(h => h.RelationshipId == pair.Id)
            .Include(h => h.Pauses).Include(h => h.Marks).AsSplitQuery().OrderBy(h => h.Id).ToListAsync(ct);
        return habits.Select(h => Progress(h, me, pair.Other(me), clock.Today)).OrderBy(h => h.Paused).ToList();
    }

    public async Task<TogetherChange> AddHabitAsync(int me, string? title, HabitPeriod period, int target, DateOnly start, CancellationToken ct) {
        title = title?.Trim();
        if (string.IsNullOrEmpty(title) || title.Length > 60 || title.Any(char.IsControl)) return new(false, "请写下 1 到 60 个字的习惯名称。");
        var limit = period switch { HabitPeriod.Day => 12, HabitPeriod.Week => 7, HabitPeriod.Month => 28, _ => 0 };
        if (target < 1 || target > limit) return new(false, "每日可选 1 到 12 次，每周 1 到 7 天，每月 1 到 28 天。");
        if (start.Year < 1900 || start > clock.Today) return new(false, "开始日期不能晚于今天，最早可选 1900 年。");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var pair = await PairAsync(me, ct);
        if (pair == null) return Unavailable;
        if (await db.CoupleHabits.AnyAsync(h => h.RelationshipId == pair.Id && h.Title == title, ct))
            return new(false, "已经有同名习惯了，暂停的习惯可以继续。");
        var habit = new CoupleHabit { RelationshipId = pair.Id, Title = title, Period = period, Target = target, StartedOn = start };
        db.CoupleHabits.Add(habit);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(true, "已加入两个人的习惯。", habit.Id);
    }

    public async Task<TogetherChange> HabitAsync(int me, int id, int version, DateOnly day, string action, int expected, CancellationToken ct) {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var pair = await PairAsync(me, ct);
        if (pair == null) return Unavailable;
        var habit = await db.CoupleHabits.Include(h => h.Pauses)
            .SingleOrDefaultAsync(h => h.RelationshipId == pair.Id && h.Id == id, ct);
        if (habit == null || version != habit.Version) return Unavailable;
        var today = clock.Today;
        var pause = habit.Pauses.FirstOrDefault(p => p.ResumedOn == null);
        string text;
        if (action == "pause" && pause == null) {
            habit.Pauses.Add(new() { From = today });
            habit.Version++;
            text = "已为两人暂停，原有记录都在。";
        } else if (action == "resume" && pause != null) {
            pause.ResumedOn = today;
            habit.Version++;
            text = "今天起可以继续打卡了。";
        } else if (action is "mark" or "undo") {
            if (pause != null || day < habit.StartedOn || day > today || habit.Pauses.Any(p => p.From <= day && day < p.ResumedOn))
                return new(false, "只能在开始后、未暂停的日期打卡，不能提前打卡。");
            var mark = await db.HabitMarks.SingleOrDefaultAsync(m => m.HabitId == id && m.Day == day && m.UserId == me, ct);
            var count = (mark?.Count ?? 0);
            var next = count + (action == "mark" ? 1 : -1);
            if (expected != count || next < 0 || next > (habit.Period == HabitPeriod.Day ? habit.Target : 1)) return Unavailable;
            if (mark == null) db.HabitMarks.Add(new() { HabitId = id, Day = day, UserId = me, Count = next });
            else if (next == 0) db.HabitMarks.Remove(mark);
            else mark.Count = next;
            text = action == "undo" ? "已撤销我的一次打卡。" : day == today ? "今天的这一次，记下了。" : $"已补记 {day:M 月 d 日}。";
        } else return Unavailable;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(true, text, id);
    }
}
