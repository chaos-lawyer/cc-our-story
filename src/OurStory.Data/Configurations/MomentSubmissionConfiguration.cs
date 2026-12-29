// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OurStory.Core.Entities;

namespace OurStory.Data.Configurations;

public sealed class MomentSubmissionConfiguration : IEntityTypeConfiguration<MomentSubmission> {
    public void Configure(EntityTypeBuilder<MomentSubmission> builder) {
        builder.ToTable("moment_submissions");
        builder.HasOne(x => x.Moment).WithMany().HasForeignKey(x => x.MomentId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}
