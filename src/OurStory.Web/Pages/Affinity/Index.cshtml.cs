// Copyright (c) 2026 Keeleycenc.
// Licensed under the MIT License.

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Core;
using OurStory.Core.Models;
using OurStory.Services.Affinity;
using OurStory.Services.Settings;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages.Affinity;

/// <summary>
/// 获取心有灵犀页面模型
/// </summary>
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class IndexModel(IAffinityService affinity, ISettingsService settings) : PageModel {
    [BindProperty(SupportsGet = true)]
    public int? Talk { get; set; }

    public HashSet<int> PactSources { get; private set; } = [];

    public async Task<IActionResult> OnGetRevealedAsync(int id, CancellationToken cancellationToken) {
        if (User.UserId() is not { } userId || User.Role() is not (UserRole.Boy or UserRole.Girl)) return Forbid();
        return new JsonResult(new { revealed = await affinity.IsRevealedAsync(id, userId, cancellationToken) });
    }

    public async Task<IActionResult> OnPostDeferAsync(int id, CancellationToken cancellationToken) {
        if (User.UserId() is null || User.Role() is not (UserRole.Boy or UserRole.Girl)) return Forbid();
        TempData["AffinityFlash"] = await affinity.DeferAsync(id, User.Role(), cancellationToken)
            ? "这题先收好，以后再聊。" : "题目有新进展，先看看吧。";
        return RedirectToPage(new { talk = 0 });
    }

    private const int PageSize = PageNumbers.AffinityHistoryPageSize;

    /// <summary>
    /// 获取心有灵犀仪表盘数据
    /// </summary>
    public AffinityDashboard Dashboard { get; private set; } = new(
        null,
        new AffinityStats(0, 0, 0, 0),
        PagedList<AffinityHistoryItem>.Empty(PageSize));

    /// <summary>
    /// 获取站点设置
    /// </summary>
    public SiteSettings Site { get; private set; } = new();

    /// <summary>
    /// 获取提示信息
    /// </summary>
    public string? Flash { get; private set; }

    /// <summary>
    /// 获取错误信息
    /// </summary>
    public string? Error { get; private set; }

    /// <summary>
    /// 获取当前用户名称
    /// </summary>
    public string MyName => Site.RoleName(User.Role());

    /// <summary>
    /// 获取伴侣用户名称
    /// </summary>
    public string PartnerName => Site.RoleName(User.Role() == UserRole.Boy ? UserRole.Girl : UserRole.Boy);

    /// <summary>
    /// 获取心有灵犀页面数据
    /// </summary>
    public async Task<IActionResult> OnGetAsync([FromServices] PactAffinity pacts, CancellationToken cancellationToken) {
        if (User.UserId() is not { } userId || User.Role() is not (UserRole.Boy or UserRole.Girl)) {
            return Forbid();
        }

        Flash = TempData["AffinityFlash"] as string;
        Error = TempData["AffinityError"] as string;
        await LoadAsync(userId, cancellationToken);
        var ids = Dashboard.History.Items.Select(i => i.DailyQuestionId).ToHashSet();
        if (Dashboard.Today is { IsRevealed: true } today) ids.Add(today.DailyQuestionId);
        if (ids.Count != 0) PactSources = await pacts.EligibleAsync(userId, [.. ids], cancellationToken);
        return Page();
    }

    /// <summary>
    /// 提交今日答案
    /// </summary>
    public async Task<IActionResult> OnPostAnswerAsync(
        int dailyQuestionId,
        int[] optionIndexes,
        string? textAnswer,
        CancellationToken cancellationToken) {
        if (User.UserId() is not { } userId) {
            return Forbid();
        }

        var result = ModelState.IsValid
            ? await affinity.SubmitAsync(
                dailyQuestionId,
                new AffinityAnswerSubmission(optionIndexes, textAnswer),
                userId,
                User.Role(),
                cancellationToken)
            : AffinitySubmitResult.InvalidAnswer;
        if (Request.Headers["X-Requested-With"] == "XMLHttpRequest") {
            if (result == AffinitySubmitResult.Forbidden) return Forbid();
            return new JsonResult(new { status = result.ToString() });
        }
        switch (result) {
            case AffinitySubmitResult.Accepted:
                TempData["AffinityFlash"] = "答案已经提交啦，等两个人都完成后一起揭晓。";
                break;
            case AffinitySubmitResult.AlreadyAnswered:
                TempData["AffinityError"] = "这道题的答案已经收好啦。";
                break;
            case AffinitySubmitResult.InvalidAnswer:
                TempData["AffinityError"] = "请按题型要求填写答案后再提交。";
                break;
            case AffinitySubmitResult.InvalidQuestion:
                TempData["AffinityError"] = "今日题目已经更新，请重新打开页面。";
                break;
            default:
                return Forbid();
        }

        return RedirectToPage(new { talk = Talk });
    }

    private async Task LoadAsync(int userId, CancellationToken cancellationToken) {
        Site = await settings.GetAsync(cancellationToken);
        Dashboard = await affinity.GetConversationAsync(
            userId,
            User.Role(),
            Talk,
            Request.PageNumber(),
            PageSize,
            cancellationToken);
    }
}
