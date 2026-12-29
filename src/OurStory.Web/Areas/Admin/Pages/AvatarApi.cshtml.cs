// Licensed under the MIT License.
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Areas.Admin.Pages;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[RequestSizeLimit(4 * 1024 * 1024)]
public sealed class AvatarApiModel(AccountAvatars avatars) : PageModel {
    public IActionResult OnGet() => NotFound();

    public async Task<IActionResult> OnPostSaveAsync([FromForm] IFormFile? avatar, CancellationToken ct) {
        if (User.UserId() is not { } userId) {
            return NotFound();
        }

        try {
            var crop = await ImageUpload.ReadAsync(avatar, AvatarImages.MaxCropBytes, ct);
            var url = await avatars.SaveAsync(userId, crop, ct);
            return url is null ? NotFound() : new JsonResult(new { url });
        } catch (InvalidDataException ex) {
            return BadRequest(new { error = ex.Message });
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            return StatusCode(500, new { error = "头像保存失败，请检查网站数据目录的权限和剩余空间。" });
        }
    }

    public async Task<IActionResult> OnPostLinkAsync([FromForm] string? url, [FromForm] bool reset, CancellationToken ct) {
        if (User.UserId() is not { } userId) {
            return NotFound();
        }
        try {
            if (!reset && string.IsNullOrWhiteSpace(url)) {
                throw new InvalidDataException("请填写图片地址，或选择恢复文字头像。");
            }
            if (!await avatars.SetLinkAsync(userId, reset ? string.Empty : url!.Trim(), ct)) {
                return NotFound();
            }
            TempData["Flash"] = reset ? "已恢复文字头像。" : "已更新头像地址。";
        } catch (InvalidDataException ex) {
            TempData["Flash"] = ex.Message;
        }
        return Redirect("/admin/account#avatar");
    }
}
