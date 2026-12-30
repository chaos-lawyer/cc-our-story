// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Services.Settings;

namespace OurStory.Web.Infrastructure;

public sealed record PactPair(int RelationshipId, int BoyId, int GirlId) {
    public int Other(int me) => me == BoyId ? GirlId : me == GirlId ? BoyId : throw new ArgumentOutOfRangeException(nameof(me));
}

public sealed record PactInput(string Category, string Title, string Body, string Why = "", string Treat = "");
public sealed record PactChange(string Message, int? Id = null, int? PartnerId = null, bool Saved = false);

/// <summary>公约绑定关系和两位签署者。后来换了账号，即使关系编号不变也看不到旧公约。</summary>
public sealed class CouplePacts(OurStoryDbContext db, ISettingsService settings) {
    private IQueryable<CoupleRelationship> Relationships(int me) => db.CoupleRelationships.Where(r =>
        r.IsActive && r.Members.Count(u => u.IsActive) == 2 &&
        r.Members.Any(u => u.Id == me && u.IsActive) &&
        r.Members.Any(u => u.Role == UserRole.Boy && u.IsActive) &&
        r.Members.Any(u => u.Role == UserRole.Girl && u.IsActive));

    public Task<bool> AllowedAsync(int me, CancellationToken ct) => Relationships(me).AnyAsync(ct);

    public Task<PactPair?> PairAsync(int me, CancellationToken ct) => Relationships(me)
        .Select(r => new PactPair(r.Id,
            r.Members.First(u => u.IsActive && u.Role == UserRole.Boy).Id,
            r.Members.First(u => u.IsActive && u.Role == UserRole.Girl).Id))
        .SingleOrDefaultAsync(ct);

    private IQueryable<LovePact> Visible(int me) => db.LovePacts.Where(p => Relationships(me).Any(r =>
        r.Id == p.RelationshipId &&
        r.Members.Any(u => u.Id == p.BoyId && u.IsActive && u.Role == UserRole.Boy) &&
        r.Members.Any(u => u.Id == p.GirlId && u.IsActive && u.Role == UserRole.Girl)));

    private IQueryable<LovePact> Details(int me) => Visible(me).AsNoTracking()
        .Include(p => p.Revisions.OrderByDescending(r => r.Number))
        .ThenInclude(r => r.Comments.OrderBy(c => c.Id));

    public Task<List<LovePact>> RowsAsync(int me, CancellationToken ct) =>
        Details(me).OrderByDescending(p => p.Id).ToListAsync(ct);

    public Task<LovePact?> FindAsync(int me, int id, CancellationToken ct) =>
        Details(me).SingleOrDefaultAsync(p => p.Id == id, ct);

    public Task<int> PendingCountAsync(int me, CancellationToken ct) => Visible(me).CountAsync(p =>
        p.ArchivedAt == null && ((p.ArchiveRequestedBy != null && p.ArchiveRequestedBy != me) ||
        p.Revisions.Any(r => r.CoSignedAt == null && r.ShelvedAt == null && r.PartnerId == me)), ct);

    public IQueryable<LovePact> Active(int me) => Visible(me).AsNoTracking().Where(p =>
        p.ArchivedAt == null && p.PausedAt == null && p.Revisions.Any(r => r.CoSignedAt != null));

    public async Task<PactRevision?> ActiveAsync(int me, int id, int revisionId, CancellationToken ct) {
        var current = await Active(me).Where(p => p.Id == id)
            .SelectMany(p => p.Revisions.Where(r => r.CoSignedAt != null))
            .OrderByDescending(r => r.Number).FirstOrDefaultAsync(ct);
        return revisionId == 0 || current?.Id == revisionId ? current : null;
    }

    private static string Clean(string? value) => (value ?? "").Trim().ReplaceLineEndings("\n");

    private static string? Validate(PactInput input) {
        if (input.Category is not ("conflict" or "daily" or "trust" or "money" or "family" or "fun") &&
            (input.Category.Length is 0 or > 12 || !input.Category.All(c => c is >= '\u3400' and <= '\u9fff')))
            return "请选择分类，或用 1 到 12 个汉字写一个新分类。";
        if (input.Title.Length is 0 or > 80 || input.Title.Any(char.IsControl)) return "请用 1 到 80 个字写下公约标题。";
        if (input.Body.Length > 500 || input.Why.Length > 500) return "公约正文和原因各最多 500 字。";
        if (input.Treat.Length > 80 || input.Treat.Any(char.IsControl)) return "小心意最多 80 字。";
        if (input.Treat.Length != 0 && input.Category != "fun") return "只有趣味家规可以设置小心意。";
        return null;
    }

    private async Task<string> SignatureAsync(int me, PactPair pair, CancellationToken ct) {
        var site = await settings.GetAsync(ct);
        return me == pair.BoyId ? site.BoyName : site.GirlName;
    }

