// Licensed under the MIT License.
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Entities;
using OurStory.Core.Models;
using OurStory.Data;
using OurStory.Services.Settings;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages.Collections;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DetailModel(StoryShelf shelf, OurStoryDbContext db, ISettingsService settings) : PageModel {
    public StoryCollection Album { get; private set; } = null!;
    public StoryVolume Volume { get; private set; } = null!;
    public SiteSettings Site { get; private set; } = null!;
    public bool Book { get; private set; }
    public bool Creator => User.UserId() == Album.CreatedById;
    public string PathFor => "/collections/" + Album.Id;
    [BindProperty] public CollectionInfo Info { get; set; } = null!;

    public async Task<IActionResult> OnGetAsync([FromRoute] int id, [FromRoute] string? mode, CancellationToken ct) {
        if (mode is not (null or "book") || User.UserId() is not int me ||
            await shelf.Albums(me).AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct) is not { } album) return NotFound();
        Book = mode == "book";
        Album = album;
        Info ??= new(album.Title, album.Description, album.IsTrip, album.StartDate, album.EndDate);
        Site = await settings.GetAsync(ct);
        Volume = await shelf.ReadAsync(me, id, Book, ct);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync([FromRoute] int id, int version, string action, int? entry,
        bool confirm, CancellationToken ct) {
        if (User.UserId() is not int me || await shelf.Albums(me).SingleOrDefaultAsync(x => x.Id == id, ct) is not { } album)
            return NotFound();
        const string conflict = "另一人已经修改了故事集，请核对最新内容后再操作。";
        if (album.Version != version) return Back(id, conflict);
        if (action == "update") {
            if (Info.Error is { } error) ModelState.AddModelError("", error);
            if (!ModelState.IsValid) return await OnGetAsync(id, null, ct);
            Info.Apply(album);
        } else if (action == "remove" && entry.HasValue) {
            var row = await db.StorySelections.FirstOrDefaultAsync(s => s.Id == entry && s.CollectionId == id, ct);
            if (row == null) return NotFound();
            db.Remove(row);
        } else if (action == "delete" && confirm && album.CreatedById == me) {
            db.Remove(album);
        } else return BadRequest();
        album.Version++;
        try {
            await db.SaveChangesAsync(ct);
        } catch (DbUpdateConcurrencyException) {
            return Back(id, conflict);
        }
        if (action == "delete") return Redirect("/collections");
        return Back(id, action == "remove" ? "已从故事集移出，原始记录仍然保留。" : "已更新故事集。");
    }

    private RedirectResult Back(int id, string note) {
        TempData["CollectionNotice"] = note;
        return Redirect($"/collections/{id}");
    }
}
