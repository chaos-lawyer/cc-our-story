// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Models;

namespace OurStory.Web.Infrastructure;

public sealed partial class CoupleDays {
    private async Task AddPersonalAsync(List<CoupleEvent> events, TogetherService.Pair pair, int me,
        DateOnly first, DateOnly last, CancellationToken ct) {
        var from = clock.ToUtc(first.ToDateTime(TimeOnly.MinValue));
        var until = clock.ToUtc(last.AddDays(1).ToDateTime(TimeOnly.MinValue));
        await AddPactsAsync(events, pair, first, last, from, until, ct);
        var partner = pair.Other(me);
        await AddLettersAsync(events, me, partner, first, last, from, until, ct);
        await AddConversationsAsync(events, me, partner, first, last, from, until, ct);
        await AddCyclesAsync(events, me, first, last, ct);
    }

    private async Task AddPactsAsync(List<CoupleEvent> events, TogetherService.Pair pair, DateOnly first,
        DateOnly last, DateTimeOffset from, DateTimeOffset until, CancellationToken ct) {
        // 与公约周年回顾一致。只用双方签过的版本，首次共同签署只过一个周年。
        var signed = db.LovePacts.AsNoTracking().Where(p => p.RelationshipId == pair.Id &&
                p.BoyId == pair.Boy && p.GirlId == pair.Girl)
            .SelectMany(p => p.Revisions).Where(r => r.CoSignedAt != null && r.CoSignedAt < until);
        var earliest = await signed.OrderBy(r => r.CoSignedAt).Select(r => r.CoSignedAt).FirstOrDefaultAsync(ct);
        if (earliest == null) return;
        var start = DateOnly.FromDateTime(clock.ToLocal(earliest.Value));
        for (var year = Math.Max(first.Year, start.Year + 1); year <= last.Year; year++) {
            var date = start.AddYears(year - start.Year);
            if (date >= first && date <= last)
                events.Add(new(date, "公约周年", $"第一次签下恋爱公约 · {year - start.Year} 周年", "/pacts/review") {
                    Group = "important"
                });
        }
        var versions = await signed.Where(r => r.CoSignedAt >= from).OrderBy(r => r.Id)
            .Select(r => new { r.PactId, r.Title, r.Number, r.CoSignedAt }).ToListAsync(ct);
        foreach (var revision in versions) {
            var date = DateOnly.FromDateTime(clock.ToLocal(revision.CoSignedAt!.Value));
            events.Add(new(date, "公约", revision.Title, $"/pacts/detail?id={revision.PactId}") {
                Group = "memory", Detail = revision.Number == 1 ? "一起签下了这条公约" : $"共同签署第 {revision.Number} 版"
            });
        }
    }

    private async Task AddLettersAsync(List<CoupleEvent> events, int me, int partner, DateOnly first, DateOnly last,
        DateTimeOffset from, DateTimeOffset until, CancellationToken ct) {
        // 预约日只属于寄信人。投递后按实际收信时刻显示信封，查询和定位都不会拆信。
        var sealedNotes = await db.LoveNotes.Where(n => n.SenderId == me && n.RecipientId == partner &&
                n.SentAt == null && n.OpenOn >= first && n.OpenOn <= last)
            .OrderBy(n => n.Id).Select(n => new { n.Id, n.OpenOn, n.AutoSend }).ToListAsync(ct);
        foreach (var note in sealedNotes)
            events.Add(new(note.OpenOn, "待寄信", note.AutoSend ? "定时寄出一封信" : "记得亲手寄出这封信",
                $"/letters#sealed-{note.Id}") { Group = "personal", Private = true });
        var received = await db.LoveNotes.Where(n => n.SenderId == partner && n.RecipientId == me &&
                n.SentAt >= from && n.SentAt < until)
            .OrderBy(n => n.SentAt).Select(n => new { n.Id, n.SentAt }).ToListAsync(ct);
        foreach (var note in received) {
            var date = DateOnly.FromDateTime(clock.ToLocal(note.SentAt!.Value));
            events.Add(new(date, "收信", "收到一封信", $"/letters?focus={note.Id}#note-{note.Id}") {
                Group = "trace", Private = true
            });
        }
    }

