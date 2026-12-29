// Licensed under the MIT License.
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using OurStory.Web.Infrastructure;
using OurStory.Web.Synology;

namespace OurStory.Web.Pages.Memories;

public sealed class ManageModel(MemoryLocations locations) : PageModel {
    public IReadOnlyList<MapChoice> Items { get; private set; } = [];
    [TempData] public string? Notice { get; set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct) {
        if (User.UserId() is not { } me) return NotFound();
        Items = await locations.ChoicesAsync(me, ct);
        return Page();
    }

    public async Task<IActionResult> OnPostImportAsync([FromForm] int momentId, [FromForm] long version,
        [FromForm] bool consent, CancellationToken ct) {
        if (!ModelState.IsValid || !consent || User.UserId() is not { } me) return BadRequest();
        try {
            var count = await locations.ImportAsync(me, momentId, version, ct);
            Notice = count == 0 ? "本篇没有可导入的位置。请检查照片是否含定位，以及群晖是否提供归属和坐标。"
                : $"已将 {count} 张照片的约略位置加入回忆地图。";
        } catch (SynologyException ex) {
            Notice = ex.Message;
        } catch (DbUpdateConcurrencyException) {
            Notice = "日记、绑定或位置已更改。请确认后重新操作。";
        }
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRevokeAsync([FromForm] int momentId, CancellationToken ct) {
        if (User.UserId() is not { } me) return NotFound();
        Notice = await locations.RevokeAsync(me, momentId, ct) == 0
            ? "未找到本账号可撤回的位置。" : "已移除本篇的地图位置。群晖原图和日记均已保留。";
        return RedirectToPage();
    }
}
