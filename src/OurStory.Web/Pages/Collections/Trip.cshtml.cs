// Licensed under the MIT License.
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages.Collections;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class TripModel(StoryShelf shelf) : PageModel {
    public TravelSource Source { get; private set; } = null!;
    public TravelPreview? Preview { get; private set; }
    public HashSet<string>? Selected { get; private set; }
    [BindProperty] public CollectionInfo Info { get; set; } = null!;

    public async Task<IActionResult> OnGetAsync([FromRoute] int id, DateOnly? from, DateOnly? to, bool preview,
        CancellationToken ct) {
        if (User.UserId() is not int me) return NotFound();
        if (await shelf.TravelAlbumAsync(me, id, ct) is int existing) return Redirect($"/collections/{existing}");
        if (await shelf.TravelAsync(me, id, ct) is not { } source) return NotFound();
        Source = source;
        Info = new(source.Plan.Title, null, true, from ?? source.SuggestedDate, to ?? from ?? source.SuggestedDate);
        if (preview) {
            if (from == null || to == null || !ModelState.IsValid || Info.Error != null)
                ModelState.AddModelError("", "请选好出发和回家的日期，回家不能早于出发。");
            else Preview = await shelf.PreviewAsync(me, source, from.Value, to.Value, ct);
        }
        return Page();
    }

    public async Task<IActionResult> OnPostAsync([FromRoute] int id, int version, bool confirm, string[] picked,
        CancellationToken ct) {
        if (User.UserId() is not int me) return NotFound();
        if (!confirm || !Info.IsTrip || Info.StartDate is not { } from || Info.EndDate is not { } to ||
            from.Year is < 2 or > 9998 || to.Year is < 2 or > 9998 || to < from) return BadRequest();
        if (Info.Error is { } error) ModelState.AddModelError("", error);
        if (picked.Length == 0) ModelState.AddModelError("", "请至少选一项回忆。");
        if (ModelState.IsValid) {
            if (await shelf.CreateTravelAsync(me, id, version, Info, picked, ct) is { } result) {
                TempData["CollectionNotice"] = result.Created
                    ? "旅途的回忆收好了。你们都可以继续添几页。"
                    : "这趟旅行已经有故事集了，可以在这里继续整理。";
                return Redirect($"/collections/{result.Id}");
            }
            ModelState.AddModelError("", "旅行计划或回忆有变化，请核对后再确认。");
        }
        if (await shelf.TravelAsync(me, id, ct) is not { } source) return NotFound();
        Source = source;
        Preview = await shelf.PreviewAsync(me, source, from, to, ct);
        Selected = picked.ToHashSet();
        return Page();
    }
}
