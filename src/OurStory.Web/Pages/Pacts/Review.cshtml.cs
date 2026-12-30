// Licensed under the MIT License.
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Core.Entities;
using OurStory.Core.Time;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages.Pacts;

public sealed class ReviewModel(PactReviews reviews, SiteClock clock) : PageModel {
    public PactYear Book { get; private set; } = null!;
    public PactAnniversary? Next { get; private set; }
    public PactReflection? Mine => Book.Notes.Find(n => n.AuthorId == Me);
    public int Me => User.UserId()!.Value;
    public DateOnly Today => clock.Today;
    public PactThoughts Input { get; private set; } = new("", "", "");
    public string? Error { get; private set; }

    public async Task<IActionResult> OnGetAsync(int? year, CancellationToken ct) {
        if (!ModelState.IsValid || await reviews.ReadAsync(Me, year, ct) is not { } book) return NotFound();
        Book = book;
        Next = await reviews.NextAsync(Me, ct);
        if (Mine is { } mine) Input = new(mine.Kept, mine.Easier, mine.Wish);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(int year, int version, string action,
        string? kept, string? easier, string? wish, CancellationToken ct) {
        if (!ModelState.IsValid || action is not ("remove" or "share")) return BadRequest();
        var input = new PactThoughts(kept ?? "", easier ?? "", wish ?? "");
        if (await reviews.SaveAsync(Me, year, version, input, action == "remove", ct)) {
            TempData["PactNotice"] = action == "remove" ? "已收回你写的回顾。" : "已分享给对方。";
            return RedirectToPage(new { year });
        }
        var page = await OnGetAsync(year, ct);
        if (page is not PageResult) return page;
        if ((Mine?.Version ?? 0) != version) {
            Error = "回顾刚刚有变化，请核对下面的最新内容。";
        } else {
            Input = input;
            Error = "至少写下一句心里话，每一栏最多 500 个字。";
        }
        return page;
    }
}
