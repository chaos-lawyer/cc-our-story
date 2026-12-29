// Copyright (c) 2026 Keeleycenc.
// Licensed under the MIT License.
// See LICENSE file in the project root for full license information.

using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Text;
using OurStory.Core.Time;
using OurStory.Services.Moments;
using OurStory.Web.Infrastructure;
using System.ComponentModel.DataAnnotations;

namespace OurStory.Web.Areas.Admin.Pages.Moments;

/// <summary>
/// 表示 EditModel
/// </summary>
public class EditModel(IMomentService moments, SiteClock clock, EditorDrafts drafts) : PageModel {
    [BindProperty] public Guid DraftId { get; set; } = Guid.NewGuid();
    [BindProperty] public int DraftRevision { get; set; }
    [BindProperty] public long? SourceVersion { get; set; }
    public bool Conflict { get; private set; }
    public bool HasPhotos { get; private set; }

    /// <summary>
    /// 执行 Input 操作
    /// </summary>
    [BindProperty]
    public InputModel Input { get; set; } = new();

    /// <summary>
    /// 获取或设置 MomentId
    /// </summary>
    public int? MomentId { get; private set; }

    /// <summary>
    /// 获取或设置 Slug
    /// </summary>
    public string? Slug { get; private set; }

    /// <summary>
    /// 获取 IsNew
    /// </summary>
    public bool IsNew => MomentId is null;

    public bool CanPickSynology { get; private set; } = true;

    /// <summary>
    /// 处理 GET 请求
    /// </summary>
    public async Task<IActionResult> OnGetAsync(int? id, Guid? resume, CancellationToken cancellationToken) {
        if (id is null) {
            Input = new InputModel { MomentDate = clock.LocalNow };
            return await RestoreAsync(resume, cancellationToken);
        }

        var moment = await moments.GetByIdAsync(id.Value, cancellationToken, User.UserId());
        if (moment is null) {
            return NotFound();
        }

        CanPickSynology = moment.AuthorId == User.UserId();
        if (!CanPickSynology && SynologyPictures.HasPhotos(moment)) {
            TempData["Flash"] = "含群晖照片的记录只能由原作者编辑。";
            return Redirect($"/moments/{moment.Slug}");
        }

        MomentId = moment.Id;
        SourceVersion = moment.UpdatedAt.ToUnixTimeMilliseconds();
        HasPhotos = SynologyPictures.HasPhotos(moment);
        Slug = moment.Slug;
        Input = new InputModel {
            Title = moment.Title,
            Slug = moment.Slug,
            Content = moment.Content,
            Summary = moment.Summary,
            // 首图自动封面保持留空，删除正文首图时同步撤回授权。
            CoverUrl = SynologyPictures.IsPhoto(moment.CoverUrl) && moment.CoverUrl == HtmlText.FirstImage(moment.ContentHtml)
                ? null : moment.CoverUrl,
            Mood = moment.Mood,
            IsTrip = moment.IsTrip,
            Location = moment.Location,
            MomentDate = clock.ToLocal(moment.MomentDate),
            Password = moment.Password,
            Status = moment.Status,
            AllowComment = moment.AllowComment
        };

        return await RestoreAsync(resume, cancellationToken);
    }

    private async Task<IActionResult> RestoreAsync(Guid? resume, CancellationToken ct) {
        if (resume == null) return Page();
        if (!CanPickSynology || User.UserId() is not { } userId ||
            await drafts.ResumeAsync(userId, resume.Value, MomentId, ct) is not { } copy) return NotFound();
        DraftId = resume.Value;
        DraftRevision = copy.Revision;
        Input = copy.Input;
        Conflict = SourceVersion != copy.Version;
        SourceVersion = copy.Version;
        if (Conflict) ModelState.AddModelError("", "原记录已更新，已暂停保存。请复制需要的改动，再打开最新记录。");
        return Page();
    }

