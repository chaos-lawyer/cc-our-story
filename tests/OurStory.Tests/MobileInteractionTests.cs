// Licensed under the MIT License.
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Models;
using OurStory.Services.Affinity;
using OurStory.Services.Cycles;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Xunit;

namespace OurStory.Tests;

public sealed class MobileInteractionTests {
    [Fact]
    public async Task 答题失败只能重试原题且返回状态不含答案() {
        await using var harness = SqliteHarness.Create();
        var (boyId, _) = await harness.SeedCoupleAsync();
        var service = new AffinityService(harness.Db, TestDoubles.Clock(), TestDoubles.Notifications(),
            TestDoubles.NoPoints(), new SettingsStub());
        _ = await service.CreateQuestionAsync(new AffinityQuestionCreateModel {
            Text = "最近想做什么？",
            Type = AffinityQuestionType.OpenEnded,
            Category = "日常",
            Options = []
        }, boyId);
        var question = (await service.GetDashboardAsync(boyId, UserRole.Boy)).Today!;
        var page = new Web.Pages.Affinity.IndexModel(service, new SettingsStub()) {
            PageContext = Authenticated(boyId)
        };
        async Task<string?> SubmitAsync(int id, string input) {
            var result = Assert.IsType<JsonResult>(await page.OnPostAnswerAsync(id, [], input, default));
            var response = JsonSerializer.SerializeToElement(result.Value);
            Assert.Single(response.EnumerateObject());
            return response.GetProperty("status").GetString();
        }

        Assert.Equal("InvalidQuestion", await SubmitAsync(question.DailyQuestionId + 1, "散步"));
        Assert.Equal("InvalidAnswer", await SubmitAsync(question.DailyQuestionId, " "));
        page.ModelState.AddModelError("optionIndexes", "选项格式无效");
        Assert.Equal("InvalidAnswer", await SubmitAsync(question.DailyQuestionId, "散步"));
        page.ModelState.Clear();
        Assert.False(await harness.Db.AffinityAnswers.AnyAsync());
        Assert.Equal("Accepted", await SubmitAsync(question.DailyQuestionId, "散步"));
        Assert.Equal("AlreadyAnswered", await SubmitAsync(question.DailyQuestionId, "再试一次"));
        Assert.Equal(1, await harness.Db.AffinityAnswers.CountAsync());
    }

    [Fact]
    public async Task 补充花信失败不跳转且成功只写入当前用户所选日期() {
        await using var harness = SqliteHarness.Create();
        var (boyId, _) = await harness.SeedCoupleAsync();
        var options = new CycleAnalysisOptions();
        var clock = TestDoubles.Clock();
        var service = new CycleService(harness.Db, clock, new SettingsStub(),
            new RuleBasedCycleAnalysisService(options), new CycleInsightStub(), options,
            new CycleWriteCoordinator(), TestDoubles.Notifications());
        var page = new Web.Pages.Cycles.IndexModel(service, clock) { PageContext = Authenticated(boyId) };
        async Task<bool> SubmitAsync(DateOnly date, string note) {
            var result = Assert.IsType<JsonResult>(await page.OnPostDayAsync(date, CycleFlow.Unset, CycleMood.Unset,
                0, [], false, 0, CycleIntimacyProtection.Unset, CycleIntimacyOutcome.Unset, note, default));
            return JsonSerializer.SerializeToElement(result.Value).GetProperty("saved").GetBoolean();
        }

        Assert.False(await SubmitAsync(clock.Today.AddDays(1), "明天"));
        Assert.False(await SubmitAsync(clock.Today, string.Empty));
        Assert.False(await SubmitAsync(default, "日期缺失"));
        page.ModelState.AddModelError("flow", "选项格式无效");
        Assert.False(await SubmitAsync(clock.Today, "今天"));
        page.ModelState.Clear();
        Assert.False(await harness.Db.CycleDailyLogs.AnyAsync());
        Assert.True(await SubmitAsync(clock.Today.AddDays(-1), "昨天"));
        var log = await harness.Db.CycleDailyLogs.SingleAsync();
        Assert.Equal(clock.Today.AddDays(-1), log.Date);
        Assert.Equal(boyId, log.CreatedByUserId);
        Assert.Equal("昨天", log.Note);
    }

    private static PageContext Authenticated(int id) {
        var context = new DefaultHttpContext {
            User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier, id.ToString(CultureInfo.InvariantCulture)),
                new Claim(ClaimTypes.Role, nameof(UserRole.Boy))
            ], "Test"))
        };
        context.Request.Headers["X-Requested-With"] = "XMLHttpRequest";
        return new PageContext { HttpContext = context };
    }
}
