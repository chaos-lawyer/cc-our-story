// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OurStory.Core.Entities;

namespace OurStory.Data.Configurations;

public sealed class SynologyVideoConfiguration : IEntityTypeConfiguration<SynologyVideoReference> {
    public void Configure(EntityTypeBuilder<SynologyVideoReference> builder) {
        builder.ToTable("synology_video_references");
        builder.HasOne(x => x.Binding).WithMany().HasForeignKey(x => x.BindingId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.Collection).WithMany().HasForeignKey(x => x.CollectionId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.CollectionId, x.BindingId, x.SourceKey }).IsUnique();
        builder.Property(x => x.SourceKey).HasMaxLength(64);
    }
}
