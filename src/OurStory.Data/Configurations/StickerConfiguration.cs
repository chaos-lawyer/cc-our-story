// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OurStory.Core.Entities;

namespace OurStory.Data.Configurations;

public sealed class StickerConfiguration : IEntityTypeConfiguration<StickerEntry>,
    IEntityTypeConfiguration<StickerAsset>, IEntityTypeConfiguration<LoveNote> {
    public void Configure(EntityTypeBuilder<StickerEntry> entity) {
        entity.ToTable("sticker_entries");
        entity.Property(e => e.Label).HasMaxLength(32);
        entity.Property(e => e.Variant).HasMaxLength(8);
        entity.Property(e => e.Alt).HasMaxLength(64);
        entity.Property(e => e.Version).IsConcurrencyToken();
        entity.HasIndex(e => new { e.RelationshipId, e.Label, e.Variant }).IsUnique();
        entity.HasOne(e => e.Asset).WithMany().HasForeignKey(e => e.AssetId).OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<StickerAsset> entity) {
        entity.ToTable("sticker_assets");
        entity.Property(e => e.Digest).HasMaxLength(64);
        entity.HasIndex(e => new { e.RelationshipId, e.Digest }).IsUnique();
    }

    public void Configure(EntityTypeBuilder<LoveNote> entity) {
        entity.Property(e => e.StickerAlt).HasMaxLength(64);
        entity.HasIndex(e => e.StickerAssetId);
    }
}