    public async Task<IActionResult> OnPostAutosaveAsync(int? id, CancellationToken ct) {
        if (User.UserId() is not { } userId) return Unauthorized();
        // 允许尚未输入标题、正文的副本，格式错误的日期、版本等不能静默替换。
        if (ModelState.Any(pair => pair.Value?.Errors.Count > 0 &&
                pair.Key is not ("Input.Title" or "Input.Content")) ||
            Input.Title?.Length > 180 || Input.Content?.Length > 1_000_000) return BadRequest();
        try {
            var revision = await drafts.SaveAsync(userId, DraftId, DraftRevision, id, SourceVersion, Input, ct);
            return new JsonResult(new { revision });
        } catch (DbUpdateConcurrencyException) {
            return StatusCode(409);
        } catch (DbUpdateException ex) when (ex.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 19 }) {
            return StatusCode(409);
        }
    }

    /// <summary>
    /// 处理 Async(int?, CancellationToken) 的 POST 请求
    /// </summary>
    public async Task<IActionResult> OnPostAsync(int? id, CancellationToken cancellationToken) {
        MomentId = id;
        if (id is { } existingId) {
            var moment = await moments.GetByIdAsync(existingId, cancellationToken, User.UserId());
            if (moment is null) {
                return NotFound();
            }
            CanPickSynology = moment.AuthorId == User.UserId();
            Slug = moment.Slug;
            HasPhotos = SynologyPictures.HasPhotos(moment);
            if (!SynologyPictures.CanManage(moment, User.UserId())) return NotFound();
            if (SourceVersion != moment.UpdatedAt.ToUnixTimeMilliseconds()) {
                Conflict = true;
                ModelState.AddModelError("", "原记录已更新，请复制需要的改动，再打开最新记录。");
            }
        }

        if (!ModelState.IsValid) {
            return Page();
        }

        try {
            return await SaveAsync(id, cancellationToken);
        } catch (PhotoSelectionException ex) {
            ModelState.AddModelError(string.Empty, ex.Message);
        } catch (DbUpdateConcurrencyException) {
            Conflict = true;
            ModelState.AddModelError(string.Empty, "记录或副本已变更，请先复制需要的改动，再打开最新记录。");
        }
        return Page();
    }

    private async Task<IActionResult> SaveAsync(int? id, CancellationToken cancellationToken) {
        var model = new MomentEditModel {
            EditorId = User.UserId(),
            EditorDraftId = DraftId,
            DraftRevision = DraftRevision,
            SourceVersion = SourceVersion,
            Title = Input.Title,
            Slug = Input.Slug,
            Content = Input.Content,
            Summary = Input.Summary,
            CoverUrl = Input.CoverUrl,
            Mood = Input.Mood,
            IsTrip = Input.IsTrip,
            Location = Input.Location,
            MomentDate = Input.MomentDate,
            Password = Input.Password,
            Status = Input.Status,
            AllowComment = Input.AllowComment
        };

        if (id is null) {
            var authorId = User.UserId() ?? 0;
            _ = await moments.CreateAsync(model, authorId, cancellationToken);
            TempData["Flash"] = "记录已经保存好了，快去看看吧。";
            return Redirect("/admin/moments");
        }

        if (!await moments.UpdateAsync(id.Value, model, cancellationToken)) {
            return NotFound();
        }

        TempData["Flash"] = "改动已经保存。";
        return Redirect("/admin/moments");
    }

    /// <summary>
    /// 表示 InputModel
    /// </summary>
    public class InputModel {
        public bool IsTrip { get; set; }

        /// <summary>
        /// 获取或设置 Title
        /// </summary>
        [Required(ErrorMessage = "标题不能为空")]
        [StringLength(180)]
        public string Title { get; set; } = string.Empty;

        /// <summary>
        /// 获取或设置 Slug
        /// </summary>
        [StringLength(80)]
        public string? Slug { get; set; }

        /// <summary>
        /// 获取或设置 Content
        /// </summary>
        public string Content { get; set; } = string.Empty;

        /// <summary>
        /// 获取或设置 Summary
        /// </summary>
        [StringLength(400)]
        public string? Summary { get; set; }

        /// <summary>
        /// 获取或设置 CoverUrl
        /// </summary>
        [StringLength(500)]
        public string? CoverUrl { get; set; }

        /// <summary>
        /// 获取或设置 Mood
        /// </summary>
        [StringLength(32)]
        public string? Mood { get; set; }

        /// <summary>
        /// 获取或设置 Location
        /// </summary>
        [StringLength(120)]
        public string? Location { get; set; }

        /// <summary>
        /// 获取或设置 MomentDate
        /// </summary>
        /// <remarks>
        /// 点点滴滴和纪念日都只记录发生日期，使用同一套日期控件。
        /// </remarks>
        [DataType(DataType.Date)]
        [DisplayFormat(DataFormatString = "{0:yyyy-MM-dd}", ApplyFormatInEditMode = true)]
        public DateTime MomentDate { get; set; } = DateTime.Now;

        /// <summary>
        /// 获取或设置 Password
        /// </summary>
        [StringLength(128)]
        public string? Password { get; set; }

        /// <summary>
        /// 获取或设置 Status
        /// </summary>
        public MomentStatus Status { get; set; } = MomentStatus.Published;

        /// <summary>
        /// 获取或设置 AllowComment
        /// </summary>
        public bool AllowComment { get; set; } = true;
    }
}
