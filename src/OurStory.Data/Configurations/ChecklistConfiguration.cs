// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OurStory.Core.Entities;

namespace OurStory.Data.Configurations;

public sealed class ChecklistConfiguration : IEntityTypeConfiguration<ChecklistItem> {
    public void Configure(EntityTypeBuilder<ChecklistItem> builder) {
        builder.ToTable("checklist_items");
        builder.Property(i => i.Title).HasMaxLength(100).IsRequired();
        builder.Property(i => i.Note).HasMaxLength(500).IsRequired();
        builder.Property(i => i.Version).IsConcurrencyToken();
        builder.HasOne<CoupleRelationship>().WithMany().HasForeignKey(i => i.RelationshipId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(i => new { i.RelationshipId, i.RemovedAt, i.SortOrder });
        builder.HasOne(i => i.Picture).WithOne().HasForeignKey<ChecklistPicture>(p => p.ItemId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class ChecklistPictureConfiguration : IEntityTypeConfiguration<ChecklistPicture> {
    public void Configure(EntityTypeBuilder<ChecklistPicture> builder) {
        builder.ToTable("checklist_pictures");
        builder.HasKey(p => p.ItemId);
    }
}

public sealed class ChecklistPlanConfiguration : IEntityTypeConfiguration<ChecklistPlan> {
    public void Configure(EntityTypeBuilder<ChecklistPlan> builder) {
        builder.ToTable("checklist_plans");
        builder.HasKey(x => x.ChecklistItemId);
        builder.HasOne(x => x.Item).WithOne().HasForeignKey<ChecklistPlan>(x => x.ChecklistItemId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.Plan).WithMany().HasForeignKey(x => x.SharedPlanId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
