// Licensed under the MIT License.
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Core.Time;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages;

[Authorize]
public sealed class AppearanceModel(SkinLibrary skins, SiteClock clock) : PageModel {
    public List<SkinChoice> Choices { get; private set; } = [];
    public SkinPreferences Prefs { get; private set; } = new();
    public string Today { get; private set; } = "";
    public bool Unavailable { get; private set; }
    [TempData] public string? Notice { get; set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct) {
        if (User.UserId() is not int viewer) return NotFound();
        Choices = await skins.Choices(viewer,ct);
        Prefs = await skins.Read(viewer,ct);
        Unavailable = (Prefs.Mode == "fixed" && Choices.All(c => c.Id != Prefs.Fixed)) ||
            Prefs.Rules.Values.Any(id => id != "off" && Choices.All(c => c.Id != id));
        string? today = Prefs.Resolve(clock.Today, Choices.Select(c => c.Id));
        Today = Choices.FirstOrDefault(c => c.Id == today)?.Label ?? "小窝原色";
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string? scope, string mode, string level, string fixedSkin, bool keepFestivalAuto, bool extendSpring, int version, CancellationToken ct) {
        if (User.UserId() is not int viewer) return NotFound();
        var normalizedScope = string.IsNullOrEmpty(scope) ? "all" : scope;
        var prefs = new SkinPreferences {
            Scope = normalizedScope,
            Mode = mode,
            Level = level,
            Fixed = fixedSkin,
            KeepFestivalAuto = keepFestivalAuto,
            ExtendSpring = extendSpring,
            Version = version
        };
        try {
            if (!ModelState.IsValid) throw new InvalidDataException("请选择装扮和使用方式。");
            foreach (var id in ChineseAlmanac.FestivalNames.Keys) {
                string choice = Request.Form["rule-" + id].ToString();
                if (choice.Length > 0) prefs.Rules[id] = choice;
                if (!int.TryParse(Request.Form["order-" + id], out var order)) throw new InvalidDataException("请填写节日顺序。");
                if (order != 50) prefs.Priorities[id] = order;
            }
            await skins.Save(viewer,prefs,ct);
            Notice = normalizedScope == "all" ? "装扮已保存，已对所有人生效。" : "装扮已保存，仅改变你的页面。";
        } catch (InvalidDataException e) {
            Notice = e.Message;
        }
        return RedirectToPage();
    }
}
