// Licensed under the MIT License.
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using OurStory.Data;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages;

// 兼容旧书签、日记回跳和已经送达的通知。新入口统一使用 /plans。
[Authorize]
public sealed class WeddingModel(OurStoryDbContext db, TogetherService together) : PageModel {
    public async Task<IActionResult> OnGetAsync(int? day, int? comment, CancellationToken ct) {
        if (await together.PairAsync(User.UserId()!.Value, ct) is not { } pair) return Forbid();
        if (!ModelState.IsValid) return BadRequest();
        if (day.HasValue || comment.HasValue) return RedirectToPage("/Plans/Detail", new { day, comment });
        var project = await db.SharedPlans.AsNoTracking()
            .Where(p => p.RelationshipId == pair.Id && !p.Archived && p.Kind == "wedding")
            .OrderByDescending(p => p.Id).Select(p => (int?)p.Id).FirstOrDefaultAsync(ct);
        if (project != null) return LocalRedirect(PlanBook.Link(project));
        return RedirectToPage("/Plans/New", new { kind = "wedding" });
    }
}
