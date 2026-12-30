// Licensed under the MIT License.
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages.Checklist;

public sealed class IdeasModel(CoupleChecklist checklist) : PageModel {
    public HashSet<int> Used { get; private set; } = [];
    public string? Notice { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct) {
        if (User.UserId() is not int me || !await checklist.AllowedAsync(me, ct)) return Forbid();
        Used = await checklist.UsedIdeasAsync(me, ct);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int[] ideas, CancellationToken ct) {
        if (User.UserId() is not int me || !await checklist.AllowedAsync(me, ct)) return Forbid();
        var selected = ideas.ToHashSet();
        var lines = ChecklistIdeas.All.Where(i => selected.Contains(i.Id)).Select(i => new ChecklistLine(i.Title, IdeaId: i.Id)).ToArray();
        if (!ModelState.IsValid || selected.Count != lines.Length) return BadRequest();
        var result = await checklist.AddAsync(me, lines, ct);
        if (!result.Saved) {
            Notice = result.Message;
            return await OnGetAsync(ct);
        }
        TempData["ChecklistNotice"] = result.Message;
        return RedirectToPage("/Checklist/Index", new { focus = result.Focus });
    }
}
