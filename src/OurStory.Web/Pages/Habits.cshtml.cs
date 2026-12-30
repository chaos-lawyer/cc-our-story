// Licensed under the MIT License.
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Core.Entities;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages;

[Authorize, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class HabitsModel(OurStoryDbContext db, SiteClock clock) : PageModel {
    private readonly TogetherService _together = new(db, clock);
    public DateOnly Today => clock.Today;
    public DateOnly Day { get; private set; }
    public IReadOnlyList<HabitProgress> Habits { get; private set; } = [];
    [TempData] public string? HabitNotice { get; set; }
    [TempData] public int? ChangedHabit { get; set; }

    public async Task<IActionResult> OnGetAsync(DateOnly? day, CancellationToken ct) {
        if (!User.IsOwner() || User.UserId() is not { } me) return Forbid();
        if (!ModelState.IsValid || day?.Year < 1900 || day > Today) return BadRequest();
        var habits = await _together.HabitsAsync(me, ct);
        if (habits == null) return Forbid();
        Habits = habits;
        Day = day ?? Today;
        return Page();
    }

    public async Task<IActionResult> OnPostAddAsync(string? title, HabitPeriod period, int target, DateOnly start, CancellationToken ct) {
        if (!User.IsOwner() || User.UserId() is not { } me) return Forbid();
        if (!ModelState.IsValid) return BadRequest();
        return Back(await _together.AddHabitAsync(me, title, period, target, start, ct), Today);
    }

    public async Task<IActionResult> OnPostChangeAsync(int id, int version, DateOnly day, string action, int expected, CancellationToken ct) {
        if (!User.IsOwner() || User.UserId() is not { } me) return Forbid();
        if (!ModelState.IsValid || day.Year < 1900 || day > Today) return BadRequest();
        return Back(await _together.HabitAsync(me, id, version, day, action, expected, ct), day);
    }

    private RedirectResult Back(TogetherChange change, DateOnly day) {
        HabitNotice = change.Message;
        ChangedHabit = change.Id;
        return Redirect($"/habits?day={day:yyyy-MM-dd}" + (change.Id is { } id ? $"#habit-{id}" : ""));
    }
}
