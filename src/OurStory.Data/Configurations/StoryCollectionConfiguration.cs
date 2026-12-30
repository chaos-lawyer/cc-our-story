// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OurStory.Core.Entities;

namespace OurStory.Data.Configurations;

public sealed class StoryCollectionConfiguration : IEntityTypeConfiguration<StoryCollection>,
    IEntityTypeConfiguration<StorySelection>, IEntityTypeConfiguration<ChecklistMoment> {
    public void Configure(EntityTypeBuilder<StoryCollection> b) {
        b.ToTable("story_collections");
        b.HasOne<CoupleRelationship>().WithMany().HasForeignKey(x => x.RelationshipId);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.CreatedById).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<SharedPlan>().WithMany().HasForeignKey(x => x.SharedPlanId).OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => x.SharedPlanId).IsUnique();
        b.Property(x => x.Title).HasMaxLength(80);
        b.Property(x => x.Description).HasMaxLength(600);
        b.Property(x => x.Version).IsConcurrencyToken();
    }

    public void Configure(EntityTypeBuilder<StorySelection> b) {
        b.ToTable("story_selections", t => t.HasCheckConstraint("CK_story_source",
            "(MomentId IS NOT NULL) + (ChecklistItemId IS NOT NULL) + (AnniversaryId IS NOT NULL) = 1 AND (Photo = '' OR MomentId IS NOT NULL)"));
        b.HasOne<StoryCollection>().WithMany().HasForeignKey(x => x.CollectionId);
        b.HasOne<Moment>().WithMany().HasForeignKey(x => x.MomentId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ChecklistItem>().WithMany().HasForeignKey(x => x.ChecklistItemId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Anniversary>().WithMany().HasForeignKey(x => x.AnniversaryId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.CollectionId, x.MomentId, x.Photo }).IsUnique();
        b.HasIndex(x => new { x.CollectionId, x.ChecklistItemId }).IsUnique();
        b.HasIndex(x => new { x.CollectionId, x.AnniversaryId }).IsUnique();
    }

    public void Configure(EntityTypeBuilder<ChecklistMoment> b) {
        b.ToTable("checklist_moments");
        b.HasKey(x => new { x.ChecklistItemId, x.MomentId });
        b.HasOne(x => x.Item).WithMany().HasForeignKey(x => x.ChecklistItemId);
        b.HasOne(x => x.Moment).WithMany().HasForeignKey(x => x.MomentId);
    }
}
