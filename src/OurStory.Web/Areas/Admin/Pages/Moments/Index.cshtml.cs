// Copyright (c) 2026 Keeleycenc.
// Licensed under the MIT License.
// See LICENSE file in the project root for full license information.

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Core.Entities;
using OurStory.Core.Models;
using OurStory.Core.Time;
using OurStory.Services.Moments;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Areas.Admin.Pages.Moments;

/// <summary>
/// 表示 IndexModel
/// </summary>
public class IndexModel(IMomentService moments, SiteClock clock, EditorDrafts drafts) : PageModel {
    public bool DraftsOnly { get; private set; }
    public IReadOnlyList<DraftSummary> Drafts { get; private set; } = [];

    public async Task<IActionResult> OnPostDiscardAsync(Guid draftId, int revision, CancellationToken ct) {
        if (User.UserId() is not { } userId) return Unauthorized();
        TempData["Flash"] = await drafts.DiscardAsync(userId, draftId, revision, ct) == 1
            ? "已丢弃自动保存的副本，原记录和群晖照片没有变化。" : "副本已变更，请刷新后再试。";
        return Redirect("/admin/moments");
    }

    private const int PageSize = PageNumbers.AdminPageSize;

    /// <summary>
    /// 获取或设置 PageNumber
    /// </summary>
    /// <remarks>GET 的页码由 <see cref="PageNumbers.PageNumber"/> 从查询串里取，这里只接表单里的隐藏字段。</remarks>
    [BindProperty(Name = "page")]
    public int PageNumber { get; set; } = 1;

    /// <summary>
    /// 执行 Items 操作
    /// </summary>
    public PagedList<Moment> Items { get; private set; } = PagedList<Moment>.Empty(PageSize);

    /// <summary>
    /// 处理 GET 请求
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    public async Task OnGetAsync(CancellationToken cancellationToken) {
        PageNumber = Request.PageNumber();

        // 这一页管的是全站的记录，两个人的都列出来
        DraftsOnly = Request.Query["filter"] == "drafts";
        if (!DraftsOnly && PageNumber == 1 && User.UserId() is { } userId) Drafts = await drafts.ListAsync(userId, cancellationToken);
        Items = await moments.ListForAdminAsync(PageNumber, PageSize, cancellationToken: cancellationToken, viewerId: User.UserId(), draftsOnly: DraftsOnly);
    }

    /// <summary>
    /// 处理 DeleteAsync(int, CancellationToken) 的 POST 请求
    /// </summary>
    /// <param name="id"></param>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    public async Task<IActionResult> OnPostDeleteAsync(int id, CancellationToken cancellationToken) {
        TempData["Flash"] = await moments.DeleteAsync(id, User.UserId(), cancellationToken)
            ? "这条记录已经删掉了。"
            : "记录不存在，或这条记录需要由原作者删除。";

        return Redirect($"/admin/moments?page={PageNumber}");
    }

    /// <summary>
    /// 转换Local
    /// </summary>
    public DateTime ToLocal(DateTimeOffset instant) => clock.ToLocal(instant);
}
