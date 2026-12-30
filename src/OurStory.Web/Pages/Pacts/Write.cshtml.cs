// Licensed under the MIT License.
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages.Pacts;

public sealed class WriteModel(CouplePacts pacts, PactAffinity prompts, PactNotices notices) : PageModel {
    public int Id { get; private set; }
    public int Version { get; private set; }
    public PactInput Draft { get; private set; } = new("daily", "", "");
    public PactAffinityPrompt? Prompt { get; private set; }
    public string? Error { get; private set; }
    public bool Conflict { get; private set; }

    public async Task<IActionResult> OnGetAsync(int id, string? idea, int? affinity, CancellationToken ct) {
        if (User.UserId() is not int me || !await pacts.AllowedAsync(me, ct)) return Forbid();
        if (!ModelState.IsValid || id < 0) return BadRequest();
        if (id > 0) {
            var item = await pacts.FindAsync(me, id, ct);
            if (item == null || item.ArchivedAt != null || item.ArchiveRequestedBy != null ||
                (item.Pending ?? item.Current) is not { } r) return NotFound();
            Id = item.Id;
            Version = item.Version;
            Draft = new(r.Category, r.Title, r.Body, r.Why, r.Treat);
        } else if (affinity is int daily) {
            Prompt = await prompts.GetAsync(me, daily, ct);
            if (Prompt == null) return NotFound();
            Draft = new(Prompt.Category, "", "");
        } else if (idea != null) {
            var choice = PactIdeas.All.FirstOrDefault(i => i.Key == idea);
            if (choice == null) return NotFound();
            Draft = new(choice.Category, choice.Title, choice.Body, choice.Why, choice.Remedy);
        }
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int id, int version, string? category, string? custom,
        string? title, string? body, string? why, string? treat, CancellationToken ct) {
        if (User.UserId() is not int me || !await pacts.AllowedAsync(me, ct)) return Forbid();
        if (!ModelState.IsValid || id < 0 || version < 0 || (id == 0) != (version == 0)) return BadRequest();
        Id = id;
        Version = version;
        var key = category == "custom" ? custom?.Trim() ?? "" : category ?? "";
        Draft = new(key, title ?? "", body ?? "", why ?? "", category == "fun" ? treat ?? "" : "");
        var action = id == 0 ? "propose" : "revise";
        var result = await pacts.ChangeAsync(me, id, version, action, Draft, null, ct);
        if (!result.Saved) {
            Conflict = id > 0 && (await pacts.FindAsync(me, id, ct))?.Version != version;
            Error = result.Message;
            return Page();
        }
        notices.Sent(result, action);
        TempData["PactNotice"] = result.Message;
        return RedirectToPage("Detail", new { id = result.Id });
    }
}
