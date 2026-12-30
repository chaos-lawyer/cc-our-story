// Licensed under the MIT License.
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Services.Shop;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages;

[Authorize, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class WeekendModel(OurStoryDbContext db, SiteClock clock, IShopService shop) : PageModel {
    private readonly TogetherService _together = new(db, clock);
    public DateOnly Today => clock.Today;
    public DateOnly Current => TogetherService.Saturday(Today);
    public WeekendView Round { get; private set; } = null!;
    [TempData] public string? WeekendNotice { get; set; }

    public async Task<IActionResult> OnGetAsync(DateOnly? date, CancellationToken ct) {
        if (!User.IsOwner() || User.UserId() is not { } me) return Forbid();
        if (!ModelState.IsValid) return BadRequest();
        var view = await _together.WeekendAsync(me, date ?? Current, ct);
        if (view == null) return NotFound();
        Round = view;
        return Page();
    }

    public async Task<IActionResult> OnPostVoteAsync(DateOnly date, int[] choices, CancellationToken ct) {
        if (!User.IsOwner() || User.UserId() is not { } me) return Forbid();
        if (!ModelState.IsValid) return BadRequest();
        return Back(date, await _together.VoteAsync(me, date, choices, ct));
    }

    public async Task<IActionResult> OnPostPlanAsync(DateOnly date, int idea, DateOnly when, CancellationToken ct) {
        if (!User.IsOwner() || User.UserId() is not { } me) return Forbid();
        if (!ModelState.IsValid) return BadRequest();
        return Back(date, await _together.PlanAsync(me, date, idea, when, shop, ct));
    }

    public async Task<IActionResult> OnPostKeepAsync(DateOnly date, CancellationToken ct) {
        if (!User.IsOwner() || User.UserId() is not { } me) return Forbid();
        if (!ModelState.IsValid) return BadRequest();
        var change = await _together.KeepAsync(me, date, ct);
        if (!change.Saved) return Back(date, change);
        TempData["ChecklistNotice"] = change.Message;
        return Redirect($"/checklist?focus={change.Id}#item-{change.Id}");
    }

    private RedirectResult Back(DateOnly date, TogetherChange change) {
        WeekendNotice = change.Message;
        return Redirect($"/weekend?date={date:yyyy-MM-dd}");
    }
}
