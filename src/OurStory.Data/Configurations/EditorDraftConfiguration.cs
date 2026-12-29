// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OurStory.Core.Entities;

namespace OurStory.Data.Configurations;

public sealed class EditorDraftConfiguration : IEntityTypeConfiguration<EditorDraft> {
    public void Configure(EntityTypeBuilder<EditorDraft> builder) {
        builder.ToTable("editor_drafts");
        builder.Property(x => x.Revision).IsConcurrencyToken();
        builder.HasIndex(x => new { x.UserId, x.UpdatedAt });
        builder.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Moment>().WithMany().HasForeignKey(x => x.MomentId).OnDelete(DeleteBehavior.Cascade);
    }
}
