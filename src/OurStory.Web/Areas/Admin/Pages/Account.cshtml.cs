// Copyright (c) 2026 Keeleycenc.
// Licensed under the MIT License.
// See LICENSE file in the project root for full license information.

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Core.Models;
using OurStory.Services.Accounts;
using OurStory.Services.Settings;
using OurStory.Web.Infrastructure;
using System.ComponentModel.DataAnnotations;

namespace OurStory.Web.Areas.Admin.Pages;

public class AccountModel(IUserService users, ISettingsService settings) : PageModel {
    public IReadOnlyList<User> Accounts { get; private set; } = [];
    public string? Nickname { get; private set; }
    public string? NicknameError { get; private set; }
    public string? NewUserName { get; private set; }
    public string? UserNameError { get; private set; }
    public string? PasswordError { get; private set; }

    // 三个表单独立提交。仅在对应处理方法中绑定和验证该表单的字段。
    public PasswordInput Password { get; } = new();

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        await LoadAsync(cancellationToken) is null ? NotFound() : Page();

    public async Task<IActionResult> OnPostWeatherAsync([FromServices] WeatherPreferences weather,
        [FromForm] int? weatherVersion, [FromForm] string? city, [FromForm] bool suggest,
        [FromForm] bool effects, [FromForm] bool reduceMotion, [FromForm] string? customName,
        [FromForm] string? system, [FromForm] decimal? longitude, [FromForm] decimal? latitude, CancellationToken ct) {
        if (User.UserId() is not int user || User.Role() is not (UserRole.Boy or UserRole.Girl)) return Unauthorized();
        if (weatherVersion == null) return BadRequest();
        var custom = city == "custom";
        var point = custom ? WeatherPoint.From(longitude, latitude, system) : null;
        var selected = custom ? customName?.Trim() : city;
        if (custom && (point == null || string.IsNullOrWhiteSpace(selected) || system is not ("gcj02" or "world"))) {
            TempData["Flash"] = "请补全自定义城市名、坐标系和中心点。";
        } else if (effects && selected == null) {
            TempData["Flash"] = "首页雨雪需要常用城市。请选择城市，或取消勾选首页雨雪。";
        } else {
            try {
                var choices = new WeatherChoices(selected, suggest, effects, reduceMotion, weatherVersion.Value,
                    point, custom ? system : null);
                TempData["Flash"] = await weather.SaveAsync(user, choices, ct)
                    ? "天气与动效已保存。" : "另一台设备已经更新了偏好，请核对后再保存。";
            } catch (ArgumentException) {
                TempData["Flash"] = "请检查城市名和坐标。自定义名称不能与列表里的城市重名。";
            }
        }
        return Redirect("/admin/account#weather");
    }

    public async Task<IActionResult> OnPostNicknameAsync([FromForm] string? nickname, CancellationToken ct) {
        var me = await LoadAsync(ct);
        if (me is null) {
            return NotFound();
        }

        Nickname = nickname?.Trim() ?? string.Empty;
        if (Nickname.Length is < 1 or > 32 || Nickname.Any(char.IsControl)) {
            NicknameError = "昵称需要 1 至 32 个字符，请勿使用换行或制表符。";
            return Page();
        }

        var key = me.Role == UserRole.Boy ? SettingKeys.BoyName : SettingKeys.GirlName;
        await settings.SetRawAsync(key, Nickname, ct);
        TempData["Flash"] = "显示昵称已更新。";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostUserNameAsync([FromForm] string? newUserName,
        [FromForm] string? currentPassword, CancellationToken ct) {
        var me = await LoadAsync(ct);
        if (me is null || User.SessionVersion() is not { } version) {
            return NotFound();
        }

        NewUserName = newUserName?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(currentPassword)) {
            UserNameError = "请输入当前站点口令。";
            return Page();
        }

        var result = await users.ChangeUserNameAsync(me.Id, version, currentPassword, NewUserName, ct);
        if (result == ChangeUserNameResult.Success) {
            return await RequireLoginAsync("登录名已更改，所有设备上的旧登录已失效。请使用新登录名和原口令登录。");
        }
        if (result == ChangeUserNameResult.StaleSession) {
            return await RequireLoginAsync("账号信息已变化，请重新登录。");
        }

        UserNameError = result switch {
            ChangeUserNameResult.IncorrectPassword => "当前站点口令不对。",
            ChangeUserNameResult.NameTaken => "这个登录名已被使用，请换一个。",
            ChangeUserNameResult.Unchanged => "新登录名与当前登录名相同，英文字母不区分大小写。",
            _ => "登录名需要 1 至 32 个字符，不能含空白或不可见字符，也不能以短横线开头。"
        };
        return Page();
    }

    public async Task<IActionResult> OnPostPasswordAsync([FromForm(Name = nameof(Password))] PasswordInput input,
        CancellationToken cancellationToken) {
        var me = await LoadAsync(cancellationToken);
        if (me is null) {
            return NotFound();
        }

        if (!ModelState.IsValid) {
            PasswordError = string.Join("；", ModelState.Values.SelectMany(state => state.Errors).Select(error => error.ErrorMessage));
            return Page();
        }

        if (input.NewPassword != input.ConfirmPassword) {
            PasswordError = "两次输入的新口令不一样。";
            return Page();
        }

        if (!await users.ChangePasswordAsync(me.Id, input.CurrentPassword, input.NewPassword, cancellationToken)) {
            PasswordError = "当前口令不对。";
            return Page();
        }

        return await RequireLoginAsync("口令已更改，所有设备上的旧登录已失效。请使用新口令登录。");
    }

    private async Task<IActionResult> RequireLoginAsync(string notice) {
        await HttpContext.SignOutAsync();
        TempData["LoginNotice"] = notice;
        return Redirect("/login?returnUrl=%2Fadmin%2Faccount");
    }

    private async Task<User?> LoadAsync(CancellationToken cancellationToken) {
        Accounts = await users.ListAsync(cancellationToken);

        var id = User.UserId();
        return Accounts.FirstOrDefault(user => user.Id == id && user.IsActive &&
            user.Role is UserRole.Boy or UserRole.Girl && user.Role == User.Role());
    }

    /// <summary>
    /// 表示 PasswordInput
    /// </summary>
    public class PasswordInput {
        /// <summary>
        /// 获取或设置 CurrentPassword
        /// </summary>
        [Required(ErrorMessage = "请输入当前口令")]
        public string CurrentPassword { get; set; } = string.Empty;

        /// <summary>
        /// 获取或设置 NewPassword
        /// </summary>
        [Required(ErrorMessage = "请输入新口令")]
        [StringLength(128, MinimumLength = 8, ErrorMessage = "新口令至少 8 位")]
        public string NewPassword { get; set; } = string.Empty;

        /// <summary>
        /// 获取或设置 ConfirmPassword
        /// </summary>
        [Required(ErrorMessage = "请再输入一次新口令")]
        public string ConfirmPassword { get; set; } = string.Empty;
    }
}
