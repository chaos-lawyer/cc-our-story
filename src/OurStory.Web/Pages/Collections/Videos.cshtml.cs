// Licensed under the MIT License.
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Web.Infrastructure;
using OurStory.Web.Synology;

namespace OurStory.Web.Pages.Collections;

[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class VideosModel(SynologyLibrary library, SynologyOptions options) : PageModel {
    public int CollectionId { get; private set; }
    public bool Picking { get; private set; }
    public string Title { get; private set; } = "";
    public int Offset { get; private set; }
    public int? NextOffset { get; private set; }
    public IReadOnlyList<VideoChoice> Choices { get; private set; } = [];
    public string? Notice { get; private set; }
    public string? Warning { get; private set; }

    private int? Viewer => options.Enabled && SynologyEndpoints.IsSecure(Request) && User.IsOwner() ? User.UserId() : null;

    public async Task<IActionResult> OnGetAsync([FromRoute] int id, bool pick, int offset, CancellationToken ct) {
        if (Viewer is not { } me || await library.VideoCollectionAsync(me, id, ct) is not { } title) return NotFound();
        if (!ModelState.IsValid || offset < 0 || offset > int.MaxValue - SynologyLibrary.VideoPageSize) return BadRequest();
        CollectionId = id;
        Title = title;
        Offset = offset;
        Notice = TempData["VideoNotice"] as string;
        // 查看已发布视频和移除引用无需浏览个人图库。
        Picking = pick;
        if (!pick) return Page();
        try {
            var page = await library.VideoChoicesAsync(me, id, offset, ct);
            Choices = page.Items;
            NextOffset = page.NextOffset;
        } catch (SynologyException error) {
            Warning = error.Message;
        }
        return Page();
    }

    public async Task<IActionResult> OnPostPublishAsync([FromRoute] int id, int offset, [FromForm] string? token, CancellationToken ct) {
        if (Viewer is not { } me || await library.VideoCollectionAsync(me, id, ct) == null) return NotFound();
        if (!ModelState.IsValid || string.IsNullOrEmpty(token) || offset < 0 || offset > int.MaxValue - SynologyLibrary.VideoPageSize)
            return BadRequest();
        try {
            TempData["VideoNotice"] = await library.PublishVideoAsync(me, id, token, ct)
                ? "短视频已加入故事集，对方也能看了。" : "这个短视频已经在故事集里。";
        } catch (SynologyException error) {
            TempData["VideoNotice"] = error.Message;
            return RedirectToPage(new { id, pick = true, offset });
        }
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostRemoveAsync([FromRoute] int id, [FromForm] Guid video, CancellationToken ct) {
        if (Viewer is not { } me || !await library.RemoveVideoAsync(me, id, video, ct)) return NotFound();
        TempData["VideoNotice"] = "已移出故事集，原片仍在自己的群晖。";
        return RedirectToPage(new { id });
    }
}
