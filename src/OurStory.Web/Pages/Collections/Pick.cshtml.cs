// Licensed under the MIT License.
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Entities;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages.Collections;

/// <summary>在故事集与清单中复用同一个日记选择页。</summary>
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PickModel(StoryShelf shelf) : PageModel {
    public StoryCollection? Album { get; private set; }
    public ChecklistItem? Check { get; private set; }
    public ShelfPage Results { get; private set; } = null!;
    public HashSet<string> Selected { get; private set; } = [];
    public string Kind { get; private set; } = "diary";
    public string? Term { get; private set; }
    public bool All { get; private set; }
    public bool Range => Album?.StartDate != null || Album?.EndDate != null;
    // 临时勾选只保留不可直接读取的标识，避免把相片路径、查找词放进浏览器存储。
    public string? DraftKey(string key) => Kind != "photo" ? null : Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            $"{User.UserId()}:{Album!.Id}:{Results.Page}:{All}:{Term?.Length ?? 0}:{Term}:{key}")));
    public string Back => Album != null ? $"/collections/{Album.Id}" : $"/checklist?focus={Check!.Id}#item-{Check.Id}";
    public string Go(string kind, int p = 1) => Url.Page("./Pick", new { id = Album?.Id, item = Check?.Id, kind, q = Term, all = All, p })!;

    public async Task<IActionResult> OnGetAsync([FromRoute] int? id, int? item, string? kind, string? q, bool all,
        int p, CancellationToken ct) {
        if (User.UserId() is not int me || !ModelState.IsValid || q?.Length > 100) return BadRequest();
        if (id is int key) {
            Album = await shelf.Albums(me).AsNoTracking().SingleOrDefaultAsync(c => c.Id == key, ct);
            if (Album == null) return NotFound();
            Kind = kind ?? "diary";
            if (Kind is not ("diary" or "photo" or "date" or "check")) return BadRequest();
            Selected = await shelf.SelectedKeysAsync(me, key, ct);
        } else if (item is int todo) {
            Check = await shelf.Checks(me).AsNoTracking().SingleOrDefaultAsync(c => c.Id == todo, ct);
            if (Check == null) return NotFound();
            Selected = (await shelf.ByChecklistAsync(me, [todo], ct)).Select(l => $"diary:{l.DiaryId}:").ToHashSet();
        } else return NotFound();
        Term = q;
        All = all;
        Results = await shelf.ChoicesAsync(me, Kind, q, p, all ? null : Album?.StartDate, all ? null : Album?.EndDate, ct);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync([FromRoute] int? id, int? item, string kind, string? q, bool all,
        int p, int version, string[] picked, CancellationToken ct) {
        if (User.UserId() is not int me || !ModelState.IsValid || q?.Length > 100) return BadRequest();
        if (id is int key) {
            if (await shelf.AddAsync(me, key, version, kind, q, p, all, picked, ct)) {
                TempData["CollectionNotice"] = $"已加入 {picked.Distinct().Count()} 项回忆。";
                return Redirect($"/collections/{key}");
            }
        } else if (item is int check && picked.Length == 1 && picked[0].Split(':') is ["diary", var number, ""] &&
            int.TryParse(number, out var diary) && await shelf.LinkAsync(me, check, diary, false, ct)) {
            TempData["ChecklistNotice"] = "已关联日记。";
            return Redirect($"/checklist?focus={check}#item-{check}");
        }
        TempData["PickNotice"] = picked.Length == 0 ? "请先选择一项回忆。" : "内容已变更或选择超过 200 项，请重新选择。";
        return RedirectToPage(new { id, item, kind, q, all, p });
    }
}
