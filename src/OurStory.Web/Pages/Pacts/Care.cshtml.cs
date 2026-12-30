// Licensed under the MIT License.
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages.Pacts;

[Authorize]
public sealed class CareModel(PactCare care, CouplePacts pacts) : PageModel {
    public PactCareForm? Compose { get; private set; }
    public List<PactCareRow> Rows { get; private set; } = [];
    [TempData] public string? CareNotice { get; set; }

    public async Task<IActionResult> OnGetAsync(int? id, CancellationToken ct) {
        if (User.UserId() is not int me || !await pacts.AllowedAsync(me, ct)) return Forbid();
        if (!ModelState.IsValid) return BadRequest();
        if (id is { } pactId) {
            Compose = await care.FormAsync(me, pactId, ct);
            if (Compose == null) return NotFound();
        }
        Rows = await care.RowsAsync(me, ct, id);
        return Page();
    }

    public Task<IActionResult> OnPostRemindAsync(int pactId, int revisionId, int version, string? message, CancellationToken ct) =>
        StartAsync(pactId, revisionId, version, false, message, ct);

    public Task<IActionResult> OnPostOfferAsync(int pactId, int revisionId, int version, CancellationToken ct) =>
        StartAsync(pactId, revisionId, version, true, null, ct);

    private async Task<IActionResult> StartAsync(int pactId, int revisionId, int version, bool gift, string? message, CancellationToken ct) {
        if (User.UserId() is not int me) return Forbid();
        if (!ModelState.IsValid) return BadRequest();
        var change = await care.StartAsync(me, pactId, revisionId, version, gift, message, ct);
        CareNotice = change.Message;
        return RedirectToPage(new { id = change.Saved ? (int?)pactId : null });
    }

    public async Task<IActionResult> OnPostRespondAsync(int gestureId, int version, int pactId, string action,
        string? message, string origin, CancellationToken ct) {
        if (User.UserId() is not int me) return Forbid();
        if (!ModelState.IsValid) return BadRequest();
        var change = await care.RespondAsync(me, gestureId, version, action, message, ct);
        if (origin == "warehouse") {
            TempData[change.Saved ? "Flash" : "ShopError"] = change.Message;
            return RedirectToPage("/Shop/Warehouse");
        }
        if (origin == "letters") {
            TempData["LetterNotice"] = change.Message;
            return RedirectToPage("/Letters");
        }
        CareNotice = change.Message;
        return RedirectToPage(new { id = origin == "one" && change.Saved ? (int?)pactId : null });
    }
}
