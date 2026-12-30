// Licensed under the MIT License.
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Core.Models;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Services.Settings;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages.Memories;

public sealed class BookModel(OurStoryDbContext db, MemoryBook book, SiteClock clock, ISettingsService settings) : PageModel {
    public int Year { get; private set; }
    public SiteSettings Site { get; private set; } = new();
    public YearPage Front { get; private set; } = new([], []);
    public IReadOnlyList<Reading> Readings { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync([FromQuery] int? year, CancellationToken ct) {
        if (!User.IsOwner() || User.UserId() is not { } me) return NotFound();
        if (!ModelState.IsValid || year is < 2 or > 9998) return BadRequest();
        Response.Headers.CacheControl = "private, no-store";
        Year = year ?? clock.Today.Year;
        Site = await settings.GetAsync(ct);
        var entries = await book.EntriesAsync(me, Year, null, ct, groupPhotos: false);
        var keepsake = new KeepsakeBook(db, book);
        Front = await keepsake.FrontAsync(me, Year, entries, ct);
        Readings = await keepsake.ReadingsAsync(me, entries, ct);
        return Page();
    }
}
