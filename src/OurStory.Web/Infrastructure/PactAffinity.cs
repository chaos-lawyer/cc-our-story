// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Core.Time;
using OurStory.Data;
using System.Text.Json;

namespace OurStory.Web.Infrastructure;

public sealed record PactAffinityPrompt(string Question, string Mine, string Partner, string Category, string Suggestion);

/// <summary>只读已揭晓的答题快照。题目和答案供双方讨论，不写进公约。</summary>
public sealed class PactAffinity(OurStoryDbContext db, SiteClock clock) {
    private IQueryable<AffinityDailyQuestion> Revealed(int me) {
        // 相同角色可能换过账号，同时核对原答题人和现有的两位成员。
        var relationships = db.CoupleRelationships.Where(r => r.IsActive &&
            r.Members.Any(u => u.Id == me && u.IsActive) &&
            r.Members.Count(u => u.IsActive) == 2);
        return db.AffinityDailyQuestions.AsNoTracking().Where(d => !d.IsDeferred &&
            string.Compare(d.Day, clock.TodayKey) <= 0 &&
            (!d.IsInvitation || (d.Question!.IsActive && d.Question.IsSealed && d.Question.OpenOn <= clock.Today)) &&
            d.Answers.Count == 2 && d.Answers.Any(a => a.UserId == me) &&
            d.Answers.All(a => a.User!.IsActive && a.User.Role == a.Role &&
                (a.Role == UserRole.Boy || a.Role == UserRole.Girl) &&
                relationships.Any(r => r.Id == a.User.CoupleRelationshipId)));
    }

    public Task<HashSet<int>> EligibleAsync(int me, int[] ids, CancellationToken ct) =>
        Revealed(me).Where(d => ids.Contains(d.Id)).Select(d => d.Id).ToHashSetAsync(ct);

    public async Task<PactAffinityPrompt?> GetAsync(int me, int dailyQuestionId, CancellationToken ct) {
        var day = await Revealed(me).Include(d => d.Answers).SingleOrDefaultAsync(d => d.Id == dailyQuestionId, ct);
        if (day == null) return null;
        string? mine, partner;
        try {
            var options = JsonSerializer.Deserialize<string[]>(day.OptionsJson) ?? [];
            mine = Answer(day.Type, options, day.Answers.Single(a => a.UserId == me));
            partner = Answer(day.Type, options, day.Answers.Single(a => a.UserId != me));
        } catch (JsonException) {
            return null;
        }
        if (string.IsNullOrWhiteSpace(mine) || string.IsNullOrWhiteSpace(partner)) return null;

        var (category, suggestion) = Discuss(day, mine, partner);
        return new(day.QuestionText, mine, partner, category, suggestion);
    }

    // 只在本地选择一个讨论方向，不复述任何人的原话，也不预设两人意见一致。
    private static (string Category, string Suggestion) Discuss(AffinityDailyQuestion day, string mine, string partner) {
        var text = string.Join('\n', day.QuestionText, mine, partner);
        bool Mentions(params string[] terms) => terms.Any(term => text.Contains(term, StringComparison.Ordinal));
        if (Mentions("隐私", "定位", "聊天记录", "公开照片", "发朋友圈", "翻手机", "边界"))
            return ("trust", "哪些事希望留在两个人之间？试着写清什么时候要先问一句，改变主意时怎么告诉对方。");
        if (Mentions("吵架", "冷战", "生气", "争执", "闹别扭", "冷静", "分手"))
            return ("conflict", "下次情绪上来时，哪句话可以让彼此先歇一歇？也聊聊怎么约好再谈的时间。");
        if (Mentions("预算", "花钱", "攒钱", "共同账户", "存款", "开销", "贷款", "买房"))
            return ("money", "对照两个人的想法，先聊哪些开销要一起决定，哪些钱可以各自安排。");
        if (Mentions("婚礼", "备婚", "父母", "过年回", "双方家人", "带孩子"))
            return ("family", "遇到家里的大事，你们想先商量好什么？谁来和家人沟通？");
        if (Mentions("家务", "做饭", "洗碗", "打扫"))
            return ("daily", "各自愿意多做哪一件？也写下忙不过来时，怎样跟对方换个班。");
        return day.Category switch {
            "未来" => ("family", "想想两个人都想过的生活。可以先约好，遇到哪件大事时要一起商量。"),
            "相处方式" => ("trust", "聊聊各自想被怎样对待，写下一件双方都愿意做、也能随时说停的事。"),
            "旅行出游" => ("daily", "下次一起出门前，你们想先商量好哪件小事？"),
            "兴趣偏好" or "默契挑战" => ("fun", "从彼此喜欢的小事里，挑一个两个人都觉得有趣的玩法。"),
            _ when mine == partner => ("daily", "你们想到了一起。下次遇到这样的时刻，想一起做点什么？"),
            _ => ("daily", "先说说各自最在意的地方，再写下一个两个人都愿意试的做法。")
        };
    }

    private static string? Answer(AffinityQuestionType type, string[] options, AffinityAnswer answer) {
        if (type == AffinityQuestionType.OpenEnded) return answer.TextAnswer;
        var indexes = JsonSerializer.Deserialize<int[]>(answer.SelectedOptionIndexesJson) ?? [];
        if (indexes.Any(i => i < 0 || i >= options.Length)) return null;
        return string.Join("、", indexes.Distinct().Order().Select(i => options[i]));
    }
}