    private async Task AddConversationsAsync(List<CoupleEvent> events, int me, int partner, DateOnly first,
        DateOnly last, DateTimeOffset from, DateTimeOffset until, CancellationToken ct) {
        // 不调用会抽题的问答首页。只取双方都交卷的题，按较晚那次提交的本地日期记下揭晓。
        var revealed = await db.AffinityDailyQuestions.Where(q => !q.IsDeferred &&
                q.Answers.Any(a => a.UserId == me) && q.Answers.Any(a => a.UserId == partner) &&
                q.Answers.Any(a => a.AnsweredAt >= from) && !q.Answers.Any(a => a.AnsweredAt >= until))
            .OrderBy(q => q.Id).Select(q => new {
                q.Id, q.QuestionId, q.IsInvitation,
                At = q.Answers.OrderByDescending(a => a.AnsweredAt).Select(a => a.AnsweredAt).First(),
                // 足迹的分页使用出题日和编号，可能与揭晓顺序不同。
                Newer = db.AffinityDailyQuestions.Count(other => other.Answers.Count >= 2 &&
                    (string.Compare(other.Day, q.Day) > 0 || other.Day == q.Day && other.Id > q.Id))
            }).ToListAsync(ct);
        foreach (var answer in revealed) {
            var date = DateOnly.FromDateTime(clock.ToLocal(answer.At));
            var page = answer.Newer / PageNumbers.AffinityHistoryPageSize + 1;
            events.Add(new(date, "问答", "两个人的答案揭晓了", $"/affinity?page={page}#affinity-history-{answer.Id}") {
                Group = "trace"
            });
        }

        var today = clock.Today;
        var scheduled = await db.AffinityQuestions.Where(q => q.IsActive && q.IsSealed &&
                q.OpenOn >= first && q.OpenOn <= last &&
                (q.CreatedByUserId == me || q.CreatedByUserId == partner && q.OpenOn <= today))
            .OrderBy(q => q.Id).Select(q => new { q.Id, q.OpenOn }).ToListAsync(ct);
        foreach (var topic in scheduled) {
            var date = topic.OpenOn!.Value;
            if (revealed.Any(r => r.IsInvitation && r.QuestionId == topic.Id &&
                    DateOnly.FromDateTime(clock.ToLocal(r.At)) == date)) continue;
            var upcoming = date > today;
            events.Add(new(date, "话题", upcoming ? "留给这一天的话题" : "这一天开启的话题",
                upcoming ? "/admin/affinity#waiting-questions" : $"/affinity?talk={topic.Id}") {
                Group = upcoming ? "personal" : "trace", Private = upcoming
            });
        }
    }

    private async Task AddCyclesAsync(List<CoupleEvent> events, int me,
        DateOnly first, DateOnly last, CancellationToken ct) {
        if (cycles == null) return;
        foreach (var mark in await cycles.GetCalendarMarksAsync(me, first, last, ct)) {
            var (kind, title) = mark.Kind switch {
                CycleMarkKind.Start => ("花信", "花信开始"),
                CycleMarkKind.End => ("花信", "花信结束"),
                CycleMarkKind.Care => ("照顾", "我写下的照顾请求"),
                CycleMarkKind.Prediction => ("花信预测", "预计花信开始"),
                _ => ("花信", "花信记录")
            };
            var url = $"/cycles?year={mark.Date.Year}&month={mark.Date.Month}#calendar";
            var prediction = mark.Kind == CycleMarkKind.Prediction;
            events.Add(new(mark.Date, kind, title, url) {
                Group = "cycle", Private = mark.IsPrivate, Completed = !prediction,
                Detail = prediction ? "仅供参考" : null
            });
        }
    }
}
