// Licensed under the MIT License.
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages;

[Authorize]
public sealed class NoticeModel(NotificationLinks links) : PageModel {
    public string? Note { get; private set; }
    public IActionResult OnGet(string token) {
        if (User.UserId() is not { } userId) return Challenge();
        var target = links.Open(userId, token);
        if (target == null) return Page();
        if (target.Note is null) return LocalRedirect(Url.IsLocalUrl(target.Url) ? target.Url : "/");
        Note = target.Note;
        return Page();
    }
}
