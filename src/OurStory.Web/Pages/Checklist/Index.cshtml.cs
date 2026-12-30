// Licensed under the MIT License.
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Core.Time;
using OurStory.Services.Storage;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages.Checklist;

[RequestSizeLimit(22 * 1024 * 1024)]
public sealed class IndexModel(CoupleChecklist checklist, SiteClock clock, StoryShelf shelf) : PageModel {
    public List<ShelfLink> Links { get; private set; } = [];
    public Dictionary<int, ChecklistPlanLink>? PlanLinks { get; private set; }
    public const int PageSize = 25;
    public DateOnly Today => clock.Today;
    public int Me => User.UserId()!.Value;
    public List<ChecklistRow> Entries { get; private set; } = [];
    public int Total { get; private set; }
    public int Done { get; private set; }
    public int PageCount { get; private set; }
    public int Offset => (Number - 1) * PageSize;
    public string Filter { get; private set; } = "all";
    public int Number { get; private set; }
    public string Search { get; private set; } = "";
    public bool CanMove => Filter == "all" && Search.Length == 0;
    public string? Notice { get; private set; }
    public string? Unsent { get; private set; }
    public string? Batch { get; private set; }
    public int? Selected { get; private set; }
    public string UrlFor(string filter, int page = 1, string? search = null) =>
        Url.Page("/Checklist/Index", new { view = filter == "all" ? null : filter,
            p = page > 1 ? (int?)page : null, q = string.IsNullOrWhiteSpace(search) ? null : search })!;

    public async Task<IActionResult> OnGetAsync(string? view, int p, string? q, int? focus, CancellationToken ct) {
        Notice = TempData["ChecklistNotice"] as string;
        return await ShowAsync(view, p, q, focus, ct);
    }

    private async Task<IActionResult> ShowAsync(string? view, int p, string? q, int? focus, CancellationToken ct) {
        if (!await checklist.AllowedAsync(Me, ct)) return Forbid();
        Filter = view is "open" or "done" or "trash" ? view : "all";
        Search = q?.Trim() ?? "";
        if (Search.Length > 100) return BadRequest();
        var trash = Filter == "trash";
        var rows = await checklist.RowsAsync(Me, trash, ct);
        if (trash) (Done, Total) = await checklist.ProgressAsync(Me, ct);
        else {
            Total = rows.Count;
            Done = rows.Count(i => i.Done);
        }
        var filtered = rows.Where(i => (Filter != "open" || !i.Done) && (Filter != "done" || i.Done)
            && (i.Title.Contains(Search, StringComparison.OrdinalIgnoreCase) ||
                i.Note.Contains(Search, StringComparison.OrdinalIgnoreCase))).ToList();
        PageCount = Math.Max(1, (filtered.Count + PageSize - 1) / PageSize);
        var position = focus == null ? -1 : filtered.FindIndex(i => i.Id == focus);
        if (position >= 0) Selected = focus;
        Number = position >= 0 ? position / PageSize + 1 : Math.Clamp(p, 1, PageCount);
        Entries = filtered.Skip(Offset).Take(PageSize).ToList();
        if (!trash && Entries.Count > 0) {
            var ids = Entries.Select(i => i.Id).ToArray();
            Links = await shelf.ByChecklistAsync(Me, ids, ct);
            PlanLinks = await checklist.PlansAsync(Me, ids, ct);
        }
        return Page();
    }

    public async Task<IActionResult> OnPostUnlinkAsync(int item, int diary, CancellationToken ct) {
        if (!await shelf.LinkAsync(Me, item, diary, true, ct)) return NotFound();
        TempData["ChecklistNotice"] = "已解除关联，日记仍然保留。";
        return Redirect($"/checklist?focus={item}#item-{item}");
    }

    public async Task<IActionResult> OnGetPhotoAsync(int id, int v, CancellationToken ct) {
        var bytes = await checklist.PhotoAsync(Me, id, v, ct);
        return bytes == null ? NotFound() : File(bytes, "image/webp");
    }

    public async Task<IActionResult> OnPostAddAsync(string? title, string? batch, CancellationToken ct) {
        if (!await checklist.AllowedAsync(Me, ct)) return Forbid();
        IEnumerable<ChecklistLine> lines = batch == null ? [new ChecklistLine(title ?? "")] : CoupleChecklist.ParseLines(batch);
        var change = await checklist.AddAsync(Me, lines, ct);
        if (change.Saved) return Back(change);
        Unsent = title;
        Batch = batch;
        Notice = change.Message;
        return await ShowAsync(null, 1, null, null, ct);
    }

    public async Task<IActionResult> OnPostChangeAsync(int id, int version, string action, string? view,
        int p, string? q, string? title, string? note, DateOnly? completedOn, IFormFile? upload,
        bool removePhoto, CancellationToken ct) {
        if (!await checklist.AllowedAsync(Me, ct)) return Forbid();
        if (!ModelState.IsValid || q?.Length > 100) return BadRequest();
        ChecklistEdit? edit = null;
        if (action == "edit") {
            byte[]? picture = null;
            if (upload != null) {
                if (upload.Length is > 0 and <= 20 * 1024 * 1024) {
                    await using var input = upload.OpenReadStream();
                    picture = await FamilyCopy.CreateAsync(input, ct);
                }
                if (picture == null) Notice = "照片未能读取，原来的内容没变。请用 20 MB 以内的 JPG、PNG 或 WebP。";
            }
            edit = new ChecklistEdit(title ?? "", note ?? "", completedOn, picture, removePhoto);
        }
        var result = Notice == null ? await checklist.ChangeAsync(Me, id, version, action, edit, ct) : new ChecklistChange(Notice);
        if (!result.Saved && edit != null) {
            Notice = result.Message;
            Unsent = edit.Title + "\n" + edit.Note + (completedOn.HasValue ? $"\n{completedOn:yyyy-MM-dd}" : "");
            return await ShowAsync(view, p, q, id, ct);
        }
        return action == "restore" && result.Saved ? Back(result) : Back(result, view, p, q);
    }

    private RedirectToPageResult Back(ChecklistChange change, string? view = null, int p = 1, string? q = null) {
        TempData["ChecklistNotice"] = change.Message;
        return RedirectToPage(new { view, p = p > 1 ? (int?)p : null, q, focus = change.Focus });
    }
}
