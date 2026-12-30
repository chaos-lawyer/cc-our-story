// Licensed under the MIT License.
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Entities;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages.Collections;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class IndexModel(StoryShelf shelf) : PageModel {
    public List<StoryCollection> Albums { get; private set; } = [];
    [BindProperty] public CollectionInfo Info { get; set; } = new(null, null, false, null, null);

    public async Task<IActionResult> OnGetAsync(CancellationToken ct) {
        if (User.UserId() is not int me || !await shelf.Relationships(me).AnyAsync(ct)) return NotFound();
        Albums = await shelf.Albums(me).AsNoTracking().OrderByDescending(c => c.Id).ToListAsync(ct);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct) {
        if (User.UserId() is not int me) return NotFound();
        if (Info.Error is { } error) ModelState.AddModelError("", error);
        if (!ModelState.IsValid) return await OnGetAsync(ct);
        var id = await shelf.CreateAsync(me, Info, ct);
        return id == null ? NotFound() : Redirect($"/collections/{id}");
    }
}
