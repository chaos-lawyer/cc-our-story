// Licensed under the MIT License.
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OurStory.Core.Time;
using OurStory.Web.Infrastructure.Backups;

namespace OurStory.Web.Areas.Admin.Pages;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class BackupsModel(SiteBackups backups, SiteClock clock, ILogger<BackupsModel> logger) : PageModel {
    public IReadOnlyList<BackupSummary> Records { get; private set; } = [];
    public string? Error { get; private set; }
    public bool Busy => backups.Busy;

    public void OnGet() {
        try {
            Records = backups.History();
            Error = backups.Warning;
        } catch (Exception ex) {
            logger.LogError(ex, "读取站点备份记录失败。");
            Error = "暂时无法读取备份记录，请检查备份目录和服务日志。";
        }
        if (Busy) Response.Headers["Refresh"] = "5";
    }

    public IActionResult OnPost() {
        TempData["Flash"] = backups.RequestManual() ? "备份已加入队列，可以离开此页。" : "备份正在进行中，请稍候。";
        return RedirectToPage();
    }

    public string LocalTime(BackupSummary record) => clock.ToLocal(record.CreatedAt).ToString("yyyy-MM-dd HH:mm:ss");

    public static string Kind(BackupSummary record) => record.Name.Split('-')[0] switch {
        "upgrade" => "升级前",
        "manual" => "手动",
        _ => "每日"
    };
}