    private async Task<string?> WriteDraftAsync(int me, PactPair pair, LovePact pact, PactInput input, CancellationToken ct) {
        var clean = new PactInput(Clean(input.Category), Clean(input.Title), Clean(input.Body), Clean(input.Why), Clean(input.Treat));
        if (Validate(clean) is { } error) return error;
        if (await Visible(me).AnyAsync(p => p.ArchivedAt == null && p.Id != pact.Id &&
            p.Revisions.Any(r => r.Title == clean.Title &&
                (r.CoSignedAt == null || !p.Revisions.Any(n => n.CoSignedAt != null && n.Number > r.Number))), ct))
            return "已经有同名的公约了，可以打开原来的那条商量修改。";

        // 修改待签稿会重置唯一的提案签名。双签后的旧版本始终只读。
        var draft = pact.Pending;
        if (draft == null) {
            draft = new PactRevision { Number = (pact.Current?.Number ?? 0) + 1 };
            pact.Revisions.Add(draft);
        }
        draft.Category = clean.Category;
        draft.Title = clean.Title;
        draft.Body = clean.Body;
        draft.Why = clean.Why;
        draft.Treat = clean.Treat;
        draft.ProposerId = me;
        draft.PartnerId = pair.Other(me);
        draft.ProposerName = await SignatureAsync(me, pair, ct);
        draft.SignedAt = SiteClock.UtcNow;
        draft.ShelvedAt = null;
        return null;
    }

    public async Task<PactChange> ChangeAsync(int me, int id, int version, string action,
        PactInput? input, string? note, CancellationToken ct) {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await PairAsync(me, ct) is not { } pair) return new("当前无法访问恋爱公约。");
        var partner = pair.Other(me);
        if (action == "propose" && id == 0 && version == 0 && input != null) {
            var proposal = new LovePact { RelationshipId = pair.RelationshipId, BoyId = pair.BoyId, GirlId = pair.GirlId };
            if (await WriteDraftAsync(me, pair, proposal, input, ct) is { } error) return new(error);
            db.LovePacts.Add(proposal);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return new("你已签好，等对方读完再决定。", proposal.Id, partner, true);
        }

        var pact = await Visible(me).Include(p => p.Revisions).ThenInclude(r => r.Comments)
            .SingleOrDefaultAsync(p => p.Id == id && p.Version == version, ct);
        if (pact == null || pact.Version != version || pact.ArchivedAt != null)
            return new("这条公约有了变化，请刷新后重新查看。");

        var current = pact.Current;
        var draft = pact.Pending;
        var now = SiteClock.UtcNow;
        var clearGestures = false;
        string message;
        int? focus = id;
        switch (action) {
            case "revise" when pact.ArchiveRequestedBy == null && input != null:
                if (await WriteDraftAsync(me, pair, pact, input, ct) is { } problem) return new(problem, id);
                message = "新稿已签好，等对方确认后才生效。";
                break;
            case "sign" when draft != null && draft.PartnerId == me && draft.ProposerId == partner &&
                    draft.ShelvedAt == null && pact.ArchiveRequestedBy == null:
                draft.PartnerName = await SignatureAsync(me, pair, ct);
                draft.CoSignedAt = now;
                draft.Comments.Clear();
                pact.PausedAt = null;
                clearGestures = true;
                message = "两个人都签好了，公约从今天起生效。";
                break;
            case "comment" when draft != null:
                var text = Clean(note);
                if (text.Length is 0 or > 500) return new("请用 1 到 500 个字写下你的想法。", id);
                draft.Comments.Add(new PactComment { AuthorId = me, Body = text, SentAt = now });
                message = "已把你的想法留在这份提案下。";
                break;
            case "shelve" when draft != null && draft.ShelvedAt == null:
                draft.ShelvedAt = now;
                message = "先搁置这份提案，想好了可以重新提议。";
                break;
            case "withdraw" when draft != null && (draft.ProposerId == me || draft.ShelvedAt != null):
                if (current == null) {
                    db.LovePacts.Remove(pact);
                    focus = null;
                } else {
                    pact.Revisions.Remove(draft);
                }
                message = "已撤回这份提案。";
                break;
            case "pause" when pact.Active:
                pact.PausedAt = now;
                pact.ArchiveRequestedBy = null;
                if (draft != null) pact.Revisions.Remove(draft);
                clearGestures = true;
                message = "公约已暂停。需要两个人重新签署才能恢复。";
                break;
            case "resume" when current != null && pact.PausedAt != null && draft == null && pact.ArchiveRequestedBy == null:
                var original = new PactInput(current.Category, current.Title, current.Body, current.Why, current.Treat);
                if (await WriteDraftAsync(me, pair, pact, original, ct) is { } issue) return new(issue, id);
                message = "已签署原文，等对方同意后再恢复。";
                break;
            case "archive" when current != null && draft == null && pact.ArchiveRequestedBy == null:
                pact.ArchiveRequestedBy = me;
                message = "已发出珍藏邀请，等对方一起确认。";
                break;
            case "archive" when current != null && draft == null && pact.ArchiveRequestedBy == partner:
                pact.ArchiveRequestedBy = null;
                pact.ArchivedAt = now;
                clearGestures = true;
                message = "已放入时光珍藏，签过的版本都留在这里。";
                break;
            case "cancelArchive" when pact.ArchiveRequestedBy != null:
                pact.ArchiveRequestedBy = null;
                message = "珍藏邀请已取消。";
                break;
            default:
                return new("当前状态无法这样操作，请重新查看这条公约。", id);
        }
        if (clearGestures) await db.PactGestures.Where(g => g.PactId == id).ExecuteDeleteAsync(ct);
        pact.Version++;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(message, focus, partner, true);
    }
}
