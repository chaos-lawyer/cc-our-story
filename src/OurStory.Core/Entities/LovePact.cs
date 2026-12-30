// Licensed under the MIT License.
using System.ComponentModel.DataAnnotations.Schema;

namespace OurStory.Core.Entities;

/// <summary>同一份公约最多同时有一版正在商量的提案和一版生效中的正文。</summary>
public sealed class LovePact {
    public int Id { get; set; }
    public int RelationshipId { get; set; }
    public int BoyId { get; set; }
    public int GirlId { get; set; }
    public int Version { get; set; } = 1;
    public DateTimeOffset? PausedAt { get; set; }
    public int? ArchiveRequestedBy { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
    public List<PactRevision> Revisions { get; } = [];

    [NotMapped] public PactRevision? Current => Revisions.Where(r => r.CoSignedAt != null).MaxBy(r => r.Number);
    [NotMapped] public PactRevision? Pending => Revisions.SingleOrDefault(r => r.CoSignedAt == null);
    [NotMapped] public bool Active => PausedAt == null && ArchivedAt == null && Current != null;

    public bool NeedsMe(int me) => ArchivedAt == null && (me == BoyId || me == GirlId)
        && (ArchiveRequestedBy is { } other && other != me || Pending is { ShelvedAt: null } draft && draft.PartnerId == me);
}

/// <summary>双签后正文和签名快照不可改，下一次修改建立新版本。</summary>
public sealed class PactRevision {
    public int Id { get; set; }
    public int PactId { get; set; }
    public int Number { get; set; }
    public string Category { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string Why { get; set; } = "";
    public string Treat { get; set; } = "";
    public int ProposerId { get; set; }
    public int PartnerId { get; set; }
    public string ProposerName { get; set; } = "";
    public string PartnerName { get; set; } = "";
    public DateTimeOffset SignedAt { get; set; }
    public DateTimeOffset? CoSignedAt { get; set; }
    public DateTimeOffset? ShelvedAt { get; set; }
    public List<PactComment> Comments { get; } = [];
}

/// <summary>提案商量期间的留言，不纳入签署历史。</summary>
public sealed class PactComment {
    public int Id { get; set; }
    public int RevisionId { get; set; }
    public int AuthorId { get; set; }
    public string Body { get; set; } = "";
    public DateTimeOffset SentAt { get; set; }
}
