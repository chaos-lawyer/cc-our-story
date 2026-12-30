// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OurStory.Core.Entities;

namespace OurStory.Data.Configurations;

public sealed class TogetherConfiguration :
    IEntityTypeConfiguration<CoupleHabit>, IEntityTypeConfiguration<HabitMark>,
    IEntityTypeConfiguration<HabitPause>, IEntityTypeConfiguration<WeekendRound> {
    public void Configure(EntityTypeBuilder<CoupleHabit> e) {
        e.ToTable("couple_habits");
        e.Property(h => h.Title).HasMaxLength(60);
        e.Property(h => h.Version).IsConcurrencyToken();
        e.HasOne<CoupleRelationship>().WithMany().HasForeignKey(h => h.RelationshipId);
        e.HasMany(h => h.Marks).WithOne().HasForeignKey(m => m.HabitId);
        e.HasMany(h => h.Pauses).WithOne().HasForeignKey(p => p.HabitId);
    }

    public void Configure(EntityTypeBuilder<HabitMark> e) {
        e.ToTable("habit_marks");
        e.HasKey(m => new { m.HabitId, m.Day, m.UserId });
        e.HasOne<User>().WithMany().HasForeignKey(m => m.UserId);
        e.Property(m => m.Count).IsConcurrencyToken();
    }

    public void Configure(EntityTypeBuilder<HabitPause> e) {
        e.ToTable("habit_pauses");
        e.HasIndex(p => new { p.HabitId, p.From });
    }

    public void Configure(EntityTypeBuilder<WeekendRound> e) {
        e.ToTable("weekend_rounds");
        e.HasKey(r => new { r.RelationshipId, r.Saturday });
        e.Property(r => r.Version).IsConcurrencyToken();
        e.HasOne<CoupleRelationship>().WithMany().HasForeignKey(r => r.RelationshipId);
        e.HasOne<ShopItem>().WithMany().HasForeignKey(r => r.ShopItemId).OnDelete(DeleteBehavior.SetNull);
        e.HasOne<ChecklistItem>().WithMany().HasForeignKey(r => r.ChecklistItemId).OnDelete(DeleteBehavior.SetNull);
    }
}
