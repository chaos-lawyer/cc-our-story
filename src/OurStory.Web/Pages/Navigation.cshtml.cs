// Licensed under the MIT License.
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Core;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages;

/// <summary>无脚本时也能访问完整目录，沿用与弹层相同的账号、版本和校验。</summary>
[Authorize, ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class NavigationModel(NavigationPreferences preferences) : PageModel {
    public NavigationSnapshot Choices { get; private set; } = null!;
    [TempData] public string? NavigationNotice { get; set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct) {
        if (User.Role() is not (UserRole.Boy or UserRole.Girl) || User.UserId() is not int viewer || viewer <= 0) return Forbid();
        Choices = await preferences.ReadAsync(viewer, ct);
        HttpContext.Items[typeof(NavigationSnapshot)] = Choices;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync([FromForm] string area, [FromForm] string[] slots,
        [FromForm] int? version, CancellationToken ct) {
        if (User.Role() is not (UserRole.Boy or UserRole.Girl) || User.UserId() is not int viewer || viewer <= 0) return Forbid();
        if (!ModelState.IsValid || version is not int current || slots.Length !=
            (area == "home" ? SiteNavigation.HomeLimit : SiteNavigation.DesktopLimit)) return BadRequest();

        var keys = slots.Where(key => key != "none").ToArray();
        if (!NavigationPreferences.IsValid(area, keys, current)) {
            NavigationNotice = "请选择不同的入口，同一项只需放一次。";
        } else {
            var result = await preferences.SaveAsync(viewer, area, keys, current, ct);
            NavigationNotice = result.Saved ? "已保存，所有设备都会使用这份设置。" : "另一台设备已修改，已载入最新选择。请核对后再调整。";
        }
        return RedirectToPage();
    }
}
