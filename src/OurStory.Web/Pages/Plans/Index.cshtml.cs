// Licensed under the MIT License.
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Entities;
using OurStory.Data;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages.Plans;

public sealed class IndexModel(OurStoryDbContext db, TogetherService together) : PageModel {
    public sealed record Card(SharedPlan? Project, int Total, int Done, string? Next, DateOnly? Due,
        int Wishes, int Realized);
    public List<Card> Active { get; } = [];
    public List<Card> Archived { get; } = [];
    [TempData] public string? Notice { get; set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct) {
        if (await together.PairAsync(User.UserId()!.Value, ct) is not { } pair) return Forbid();
        var projects = await db.SharedPlans.AsNoTracking().Where(p => p.RelationshipId == pair.Id)
            .Include(p => p.Anniversary).OrderByDescending(p => p.Id).ToListAsync(ct);
        var wishes = await PlanBook.Wishes(db, pair.Id).GroupBy(l => l.SharedPlanId)
            .Select(g => new { Project = g.Key, Total = g.Count(), Done = g.Count(l => l.Item.Done) })
            .ToDictionaryAsync(g => g.Project, ct);
        var items = (await PlanBook.Items(db, pair).OrderBy(p => p.Due).ThenBy(p => p.Id)
            .Select(p => new { p.SharedPlanId, p.Done, p.Title, p.Due }).ToListAsync(ct)).ToLookup(p => p.SharedPlanId);
        foreach (var project in projects.Cast<SharedPlan?>().Append(null)) {
            var group = items[project?.Id];
            var total = group.Count();
            if (project == null && total == 0) continue;
            var next = group.FirstOrDefault(p => !p.Done);
            var cards = project?.Archived == true ? Archived : Active;
            var linked = project == null ? null : wishes.GetValueOrDefault(project.Id);
            cards.Add(new(project, total, group.Count(p => p.Done), next?.Title, next?.Due,
                linked?.Total ?? 0, linked?.Done ?? 0));
        }
        return Page();
    }
}
