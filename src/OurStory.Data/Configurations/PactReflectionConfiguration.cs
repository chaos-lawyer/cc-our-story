// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OurStory.Core.Entities;

namespace OurStory.Data.Configurations;

internal sealed class PactReflectionConfiguration : IEntityTypeConfiguration<PactReflection> {
    public void Configure(EntityTypeBuilder<PactReflection> builder) {
        builder.HasKey(x => new { x.RelationshipId, x.AuthorId, x.PartnerId, x.Year });
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder.HasOne<CoupleRelationship>().WithMany().HasForeignKey(x => x.RelationshipId).OnDelete(DeleteBehavior.Cascade);
    }
}
