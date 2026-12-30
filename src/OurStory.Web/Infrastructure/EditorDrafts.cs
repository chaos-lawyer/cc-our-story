// Licensed under the MIT License.
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Data;
using OurStory.Services.Moments;
using System.Security.Cryptography;
using System.Text.Json;
using Input = OurStory.Web.Areas.Admin.Pages.Moments.EditModel.InputModel;

namespace OurStory.Web.Infrastructure;

public sealed record DraftSummary(Guid Id, int? MomentId, int Revision, DateTimeOffset UpdatedAt, string Title) {
    public string Url => $"/admin/moments/edit{(MomentId.HasValue ? "/" + MomentId : "")}?resume={Id:N}";
}

public sealed record SubmissionReceipt(int? MomentId, string Intent);
public sealed record DraftVersion(int Revision, Guid? LastWriteId);

public sealed class EditorDrafts(OurStoryDbContext db, IDataProtectionProvider protection, IMarkdownRenderer markdown) {
    private IQueryable<EditorDraft> Accessible(int userId) =>
        db.EditorDrafts.AsNoTracking().Where(d => d.UserId == userId &&
            (d.MomentId == null || db.Moments.Any(m => m.Id == d.MomentId && m.AuthorId == userId && m.Status != MomentStatus.Trashed)));

    public async Task<bool> HasAnyAsync(int userId, CancellationToken ct) =>
        await Accessible(userId).AnyAsync(ct) ||
        await db.Moments.AnyAsync(m => m.AuthorId == userId && m.Status == MomentStatus.Draft, ct);

    public async Task<bool> IsPrivateAsync(CancellationToken ct) =>
        !await db.Settings.AnyAsync(s => s.Key == SiteAccess.PrivacyKey && s.Value == "false", ct);

    public Task<SubmissionReceipt?> ReceiptAsync(int userId, Guid submissionId, int? sourceId, CancellationToken ct) =>
        db.MomentSubmissions.AsNoTracking()
            .Where(s => s.Id == submissionId && s.UserId == userId && s.SourceId == sourceId)
            .Select(s => new SubmissionReceipt(s.MomentId, s.Intent)).SingleOrDefaultAsync(ct);

    public Task<DraftVersion?> VersionAsync(int userId, Guid id, int? momentId, CancellationToken ct) =>
        Accessible(userId).Where(d => d.Id == id && d.MomentId == momentId)
            .Select(d => new DraftVersion(d.Revision, d.LastWriteId)).SingleOrDefaultAsync(ct);

    private IDataProtector Protector(EditorDraft draft) =>
        protection.CreateProtector("OurStory.EditorDraft.v1", draft.UserId.ToString(), draft.Id.ToString("N"));

    private Input? Read(EditorDraft draft) {
        try {
            return JsonSerializer.Deserialize<Input>(Protector(draft).Unprotect(draft.ProtectedInput));
        } catch (Exception ex) when (ex is CryptographicException or JsonException) {
            return null;
        }
    }

    public async Task<IReadOnlyList<DraftSummary>> ListAsync(int userId, CancellationToken ct) {
        var drafts = Accessible(userId)
            .OrderByDescending(d => d.UpdatedAt);
        var result = new List<DraftSummary>();
        await foreach (var d in drafts.AsAsyncEnumerable().WithCancellation(ct)) {
            var input = Read(d);
            result.Add(new DraftSummary(d.Id, d.MomentId, d.Revision, d.UpdatedAt,
                input == null ? "副本无法解密，请检查数据保护密钥" :
                string.IsNullOrWhiteSpace(input.EffectiveTitle) ? "未命名记录" : input.EffectiveTitle));
        }
        return result;
    }

    public async Task<(Input Input, int Revision, long? Version)?> ResumeAsync(int userId, Guid id, int? momentId, CancellationToken ct) {
        var draft = await Accessible(userId).SingleOrDefaultAsync(d =>
            d.Id == id && d.MomentId == momentId, ct);
        return draft != null && Read(draft) is { } input ? (input, draft.Revision, draft.SourceVersion) : null;
    }

    public Task<int> DiscardAsync(int userId, Guid id, int revision, CancellationToken ct) =>
        db.EditorDrafts.Where(d => d.UserId == userId && d.Id == id && d.Revision == revision)
            .ExecuteDeleteAsync(ct);

    public async Task<int> SaveAsync(int userId, Guid id, int revision, int? momentId, long? version, Input input, CancellationToken ct, Guid? writeId = null) {
        if (id == Guid.Empty || revision < 0 || momentId.HasValue != version.HasValue) throw new DbUpdateConcurrencyException();
        if (momentId.HasValue) {
            var updated = await db.Moments.Where(m => m.Id == momentId && m.AuthorId == userId && m.Status != MomentStatus.Trashed)
                .Select(m => (DateTimeOffset?)m.UpdatedAt).SingleOrDefaultAsync(ct);
            if (updated?.ToUnixTimeMilliseconds() != version) throw new DbUpdateConcurrencyException();
        }

        var draft = await db.EditorDrafts.SingleOrDefaultAsync(d => d.Id == id, ct);
        if (draft == null && revision == 0) {
            draft = new EditorDraft { Id = id, UserId = userId, MomentId = momentId, SourceVersion = version };
            db.EditorDrafts.Add(draft);
        }
        if (draft == null || draft.Revision != revision || draft.MomentId != momentId ||
            draft.UserId != userId || draft.SourceVersion != version) throw new DbUpdateConcurrencyException();

        draft.Revision++;
        draft.LastWriteId = writeId;
        draft.UpdatedAt = DateTimeOffset.UtcNow;
        draft.ProtectedInput = Protector(draft).Protect(JsonSerializer.Serialize(input));

        // 只延长自己刚选的照片。撤销编辑仍可复用它们，发布或丢弃副本时清理未使用的引用。
        var cover = input.CoverUrl?.Trim();
        var ids = SynologyPictures.References(markdown.ToHtml(input.Content ?? ""), null);
        if (SynologyPictures.IsPhoto(cover) && Guid.TryParseExact(cover![SynologyPictures.Prefix.Length..], "N", out var coverId)) {
            ids.Add(coverId);
        }
        if (ids.Count > 0) {
            var cutoff = draft.UpdatedAt - SynologyPictures.PendingLifetime;
            var pending = await db.SynologyReferences.Where(r => r.Binding.UserId == userId && r.MomentId == null &&
                r.EditorDraftId == null && r.CreatedAt >= cutoff && ids.Contains(r.Id)).ToListAsync(ct);
            foreach (var item in pending) item.EditorDraftId = id;
        }

        await db.SaveChangesAsync(ct);
        return draft.Revision;
    }
}
