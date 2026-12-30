// Copyright (c) 2026 Keeleycenc.
// Licensed under the MIT License.
// See LICENSE file in the project root for full license information.

using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Text;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Services.Moments;
using OurStory.Web.Infrastructure;
using System.ComponentModel.DataAnnotations;
using System.Globalization;

namespace OurStory.Web.Areas.Admin.Pages.Moments;

/// <summary>
/// 表示 EditModel
/// </summary>
public class EditModel(IMomentService moments, SiteClock clock, EditorDrafts drafts, OurStoryDbContext? db = null) : PageModel {
    [BindProperty] public Guid DraftId { get; set; }
    [BindProperty] public Guid SubmissionId { get; set; }
    [BindProperty] public Guid? WriteId { get; set; }
    [BindProperty] public int? EditorId { get; set; }
    [BindProperty] public bool? ReviewedPrivate { get; set; }
    [BindProperty] public string? Intent { get; set; }
    [BindProperty] public bool ConfirmAudience { get; set; }
    [BindProperty] public bool ConfirmWithdrawal { get; set; }
    [BindProperty(SupportsGet = true, Name = "from")] public string? Origin { get; set; }
    [BindProperty(SupportsGet = true, Name = "date")] public string? OriginDate { get; set; }
    [BindProperty(SupportsGet = true, Name = "wishId")] public int? WishId { get; set; }
    [BindProperty(SupportsGet = true, Name = "item")] public int? FromChecklist { get; set; }
    [BindProperty(SupportsGet = true, Name = "project")] public int? FromProject { get; set; }
    [BindProperty(SupportsGet = true, Name = "anniversary")] public int? FromAnniversary { get; set; }
    [BindProperty(SupportsGet = true, Name = "album")] public int? FromAlbum { get; set; }
    [BindProperty(SupportsGet = true, Name = "q")] public string? PickTerm { get; set; }
    [BindProperty(SupportsGet = true, Name = "all")] public bool PickAll { get; set; }
    [BindProperty(SupportsGet = true, Name = "p")] public int PickPage { get; set; }
    public bool Published { get; private set; }
    public bool OtherCopies { get; private set; }
    private bool WantsJson => Request.Headers["X-Requested-With"] == "XMLHttpRequest";

