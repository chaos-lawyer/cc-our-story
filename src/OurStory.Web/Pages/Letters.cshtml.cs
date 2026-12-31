// Licensed under the MIT License.
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Entities;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Pages;

[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class LettersModel(OurStoryDbContext db, Mailbox box, SiteClock clock, PactCare care, StickerLibrary stickers) : PageModel {
    public int Me => User.UserId()!.Value;
    public DateOnly Today => clock.Today;
    public List<LoveNote> Posted { get; private set; } = [];
    public Dictionary<Guid, PactCareRow> Reminders { get; private set; } = [];
    public List<LoveNote> Private { get; private set; } = [];
    public LoveNote? Reply { get; private set; }
    public string View { get; private set; } = "all";
    public int UnreadCount { get; private set; }
    public int LaterCount { get; private set; }
    public int Batch { get; private set; }
    public bool More { get; private set; }
    public StickerShelf Shelf { get; private set; } = new([], []);
    public LoveNote? Kept { get; private set; }
    [BindProperty] public string? Sticker { get; set; }
    [BindProperty] public string? Text { get; set; }
    [BindProperty] public DateOnly? OpenOn { get; set; }
    [BindProperty] public Guid? ReplyTo { get; set; }
    [BindProperty] public Guid? Edit { get; set; }
    [BindProperty] public int Version { get; set; }
    [BindProperty] public bool Automatic { get; set; }
    [TempData(Key = "LetterNotice")] public string? Notice { get; set; }

    public async Task<IActionResult> OnGetAsync(Guid? edit, Guid? reply, Guid? focus, string? text, DateOnly? date, int batch, CancellationToken ct, string? view = null) {
        if (await box.PartnerAsync(Me, ct) is not int partner) return Forbid();
        Batch = Math.Clamp(batch, 0, 100000);
        var sent = box.Shared(Me, partner);
        var received = box.Received(Me, partner);
        UnreadCount = await received.CountAsync(n => !n.Seen, ct);
        LaterCount = await received.CountAsync(n => n.Seen && n.ReplyLater, ct);
        // 未拆的信可能在后面的页里。定位不改变已读状态，只有本人主动拆信才会标记。
        if (focus.HasValue) {
            var at = await sent.Where(n => n.Id == focus.Value).Select(n => n.SentAt).SingleOrDefaultAsync(ct);
            if (at.HasValue) {
                var newer = await sent.CountAsync(n => n.SentAt > at, ct);
                var sameTime = await sent.Where(n => n.SentAt == at).OrderBy(n => n.Id).Select(n => n.Id).ToListAsync(ct);
                Batch = (newer + Math.Max(0, sameTime.IndexOf(focus.Value))) / 30;
            }
        } else if (!edit.HasValue && !reply.HasValue && (view is "unread" or "later")) {
            View = view;
            sent = view == "unread" ? received.Where(n => !n.Seen) : received.Where(n => n.Seen && n.ReplyLater);
        }
        Posted = await sent.OrderByDescending(n => n.SentAt).ThenBy(n => n.Id).Skip(Batch * 30).Take(31).ToListAsync(ct);
        More = Posted.Count > 30;
        if (More) Posted.RemoveAt(30);
        if (Posted.Any(n => n.Body.StartsWith(PactCare.LetterLead, StringComparison.Ordinal))) {
            Reminders = (await care.RowsAsync(Me, ct, gifts: false))
                .Where(g => g.LetterId.HasValue).ToDictionary(g => g.LetterId!.Value);
        }
        if (View != "all") return Page();
        Shelf = await stickers.PickerAsync(Me, ct);
        Private = await box.Sealed(Me).Where(n => n.RecipientId == partner).OrderBy(n => n.OpenOn).ToListAsync(ct);
        Text = text;
        OpenOn = date;
        ReplyTo = reply;
        if (edit.HasValue) {
            var note = Private.FirstOrDefault(n => n.Id == edit);
            if (note is null) return NotFound();
            Edit = edit;
            Version = note.Version;
            Text = note.Body;
            if (note.StickerAssetId.HasValue) {
                Kept = note;
                Sticker = "keep";
            }
            OpenOn = note.OpenOn;
            Automatic = note.AutoSend;
            ReplyTo = note.ReplyTo;
        }
        if (ReplyTo.HasValue) {
            Reply = await received.SingleOrDefaultAsync(n => n.Id == ReplyTo && n.Seen, ct);
            if (Reply == null && !Edit.HasValue) return NotFound();
        }
        return Page();
    }

    public async Task<IActionResult> OnPostOpenAsync([FromForm] Guid id, CancellationToken ct) {
        if (await box.PartnerAsync(Me, ct) is not int partner) return Forbid();
        if (!ModelState.IsValid || !await box.OpenAsync(Me, partner, id, ct)) return NotFound();
        return Redirect($"/letters?focus={id}#note-{id}");
    }

    public async Task<IActionResult> OnPostLaterAsync([FromForm] Guid id, [FromForm] bool? later, CancellationToken ct) {
        if (await box.PartnerAsync(Me, ct) is not int partner) return Forbid();
        if (!ModelState.IsValid || !later.HasValue) return BadRequest();
        if (!await box.SetLaterAsync(Me, partner, id, Version, later.Value, ct)) {
            Notice = "信件状态已经改变，请重新看看。";
            return RedirectToPage();
        }
        return Redirect($"/letters?focus={id}#note-{id}");
    }

    public async Task<IActionResult> OnPostAsync(string action, CancellationToken ct) {
        if (await box.PartnerAsync(Me, ct) is not int partner) return Forbid();
        if (action is "send" or "seal" && Request.Headers.XRequestedWith != "XMLHttpRequest")
            Shelf = await stickers.PickerAsync(Me, ct);
        if (!ModelState.IsValid) return Error("日期或信件信息不完整，请再检查一下。");
        LoveNote note;
        if (Edit.HasValue) {
            var stored = await box.Sealed(Me).SingleOrDefaultAsync(n => n.Id == Edit && n.RecipientId == partner, ct);
            if (stored is null || stored.Version != Version) return Error("信件已经变动，请先回信箱查看。");
            note = stored;
            if (stored.StickerAssetId.HasValue) Kept = stored;
        } else {
            note = new LoveNote { SenderId = Me, RecipientId = partner, ReplyTo = ReplyTo };
            db.Add(note);
        }

        if (action == "withdraw" && Edit.HasValue) {
            db.Remove(note);
        } else if (action == "deliver" && Edit.HasValue && note.OpenOn <= Today) {
            note.SentAt = SiteClock.UtcNow;
        } else if (action is "send" or "seal") {
            var message = Text?.Trim() ?? "";
            if (message.Length > 4000) return Error("信的正文最多 4000 字。");
            if (message.Length == 0 && string.IsNullOrEmpty(Sticker)) return Error("请写几个字，或挑一张表情。");
            if (note.ReplyTo.HasValue) {
                var original = await box.Received(Me, partner).Where(n => n.Id == note.ReplyTo && n.Seen).Select(n => n.Body).SingleOrDefaultAsync(ct);
                if (original == null) return Error("没有找到要回复的信。");
                // 从公约纸条继续写信时，首页仍只显示通用提示。
                if (original.StartsWith(PactCare.LetterLead, StringComparison.Ordinal) &&
                    !message.StartsWith(PactCare.LetterLead, StringComparison.Ordinal)) {
                    message = PactCare.LetterLead + "\n" + message;
                    if (message.Length > 4000) return Error($"请为公约纸条的标题留出 {PactCare.LetterLead.Length + 1} 个字。");
                }
            }
            if (action == "seal" && (OpenOn is null || OpenOn < Today))
                return Error("封存时请选今天或以后的日子。");
            if (action == "send" && OpenOn > Today) return Error("选了未来的日子，请点「封好，留到那天」。");
            note.Body = message;
            note.OpenOn = OpenOn ?? Today;
            note.AutoSend = Automatic;
            if (action == "send") note.SentAt = SiteClock.UtcNow;
        } else return BadRequest();

        note.Version++;
        try {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var previous = note.StickerAssetId;
            if (await box.PartnerAsync(Me, ct) != partner) return Forbid();
            if (action is "send" or "seal" && !await stickers.BindAsync(note, Sticker, ct))
                return Error("这张表情已变动，请重新选择或只寄文字。");
            if (action == "deliver" && previous != null && !await stickers.BindAsync(note, "keep", ct))
                return Error("这封信的表情已不可用，请重新检查。");
            await db.SaveChangesAsync(ct);
            if (previous.HasValue && (action == "withdraw" || previous != note.StickerAssetId))
                await stickers.CleanupAsync(Me, ct);
            if (note.SentAt.HasValue && note.ReplyTo is Guid original)
                await box.ClearLaterAsync(Me, partner, original, ct);
            await tx.CommitAsync(ct);
        } catch (DbUpdateConcurrencyException) {
            return Error("另一台设备已更新这封信。请保留原文，回信箱查看。");
        }
        if (note.SentAt.HasValue) box.Notify(partner);
        Notice = action == "withdraw" ? "信已撤回。" : note.SentAt.HasValue ? "已经放进两个人的信箱。" : "信已封好，目前只有你能看见。";
        return Request.Headers.XRequestedWith == "XMLHttpRequest" ? new JsonResult(new { saved = true }) : RedirectToPage();
    }

    private PageResult Error(string message) {
        ModelState.AddModelError("", message);
        return Page();
    }
}
