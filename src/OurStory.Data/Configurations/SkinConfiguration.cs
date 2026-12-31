// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OurStory.Core.Entities;

namespace OurStory.Data.Configurations;

public sealed class SkinConfiguration : IEntityTypeConfiguration<SkinEdition>, IEntityTypeConfiguration<SkinImage> {
    public void Configure(EntityTypeBuilder<SkinEdition> e) {
        e.ToTable("skin_editions");
        e.HasIndex(x => new { x.RelationshipId, x.OwnerId, x.Key, x.Version }).IsUnique();
        e.Property(x => x.Revision).IsConcurrencyToken();
        e.HasMany(x => x.Images).WithOne().HasForeignKey(x => x.EditionId).OnDelete(DeleteBehavior.Cascade);
    }

    public void Configure(EntityTypeBuilder<SkinImage> e) {
        e.ToTable("skin_images");
        e.HasKey(x => new { x.EditionId, x.Name });
    }
}
