// Licensed under the MIT License.
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Entities;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Services.Storage;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages;

[Authorize, RequestSizeLimit(26 * 1024 * 1024)]
public sealed class FamilyModel(OurStoryDbContext db, Mailbox box, SiteClock clock) : PageModel {
    public int Me => User.UserId()!.Value;
    public sealed record Album(Guid Id, int CreatorId, string Title, DateTimeOffset Expires, Guid? Key, int? Days, List<int> Prints);
    public List<Album> Albums { get; private set; } = [];
    public string Local(DateTimeOffset instant) => clock.ToLocal(instant).ToString("yyyy.MM.dd HH:mm");
    [TempData] public string? Notice { get; set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken ct) {
        if (await box.PartnerAsync(Me, ct) is not int partner) return Forbid();
        Albums = await db.FamilyAlbums.ForPair(Me, partner).AsNoTracking()
            .OrderByDescending(a => a.ApprovedBy == null && a.CreatorId == partner && a.Expires > SiteClock.UtcNow)
            .ThenByDescending(a => a.Expires)
            .Select(a => new Album(a.Id, a.CreatorId, a.Title, a.Expires, a.ShareKey, a.ShareDays,
                a.Photos.OrderBy(p => p.Id).Select(p => p.Id).ToList())).ToListAsync(ct);
        return Page();
    }

    public async Task<IActionResult> OnGetPrintAsync(Guid album, int id, CancellationToken ct) {
        if (await box.PartnerAsync(Me, ct) is not int partner) return Forbid();
        var bytes = await db.FamilyAlbums.ForPair(Me, partner).Where(a => a.Id == album)
            .SelectMany(a => a.Photos).Where(p => p.Id == id)
            .Select(p => p.Content).SingleOrDefaultAsync(ct);
        return bytes == null ? NotFound() : File(bytes, "image/webp");
    }

    public async Task<IActionResult> OnPostAsync(string? title, int days, List<IFormFile> photos, CancellationToken ct) {
        if (await box.PartnerAsync(Me, ct) is not int partner) return Forbid();
        if (title?.Trim() is not { Length: > 0 and <= 60 } text || days is not (1 or 7 or 30)
            || photos.Count is < 1 or > 12 || photos.Sum(p => p.Length) > 24 * 1024 * 1024)
            return Back("请填标题、选好期限，选 1 到 12 张照片，合计不超过 24 MB。");
        var album = new FamilyAlbum { CreatorId = Me, ReviewerId = partner, Title = text, ShareDays = days,
            Expires = SiteClock.UtcNow.AddDays(FamilySharing.ReviewDays) };
        foreach (var photo in photos) {
            await using var stream = photo.OpenReadStream();
            var bytes = await FamilyCopy.CreateAsync(stream, ct);
            if (bytes == null) return Back("有照片没法读取，请选 JPG、PNG 或 WebP。这次没有保存任何副本。");
            album.Photos.Add(new FamilyPrint { Content = bytes });
        }
        db.Add(album);
        await db.SaveChangesAsync(ct);
        return Back("副本已准备好。对方确认后才生成链接，从那时开始计时。");
    }

    public async Task<IActionResult> OnPostManageAsync(Guid id, string action, CancellationToken ct) {
        if (await box.PartnerAsync(Me, ct) is not int partner) return Forbid();
        var album = await db.FamilyAlbums.ForPair(Me, partner).SingleOrDefaultAsync(a => a.Id == id, ct);
        if (album == null) return NotFound();
        if (action == "revoke") {
            db.Remove(album);
        } else if (action != "approve" || !FamilySharing.Approve(album, Me, partner, SiteClock.UtcNow)) {
            return BadRequest();
        }
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Back("相册已经变动，请重新查看。"); }
        return Back(action == "approve" ? $"分享链接已生成，将于 {Local(album.Expires)} 到期。请只交给信任的人。" : "链接已关闭，本站中的这份副本已删除。");
    }

    private RedirectToPageResult Back(string text) {
        Notice = text;
        return RedirectToPage();
    }
}
