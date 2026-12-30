// Licensed under the MIT License.
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Services.Settings;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages.Pacts;

public sealed class IdeasModel(CouplePacts pacts, ISettingsService settings) : PageModel {
    public string? Category { get; private set; }
    public HashSet<string> Hidden { get; private set; } = [];
    private string Preference => $"pact.ideas.hidden.{User.UserId()}";
    private async Task LoadAsync(CancellationToken ct) {
        var hidden = await settings.GetRawAsync(Preference, ct);
        Hidden = (hidden ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
    }

    public async Task<IActionResult> OnGetAsync(string? category, CancellationToken ct) {
        if (User.UserId() is not int me || !await pacts.AllowedAsync(me, ct)) return Forbid();
        Category = category != null && PactIdeas.Categories.ContainsKey(category) ? category : null;
        await LoadAsync(ct);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? key, bool restore, string? category, CancellationToken ct) {
        if (User.UserId() is not int me || !await pacts.AllowedAsync(me, ct)) return Forbid();
        var idea = PactIdeas.All.FirstOrDefault(i => i.Key == key);
        if (idea == null || !ModelState.IsValid) return BadRequest();
        await LoadAsync(ct);
        if (restore) Hidden.Remove(idea.Key);
        else Hidden.Add(idea.Key);
        await settings.SetRawAsync(Preference, string.Join(',', Hidden), ct);
        return RedirectToPage(new { category = category == idea.Category ? category : null });
    }
}
