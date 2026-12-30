// Licensed under the MIT License.
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Core.Entities;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages.Pacts;

public sealed class DetailModel(CouplePacts pacts, PactNotices notices) : PageModel {
    public LovePact Pact { get; private set; } = null!;
    public int Me => User.UserId()!.Value;
    public int? ReadVersion { get; private set; }
    public string? Unsent { get; private set; }

    public async Task<IActionResult> OnGetAsync(int id, CancellationToken ct, int? read = null) {
        if (await pacts.FindAsync(Me, id, ct) is not { } p) return NotFound();
        Pact = p;
        ReadVersion = read;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int id, int version, string action, string? note, CancellationToken ct) {
        if (!ModelState.IsValid || id <= 0 || version <= 0 || action is not
            ("sign" or "shelve" or "comment" or "withdraw" or "pause" or "resume" or "archive" or "cancelArchive"))
            return BadRequest();
        var result = await pacts.ChangeAsync(Me, id, version, action, null, note, ct);
        TempData["PactNotice"] = result.Message;
        if (!result.Saved && action == "comment" && !string.IsNullOrWhiteSpace(note)) {
            Unsent = note;
            return await OnGetAsync(id, ct);
        }
        notices.Sent(result, action);
        return result.Id.HasValue ? RedirectToPage(new { id }) : RedirectToPage("Index");
    }
}
