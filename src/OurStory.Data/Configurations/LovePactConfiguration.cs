// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OurStory.Core.Entities;

namespace OurStory.Data.Configurations;

public sealed class LovePactConfiguration :
    IEntityTypeConfiguration<LovePact>, IEntityTypeConfiguration<PactRevision>,
    IEntityTypeConfiguration<PactComment>, IEntityTypeConfiguration<PactGesture> {
    public void Configure(EntityTypeBuilder<LovePact> e) {
        e.ToTable("love_pacts");
        e.Property(p => p.Version).IsConcurrencyToken();
        e.HasOne<CoupleRelationship>().WithMany().HasForeignKey(p => p.RelationshipId);
        e.HasOne<User>().WithMany().HasForeignKey(p => p.BoyId);
        e.HasOne<User>().WithMany().HasForeignKey(p => p.GirlId);
        e.HasMany(p => p.Revisions).WithOne().HasForeignKey(r => r.PactId);
    }

    public void Configure(EntityTypeBuilder<PactRevision> e) {
        e.ToTable("pact_revisions");
        e.HasIndex(r => new { r.PactId, r.Number }).IsUnique();
        e.HasIndex(r => r.PactId).IsUnique().HasFilter("CoSignedAt IS NULL");
        e.Property(r => r.Category).HasMaxLength(12);
        e.Property(r => r.Title).HasMaxLength(80);
        e.Property(r => r.Body).HasMaxLength(500);
        e.Property(r => r.Why).HasMaxLength(500);
        e.Property(r => r.Treat).HasMaxLength(80);
        e.HasMany(r => r.Comments).WithOne().HasForeignKey(c => c.RevisionId);
    }

    public void Configure(EntityTypeBuilder<PactComment> e) {
        e.ToTable("pact_comments");
        e.Property(c => c.Body).HasMaxLength(500);
    }

    public void Configure(EntityTypeBuilder<PactGesture> e) {
        e.ToTable("pact_gestures");
        e.HasOne<PactRevision>().WithMany().HasForeignKey(g => g.RevisionId);
        e.HasIndex(g => new { g.PactId, g.RevisionId, g.IsGift, g.ActorId }).IsUnique();
        e.Property(g => g.Version).IsConcurrencyToken();
    }
}