    private DateOnly? CalendarDay => (Origin is "calendar" or "moments" or "wish" or "wedding" or "plans" or "anniversaries" or "checklist") &&
        DateOnly.TryParseExact(OriginDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
        && day.Year is >= 2 and <= 9998 ? day : null;

    public string ReturnPath => Origin switch {
        "home" => "/",
        "collection" when FromAlbum is > 0 => QueryHelpers.AddQueryString($"/collections/pick/{FromAlbum}",
            new Dictionary<string, string?> {
                ["kind"] = "photo", ["q"] = PickTerm?.Length <= 100 ? PickTerm : null,
                ["all"] = PickAll.ToString(), ["p"] = Math.Max(1, PickPage).ToString(CultureInfo.InvariantCulture)
            }),
        "wish" => "/shop/warehouse",
        "checklist" when Input.ChecklistItemId is int item => $"/checklist?focus={item}#item-{item}",
        "checklist" => "/checklist",
        "wedding" => "/wedding",
        "plans" when FromProject is > 0 => $"/plans/detail?project={FromProject}",
        "plans" => "/plans",
        "anniversaries" when FromAnniversary is > 0 => $"/anniversaries/{FromAnniversary}",
        "anniversaries" => "/anniversaries",
        "moments" when CalendarDay is { } selected => $"/moments?date={selected:yyyy-MM-dd}",
        "moments" => "/moments",
        "memories" => "/memories",
        "calendar" when CalendarDay is { } day => CalendarLinks.Day(day),
        _ => "/admin/moments"
    };
    public string ReturnLabel => Origin switch {
        "home" => "返回首页",
        "collection" when FromAlbum is > 0 => "返回挑选照片",
        "wish" => "返回我的心愿",
        "checklist" => "返回恋爱清单",
        "plans" or "wedding" => "返回一起计划",
        "anniversaries" => "返回纪念日",
        "moments" => "返回点点滴滴",
        "memories" => "返回回忆",
        "calendar" when CalendarDay.HasValue => "返回日历",
        _ => "返回日记管理"
    };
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
        if (User.UserId() is not { } userId) return Unauthorized();
        EditorId = userId;
        DraftId = Guid.NewGuid();
        SubmissionId = Guid.NewGuid();
        ReviewedPrivate = await drafts.IsPrivateAsync(cancellationToken);
        if (id is null) {
            OtherCopies = !resume.HasValue && await drafts.HasAnyAsync(userId, cancellationToken);
            Input = new InputModel {
                MomentDate = CalendarDay?.ToDateTime(TimeOnly.MinValue) ?? clock.LocalNow,
                Quick = Request.Query["quick"] == "true"
            };
            if (Origin == "collection" && db != null) {
                if (PickTerm?.Length > 100) return BadRequest();
                var album = await db.StoryCollections.AsNoTracking().Where(a => a.Id == FromAlbum &&
                    db.Users.Any(u => u.Id == userId && u.IsActive && u.CoupleRelationshipId == a.RelationshipId &&
                        u.CoupleRelationship!.IsActive))
                    .Select(a => new { a.StartDate, a.EndDate }).SingleOrDefaultAsync(cancellationToken);
                if (album == null) return NotFound();
                if (!PickAll && !resume.HasValue && (clock.Today < album.StartDate || clock.Today > album.EndDate))
                    Input.MomentDate = (album.StartDate ?? album.EndDate)!.Value.ToDateTime(TimeOnly.MinValue);
            }
            if (Origin == "checklist" && !resume.HasValue && FromChecklist is > 0 && db != null) {
                var source = await db.ChecklistItems.AsNoTracking().Where(i => i.Id == FromChecklist && i.RemovedAt == null &&
                    db.Users.Any(u => u.Id == userId && u.IsActive && u.CoupleRelationshipId == i.RelationshipId && u.CoupleRelationship!.IsActive))
                    .Select(i => new { i.Id, i.CompletedOn }).SingleOrDefaultAsync(cancellationToken);
                if (source == null) return NotFound();
                Input.ChecklistItemId = source.Id;
                if (source.CompletedOn is { } done) Input.MomentDate = done.ToDateTime(TimeOnly.MinValue);
            }
            if (Origin == "wish" && !resume.HasValue && WishId is > 0 && db != null) {
                Input.Title = await db.ShopItems.AsNoTracking().Where(i =>
                    i.Id == WishId && i.Status == ShopItemStatus.Used && (i.BuyerId == userId || i.SellerId == userId))
                    .Select(i => i.Title).SingleOrDefaultAsync(cancellationToken) ?? "";
                if (Input.Title.Length != 0) {
                    Input.ChecklistItemId = await db.WeekendRounds.Where(r => r.ShopItemId == WishId &&
                            (r.BoyId == userId || r.GirlId == userId) && db.Users.Any(u => u.Id == userId && u.IsActive &&
                                u.CoupleRelationshipId == r.RelationshipId && u.CoupleRelationship!.IsActive) &&
                            db.ChecklistItems.Any(c => c.Id == r.ChecklistItemId && c.RelationshipId == r.RelationshipId && c.RemovedAt == null))
                        .Select(r => r.ChecklistItemId).FirstOrDefaultAsync(cancellationToken);
                }
            }
            return await RestoreAsync(resume, cancellationToken);
        }

        var moment = await moments.GetByIdAsync(id.Value, cancellationToken, User.UserId());
        if (moment is null) {
            return NotFound();
        }

        CanPickSynology = moment.AuthorId == User.UserId();
        if (!CanPickSynology) {
            return Redirect($"/moments/{moment.Slug}");
        }

        Published = moment.Status == MomentStatus.Published;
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
            Weather = moment.Weather,
            Tags = moment.Tags,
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

    // 回包丢失、切换应用或同账号重新登录后，只取版本和提交回执，不把副本内容写进 URL 或浏览器存储。
    public async Task<IActionResult> OnGetCheckAsync(int? id, int owner, Guid draft, Guid submission,
        [FromServices] IAntiforgery antiforgery, CancellationToken ct) {
        if (User.UserId() is not { } userId || owner != userId) return Unauthorized();
        var receipt = await drafts.ReceiptAsync(userId, submission, id, ct);
        if (receipt != null) return await SuccessAsync(receipt, userId, ct, true);
        var version = await drafts.VersionAsync(userId, draft, id, ct);
        var moment = id.HasValue ? await moments.GetByIdAsync(id.Value, ct, userId) : null;
        if (id.HasValue && (moment == null || !SynologyPictures.CanManage(moment, userId))) return StatusCode(403);
        return new JsonResult(new {
            userId, revision = version?.Revision ?? 0, version?.LastWriteId,
            sourceVersion = moment?.UpdatedAt.ToUnixTimeMilliseconds(),
            isPrivate = await drafts.IsPrivateAsync(ct),
            token = antiforgery.GetAndStoreTokens(HttpContext).RequestToken
        });
    }

    public async Task<IActionResult> OnGetCompareAsync(int? id, int owner, Guid draft, long? source, CancellationToken ct) {
        if (User.UserId() is not { } userId || owner != userId) return Unauthorized();
        Response.Headers.CacheControl = "private, no-store";
        if (id is { } momentId) {
            var current = await moments.GetByIdAsync(momentId, ct, userId);
            if (current == null || current.AuthorId != userId) return NotFound();
            if (current.UpdatedAt.ToUnixTimeMilliseconds() != source)
                return new JsonResult(new { current.Title, current.Content, label = "最新原文" });
        }
        var copy = await drafts.ResumeAsync(userId, draft, id, ct);
        if (!copy.HasValue) return NotFound();
        return new JsonResult(new { copy.Value.Input.Title, copy.Value.Input.Content, label = "最新私人副本" });
    }

    public async Task<IActionResult> OnPostForkAsync(int? id, Guid fork, CancellationToken ct) {
        if (User.UserId() is not { } userId || EditorId != userId) return Unauthorized();
        if (fork == Guid.Empty || fork == DraftId || Input.Title?.Length > 180 || Input.Content?.Length > 1_000_000 ||
            ModelState.ContainsKey("Input.MomentDate") && ModelState["Input.MomentDate"]!.Errors.Count > 0)
            return BadRequest();
        if (id.HasValue && (await moments.GetByIdAsync(id.Value, ct, userId))?.AuthorId != userId) return NotFound();
        // 一个按钮操作对应一个独立副本。丢失响应后重试不会覆盖、重复创建或发布。
        var version = await drafts.VersionAsync(userId, fork, null, ct);
        if (version == null) {
            var text = new InputModel {
                Title = SynologyPictures.CopyText(Input.Title),
                Content = SynologyPictures.CopyText(Input.Content),
                MomentDate = Input.MomentDate
            };
            try {
                await drafts.SaveAsync(userId, fork, 0, null, null, text, ct, fork);
            } catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException ||
                     ex.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 19 }) {
                return StatusCode(409);
            }
        } else if (version.Revision != 1 || version.LastWriteId != fork) {
            return StatusCode(409);
        }
        return new JsonResult(new { path = $"/admin/moments/edit?resume={fork:N}" });
    }

    public async Task<IActionResult> OnPostAutosaveAsync(int? id, CancellationToken ct) {
        if (User.UserId() is not { } userId || EditorId != userId) return Unauthorized();
        if (SubmissionId == Guid.Empty || await drafts.ReceiptAsync(userId, SubmissionId, id, ct) != null)
            return StatusCode(409);
        // 允许尚未输入标题、正文的副本，格式错误的日期、版本等不能静默替换。
        if (ModelState.Any(pair => pair.Value?.Errors.Count > 0 &&
                pair.Key is not ("Input.Title" or "Input.Content")) ||
            Input.Title?.Length > 180 || Input.Content?.Length > 1_000_000) return BadRequest();
        try {
            var revision = await drafts.SaveAsync(userId, DraftId, DraftRevision, id, SourceVersion, Input, ct, WriteId);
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
        if (User.UserId() is not { } userId) return Unauthorized();
        if (EditorId == null || SubmissionId == Guid.Empty)
            return BadRequest("这是旧版编辑页，请返回保留本页文字，再打开新版编辑器。未执行保存或发布。");
        if (EditorId != userId) return Unauthorized();
        if (DraftId == Guid.Empty || DraftRevision < 0 ||
            id.HasValue != SourceVersion.HasValue || Intent is not ("draft" or "publish" or "update" or "withdraw"))
            return BadRequest("编辑页已更新，请保留本页文字并重新打开编辑器。");
        var receipt = await drafts.ReceiptAsync(userId, SubmissionId, id, cancellationToken);
        if (receipt != null) return receipt.Intent == Intent
            ? await SuccessAsync(receipt, userId, cancellationToken) : StatusCode(409);
        if (id is { } existingId) {
            var moment = await moments.GetByIdAsync(existingId, cancellationToken, userId);
            if (moment == null || !SynologyPictures.CanManage(moment, userId)) return NotFound();
            CanPickSynology = moment.AuthorId == userId;
            Slug = moment.Slug;
            HasPhotos = SynologyPictures.HasPhotos(moment);
            Published = moment.Status == MomentStatus.Published;
            if (SourceVersion != moment.UpdatedAt.ToUnixTimeMilliseconds()) Conflict = true;
        }

        if (Conflict) return ProblemPage("原记录已更新。请保留改动，再查看最新记录。");
        if ((Published && Intent is not ("update" or "withdraw")) ||
            (!Published && Intent is not ("publish" or "draft")) || (!CanPickSynology && Intent != "update"))
            return BadRequest("当前记录不允许此操作。");

        if (Intent is "publish" or "update" && !ConfirmAudience)
            return ProblemPage("尚未发布。请核对可见范围，再勾选确认。");
        if (Intent == "withdraw" && !ConfirmWithdrawal)
            return ProblemPage("尚未撤回。请先确认撤回后照片和地图位置的变化。");

        // 只由明确动作决定发布状态，旧表单的 Input.Status 不具备发布权限。
        Input.Status = Intent is "publish" or "update" ? MomentStatus.Published : MomentStatus.Draft;
        // 随手记仅简化新建。避免从正文截取标题，导致上锁日记的内容出现在访客列表或通知中。
        Input.Quick &= IsNew;
        if (!Input.Quick && string.IsNullOrWhiteSpace(Input.Title))
            ModelState.AddModelError("Input.Title", "标题不能为空");
        if (string.IsNullOrWhiteSpace(Input.Content)) {
            var cover = Input.CoverUrl?.Trim();
            if (Input.Quick && SynologyPictures.IsPhoto(cover) &&
                Guid.TryParseExact(cover![SynologyPictures.Prefix.Length..], "N", out var photoId)) {
                // 只选了群晖封面，也要能在正文中查看照片。引用归属仍由 AttachAsync 校验。
                Input.Content = $"![照片]({SynologyPictures.Url(photoId)})";
            } else {
                ModelState.AddModelError("Input.Content", Input.Quick ? "请写一句话或插入照片。" : "请填写正文");
            }
        }
        if (MomentMetadata.Validate(Input.Weather, null) is { } weatherError)
            ModelState.AddModelError("Input.Weather", weatherError);
        if (MomentMetadata.Validate(null, Input.Tags) is { } tagsError)
            ModelState.AddModelError("Input.Tags", tagsError);
        if (!ModelState.IsValid) return ProblemPage();
        try {
            return await SaveAsync(id, userId, cancellationToken);
        } catch (AudienceChangedException ex) {
            ReviewedPrivate = await drafts.IsPrivateAsync(cancellationToken);
            ModelState.Remove(nameof(ReviewedPrivate));
            return ProblemPage(ex.Message);
        } catch (PhotoSelectionException ex) {
            return ProblemPage(ex.Message);
        } catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException ||
            ex.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 19 }) {
            // 可能另一请求刚刚提交了同一操作，也可能是不同端的版本冲突。
            receipt = await drafts.ReceiptAsync(userId, SubmissionId, id, cancellationToken);
            if (receipt != null && receipt.Intent == Intent) return await SuccessAsync(receipt, userId, cancellationToken);
            Conflict = true;
            return ProblemPage("记录或副本已变更，请保留改动，再查看最新版本。");
        }
    }

    private IActionResult ProblemPage(string? message = null) {
        if (message != null) ModelState.AddModelError("", message);
        if (!WantsJson) return Page();
        var errors = ModelState.Where(p => p.Value?.Errors.Count > 0)
            .Select(p => new { field = p.Key, message = p.Value!.Errors[0].ErrorMessage }).ToArray();
        return new JsonResult(new { errors, isPrivate = ReviewedPrivate }) { StatusCode = Conflict ? 409 : 422 };
    }

    private async Task<IActionResult> SuccessAsync(SubmissionReceipt receipt, int userId, CancellationToken ct, bool check = false) {
        var moment = receipt.MomentId.HasValue ? await moments.GetByIdAsync(receipt.MomentId.Value, ct, userId) : null;
        if (moment == null) return StatusCode(409);
        var published = moment.Status == MomentStatus.Published;
        var message = receipt.Intent switch {
            "publish" or "update" when !published => "上次提交已完成。这篇日记当前是草稿。",
            "draft" or "withdraw" when published => "上次提交已完成。这篇日记当前已发布。",
            "withdraw" => "已撤回为草稿。",
            "draft" => "草稿已保存，只有你可见。",
            "update" => "已更新发布的日记。",
            _ => "已发布，对方现在可以查看。"
        };
        var path = published ? "/admin/moments" : "/admin/moments?filter=drafts";
        if (check || WantsJson) return new JsonResult(new {
            complete = true, userId, message, path, published, moment.Title, view = $"/moments/{moment.Slug}", intent = receipt.Intent
        });
        if (published && ((Origin == "collection" && FromAlbum is > 0) || (Origin == "calendar" && CalendarDay.HasValue)))
            return LocalRedirect(ReturnPath);
        TempData["Flash"] = message;
        return Redirect(path);
    }

    private async Task<IActionResult> SaveAsync(int? id, int userId, CancellationToken cancellationToken) {
        var model = new MomentEditModel {
            EditorId = userId,
            ChecklistItemId = IsNew ? Input.ChecklistItemId : null,
            SubmissionId = SubmissionId,
            ReviewedPrivate = ReviewedPrivate,
            Intent = Intent,
            EditorDraftId = DraftId,
            DraftRevision = DraftRevision,
            SourceVersion = SourceVersion,
            Title = Input.EffectiveTitle,
            Slug = Input.Slug,
            Content = Input.Content,
            Summary = Input.Summary,
            CoverUrl = Input.CoverUrl,
            Mood = Input.Mood,
            Weather = Input.Weather,
            Tags = Input.Tags,
            IsTrip = Input.IsTrip,
            Location = Input.Location,
            MomentDate = Input.MomentDate,
            Password = Input.Password,
            Status = Input.Status,
            AllowComment = Input.AllowComment
        };

        if (id == null) {
            id = (await moments.CreateAsync(model, userId, cancellationToken)).Id;
        } else if (!await moments.UpdateAsync(id.Value, model, cancellationToken)) {
            return NotFound();
        }
        return await SuccessAsync(new SubmissionReceipt(id, Intent!), userId, cancellationToken);
    }

    /// <summary>
    /// 表示 InputModel
    /// </summary>
    public class InputModel {
        public int? ChecklistItemId { get; set; }
        public bool IsTrip { get; set; }
        public bool Quick { get; set; }
        [StringLength(16)] public string? Weather { get; set; }
        [StringLength(256)] public string? Tags { get; set; }

        [System.Text.Json.Serialization.JsonIgnore]
        public string EffectiveTitle => Quick && string.IsNullOrWhiteSpace(Title)
            ? MomentDate.ToString("yyyy年M月d日 · 随手记", CultureInfo.InvariantCulture) : Title;

        /// <summary>
        /// 获取或设置 Title
        /// </summary>
        [DisplayFormat(ConvertEmptyStringToNull = false)]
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
        [DisplayFormat(ConvertEmptyStringToNull = false)]
        [StringLength(1_000_000)]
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
        public MomentStatus Status { get; set; } = MomentStatus.Draft;

        /// <summary>
        /// 获取或设置 AllowComment
        /// </summary>
        public bool AllowComment { get; set; } = true;
    }
}
