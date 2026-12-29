// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OurStory.Core.Entities;

namespace OurStory.Data.Configurations;

public sealed class SynologyConfiguration : IEntityTypeConfiguration<SynologyBinding>, IEntityTypeConfiguration<SynologyReference> {
    public void Configure(EntityTypeBuilder<SynologyBinding> builder) {
        builder.ToTable("synology_bindings");
        builder.HasIndex(x => x.UserId).IsUnique();
        builder.HasOne<User>().WithOne().HasForeignKey<SynologyBinding>(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(x => x.ProtectedSession).IsConcurrencyToken();
    }

    public void Configure(EntityTypeBuilder<SynologyReference> builder) {
        builder.ToTable("synology_references");
        builder.HasOne(x => x.Binding).WithMany().HasForeignKey(x => x.BindingId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(x => x.Moment).WithMany().HasForeignKey(x => x.MomentId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<EditorDraft>().WithMany().HasForeignKey(x => x.EditorDraftId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(x => x.ProtectedLocation).IsConcurrencyToken();
        builder.Property(x => x.EditorDraftId).IsConcurrencyToken();
        builder.Property(x => x.MomentId).IsConcurrencyToken();
    }
}
