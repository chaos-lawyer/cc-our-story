// Licensed under the MIT License.
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Core.Models;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Services.Settings;
using OurStory.Web.Infrastructure;
using System.Globalization;

namespace OurStory.Web.Pages;

[Authorize]
public sealed class WelcomeModel(ISettingsService settings, OurStoryDbContext db, SiteClock clock, Mailbox box) : PageModel {
    private bool Boy => User.Role() == UserRole.Boy;
    private int Me => User.UserId()!.Value;
    public DateOnly Today => clock.Today;
    public bool HasStart { get; private set; }
    [BindProperty] public string? Nickname { get; set; }
    [BindProperty] public string? Sentence { get; set; }
    [BindProperty] public string? Greeting { get; set; }
    [BindProperty] public DateOnly? FirstDay { get; set; }
    [BindProperty] public TimeOnly? FirstTime { get; set; }

    public async Task OnGetAsync(CancellationToken ct) {
        var site = await settings.GetAsync(ct);
        HasStart = site.LoveStartedAt != default;
        Nickname = site.RoleName(User.Role());
        Sentence = Boy ? site.BoySentence : site.GirlSentence;
    }

    public async Task<IActionResult> OnPostSkipAsync(CancellationToken ct) {
        await settings.SetRawAsync($"home.intro.{Me}", "1", ct);
        return Redirect("/");
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken ct) {
        HasStart = (await settings.GetAsync(ct)).LoveStartedAt != default;
        if (Nickname?.Trim() is not { Length: > 0 and <= 32 } name || name.Any(char.IsControl)
            || Sentence?.Length > 60 || Greeting?.Length > 500 || FirstDay > Today || FirstDay?.Year < 1900) {
            ModelState.AddModelError("", "请检查称呼、短句和相恋日期。");
        }
        if (!ModelState.IsValid) return Page();
        var partner = await box.PartnerAsync(Me, ct);
        if (!string.IsNullOrWhiteSpace(Greeting) && !partner.HasValue) return Forbid();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (FirstDay is {} day && await settings.GetRawAsync(SettingKeys.LoveStartedAt, ct) == "") {
            var start = day.ToDateTime(FirstTime ?? TimeOnly.MinValue);
            await settings.SetRawAsync(SettingKeys.LoveStartedAt, start.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), ct);
        }
        await settings.SetRawAsync(Boy ? SettingKeys.BoyName : SettingKeys.GirlName, Nickname!.Trim(), ct);
        if (!string.IsNullOrWhiteSpace(Sentence))
            await settings.SetRawAsync(Boy ? SettingKeys.BoySentence : SettingKeys.GirlSentence, Sentence.Trim(), ct);
        if (!string.IsNullOrWhiteSpace(Greeting))
            db.Add(new LoveNote { SenderId = Me, RecipientId = partner!.Value, Body = Greeting.Trim(), OpenOn = Today, SentAt = SiteClock.UtcNow });
        await settings.SetRawAsync($"home.intro.{Me}", "1", ct);
        await tx.CommitAsync(ct);
        if (!string.IsNullOrWhiteSpace(Greeting)) box.Notify(partner!.Value);
        return Redirect("/");
    }
}
