using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OurStory.Core.Entities;

namespace OurStory.Data.Configurations;

public sealed class CyclePreferenceConfiguration : IEntityTypeConfiguration<CyclePreference> {
    public void Configure(EntityTypeBuilder<CyclePreference> builder) {
        builder.ToTable("cycle_preferences");
        builder.HasKey(p => new { p.RelationshipId, p.UserId });
        builder.Property(p => p.ConsentScope).HasMaxLength(64).IsRequired();
        builder.HasOne<User>().WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<CoupleRelationship>().WithMany().HasForeignKey(p => p.RelationshipId).OnDelete(DeleteBehavior.Cascade);
    }
}
