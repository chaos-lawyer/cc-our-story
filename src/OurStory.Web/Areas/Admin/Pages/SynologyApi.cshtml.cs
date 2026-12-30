// Licensed under the MIT License.
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using OurStory.Web.Infrastructure;
using OurStory.Web.Synology;
using System.Globalization;

namespace OurStory.Web.Areas.Admin.Pages;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[RequestSizeLimit(21 * 1024 * 1024)]
public sealed class SynologyApiModel(SynologyLibrary library, SynologyOptions options) : PageModel {
    public IActionResult OnGet() => NotFound();

    public Task<IActionResult> OnGetPickerAsync(CancellationToken ct) => RunAsync(async userId =>
        new JsonResult(await library.PickerStateAsync(userId, ct)));

    public Task<IActionResult> OnGetStatusAsync(CancellationToken ct) => RunAsync(async userId =>
        new JsonResult(await library.StatusAsync(userId, ct)));

    public Task<IActionResult> OnPostBindAsync([FromForm] string? account, [FromForm] string? password,
        [FromForm] string? otp, CancellationToken ct) => RunAsync(async userId => {
        if (string.IsNullOrWhiteSpace(account) || account.Length > 256 ||
            string.IsNullOrEmpty(password) || password.Length > 1024 || otp?.Length > 32) {
            return BadRequest(new { error = "请检查群晖账号、密码和验证码。" });
        }

        await library.ConnectAsync(userId, account.Trim(), password, otp, ct);
        return new JsonResult(await library.StatusAsync(userId, ct, probe: false));
    });

    public Task<IActionResult> OnPostUnbindAsync(CancellationToken ct) => RunAsync(async userId => {
        await library.UnbindAsync(userId, ct);
        return new JsonResult(await library.StatusAsync(userId, ct, probe: false));
    });

    public Task<IActionResult> OnPostForgetAsync([FromForm] string? forgetToken, CancellationToken ct) => RunAsync(async userId => {
        await library.ForgetAsync(userId, forgetToken, ct);
        return new JsonResult(new BindingStatus(null));
    });

    public Task<IActionResult> OnPostCheckAsync([FromForm] int momentId, [FromForm] int offset, CancellationToken ct) => RunAsync(async userId => {
        var report = await library.CheckAsync(userId, momentId, offset, ct);
        return report is null ? NotFound() : new JsonResult(report);
    });

    public Task<IActionResult> OnGetAlbumsAsync(bool shared, int offset, CancellationToken ct) => RunAsync(async userId =>
        new JsonResult(await library.AlbumsAsync(userId, shared, offset, ct)));

    public Task<IActionResult> OnGetPhotosAsync(long? albumId, int offset, string? date, CancellationToken ct) => RunAsync(async userId => {
        DateOnly? day = null;
        if (!string.IsNullOrEmpty(date)) {
            if (albumId.HasValue || !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var parsed)) {
                return BadRequest(new { error = "请在个人照片中选择有效日期。" });
            }
            day = parsed;
        }
        return new JsonResult(await library.PhotosAsync(userId, albumId, offset, ct, day));
    });

    public Task<IActionResult> OnGetUploadAlbumsAsync(int offset, bool diary, CancellationToken ct) => RunAsync(async userId =>
        new JsonResult(await library.UploadAlbumsAsync(userId, offset, ct, diary)));

    public Task<IActionResult> OnPostDefaultAlbumAsync([FromForm] long? albumId, [FromForm] string? scope, CancellationToken ct) =>
        RunAsync(async userId => {
            await library.SetDefaultAlbumAsync(userId, albumId, scope, ct);
            return new JsonResult(new { defaultAlbumId = albumId });
        });

    public Task<IActionResult> OnPostUploadAsync([FromForm] IFormFile? file, [FromForm] long? albumId, [FromForm] string? scope, CancellationToken ct) =>
        RunAsync(async userId => {
            if (string.IsNullOrWhiteSpace(scope)) {
                return BadRequest(new { error = "请重新打开选图窗口并确认上传账号。" });
            }
            var bytes = await ImageUpload.ReadAsync(file, AvatarImages.MaxOriginalBytes, ct);
            return new JsonResult(await library.UploadAsync(userId, bytes, albumId, ct, scope));
        });

    public Task<IActionResult> OnGetPreviewAsync(string token, CancellationToken ct) => RunAsync(async userId => {
        if (string.IsNullOrEmpty(token)) {
            return NotFound();
        }
        var image = await library.PreviewAsync(userId, token, ct);
        return image;
    });

    public Task<IActionResult> OnGetThumbAsync(string token, CancellationToken ct) => RunAsync(async userId => {
        if (string.IsNullOrEmpty(token)) {
            return NotFound();
        }
        var image = await library.ThumbAsync(userId, token, ct);
        return image;
    });

    public Task<IActionResult> OnPostSelectAsync([FromForm] string[] tokens, CancellationToken ct) => RunAsync(async userId =>
        new JsonResult(new { urls = await library.SelectAsync(userId, tokens, ct) }));

    private async Task<IActionResult> RunAsync(Func<int, Task<IActionResult>> handle) {
        if (!options.Enabled || User.UserId() is not { } userId || !await library.IsActiveAsync(userId, HttpContext.RequestAborted)) {
            return NotFound();
        }

        if (!SynologyEndpoints.IsSecure(Request)) {
            return BadRequest(new { error = "请通过 HTTPS 访问本站。" });
        }

        if (!ModelState.IsValid) {
            return BadRequest(new { error = "请求参数无效。" });
        }

        try {
            return await handle(userId);
        } catch (InvalidDataException ex) {
            return BadRequest(new { error = ex.Message });
        } catch (SynologyException ex) {
            return new JsonResult(new { error = ex.Message, ex.Expired, ex.Offline, ex.Unconfirmed }) { StatusCode = ex.Expired ? 409 : 400 };
        } catch (DbUpdateException) {
            return new JsonResult(new { error = "绑定状态发生变化，请刷新后再试。" }) { StatusCode = 409 };
        }
    }
}
