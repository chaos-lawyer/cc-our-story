// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Web.Infrastructure;
using Xunit;

namespace OurStory.Tests;

public sealed class PactIdeasTests {
    [Fact]
    public void IdeasAreEditableStartingPointsWithOnlyPlayfulRemedies() {
        var ideas = PactIdeas.All;
        Assert.True(ideas.Count >= 35);
        Assert.Distinct(ideas.Select(i => i.Key));
        Assert.Distinct(ideas.Select(i => i.Title));
        Assert.Equal(PactIdeas.Categories.Keys.Order(), ideas.Select(i => i.Category).Distinct().Order());
        Assert.All(ideas, idea => {
            Assert.Matches("^[a-z-]+$", idea.Key);
            Assert.InRange(idea.Title.Length, 1, 80);
            Assert.InRange(idea.Body.Length, 1, 500);
            Assert.InRange(idea.Why.Length, 1, 500);
            Assert.InRange(idea.Remedy.Length, 0, 80);
            if (idea.Category != "fun") Assert.Empty(idea.Remedy);
        });
        Assert.Contains(ideas, i => i.Category == "fun" && i.Remedy.Length != 0);
        Assert.Contains(ideas, i => i.Category == "family" && i.Title.Contains("婚礼", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RevealedChoicesComeFromTheSharedSnapshotAndRespectViewerOrder() {
        await using var h = SqliteHarness.Create();
        var (boy, girl) = await h.SeedCoupleAsync();
        var service = new PactAffinity(h.Db, TestDoubles.Clock());
        var day = new AffinityDailyQuestion {
            Day = "2023-02-15", Type = AffinityQuestionType.MultipleChoice, Category = "兴趣偏好",
            QuestionText = "想听什么歌？", OptionsJson = """["民谣","爵士","摇滚"]""",
            Answers = { new() { UserId = boy, Role = UserRole.Boy, SelectedOptionIndexesJson = "[0,2]" } }
        };
        h.Db.Add(day);
        await h.Db.SaveChangesAsync();
        Assert.Null(await service.GetAsync(girl, day.Id, default));
        Assert.Null(await service.GetAsync(boy, day.Id, default));
        Assert.Empty(await service.EligibleAsync(boy, [day.Id], default));

        day.Answers.Add(new() { UserId = girl, Role = UserRole.Girl, SelectedOptionIndexesJson = "[1]" });
        await h.Db.SaveChangesAsync();
        var prompt = Assert.IsType<PactAffinityPrompt>(await service.GetAsync(girl, day.Id, default));
        Assert.Equal("想听什么歌？", prompt.Question);
        Assert.Equal("爵士", prompt.Mine);
        Assert.Equal("民谣、摇滚", prompt.Partner);
        Assert.Equal("fun", prompt.Category);
        Assert.DoesNotContain(prompt.Mine, prompt.Suggestion);
        Assert.Equal(prompt.Partner, (await service.GetAsync(boy, day.Id, default))!.Mine);
        Assert.Equal(day.Id, Assert.Single(await service.EligibleAsync(girl, [day.Id, -1], default)));
        Assert.Null(await service.GetAsync(-1, day.Id, default));

        day.OptionsJson = "[]";
        await h.Db.SaveChangesAsync();
        Assert.Null(await service.GetAsync(girl, day.Id, default));
    }

    [Fact]
    public async Task PromptsUseSharedTopicsWithoutQuotingPersonalAnswers() {
        await using var h = SqliteHarness.Create();
        var (boy, girl) = await h.SeedCoupleAsync();
        var service = new PactAffinity(h.Db, TestDoubles.Clock());
        var day = new AffinityDailyQuestion {
            Day = "2023-02-16", Type = AffinityQuestionType.OpenEnded, Category = "默契挑战",
            QuestionText = "这周想一起聊件什么事？",
            Answers = {
                new() { UserId = boy, Role = UserRole.Boy, TextAnswer = "搬家后买一张大餐桌" },
                new() { UserId = girl, Role = UserRole.Girl, TextAnswer = "我们装修的预算还有 3270 元" }
            }
        };
        h.Db.Add(day);
        await h.Db.SaveChangesAsync();
        var prompt = Assert.IsType<PactAffinityPrompt>(await service.GetAsync(boy, day.Id, default));
        Assert.Equal("money", prompt.Category);
        Assert.DoesNotContain("3270", prompt.Suggestion);
        Assert.DoesNotContain("餐桌", prompt.Suggestion);
        Assert.Equal(prompt.Suggestion, (await service.GetAsync(girl, day.Id, default))!.Suggestion);
    }

    [Fact]
    public async Task ChangedPairDisabledMemberAndFutureInvitationAreNotSources() {
        await using var h = SqliteHarness.Create();
        var (boy, girl) = await h.SeedCoupleAsync();
        var service = new PactAffinity(h.Db, TestDoubles.Clock());
        var invitation = new AffinityQuestion { OpenOn = new DateOnly(2023, 2, 14) };
        var day = new AffinityDailyQuestion {
            Day = "2023-02-14", Type = AffinityQuestionType.OpenEnded, Question = invitation,
            IsInvitation = true, QuestionText = "以后想住在哪里？", Category = "未来",
            Answers = {
                new() { UserId = boy, Role = UserRole.Boy, TextAnswer = "有院子的小房子" },
                new() { UserId = girl, Role = UserRole.Girl, TextAnswer = "海边" }
            }
        };
        h.Db.Add(day);
        await h.Db.SaveChangesAsync();
        var prompt = Assert.IsType<PactAffinityPrompt>(await service.GetAsync(boy, day.Id, default));
        Assert.Equal("海边", prompt.Partner);
        Assert.Equal("family", prompt.Category);

        async Task CheckHidden() {
            await h.Db.SaveChangesAsync();
            Assert.Null(await service.GetAsync(boy, day.Id, default));
            Assert.Empty(await service.EligibleAsync(girl, [day.Id], default));
        }

        invitation.OpenOn = new DateOnly(2099, 1, 1);
        await CheckHidden();
        invitation.OpenOn = new DateOnly(2023, 2, 14);
        day.IsDeferred = true;
        await CheckHidden();
        day.IsDeferred = false;
        var relationship = await h.Db.CoupleRelationships.SingleAsync();
        relationship.IsActive = false;
        await CheckHidden();
        relationship.IsActive = true;
        var partner = await h.Db.Users.SingleAsync(u => u.Id == girl);
        partner.IsActive = false;
        await CheckHidden();
        partner.IsActive = true;
        partner.CoupleRelationship = new CoupleRelationship();
        var replacement = new User { UserName = "new-user", Role = UserRole.Girl, CoupleRelationship = relationship };
        h.Db.Add(replacement);
        await CheckHidden();
        Assert.Null(await service.GetAsync(replacement.Id, day.Id, default));
    }
}
