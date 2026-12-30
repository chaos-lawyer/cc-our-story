// Copyright (c) 2026 Keeleycenc.
// Licensed under the MIT License.
// See LICENSE file in the project root for full license information.

using Microsoft.EntityFrameworkCore;
using OurStory.Core.Entities;
using OurStory.Data.Conventions;

namespace OurStory.Data;

/// <summary>
/// 获取整站唯一的数据库上下文
///
/// 当前数据规模较小，无需采用分库分表方案
/// </summary>
public class OurStoryDbContext(DbContextOptions<OurStoryDbContext> options) : DbContext(options) {
    public DbSet<LovePact> LovePacts => Set<LovePact>();
    public DbSet<PactRevision> PactRevisions => Set<PactRevision>();
    public DbSet<PactComment> PactComments => Set<PactComment>();
    public DbSet<PactGesture> PactGestures => Set<PactGesture>();
    public DbSet<PactReflection> PactReflections => Set<PactReflection>();
    public DbSet<CoupleHabit> CoupleHabits => Set<CoupleHabit>();
    public DbSet<HabitMark> HabitMarks => Set<HabitMark>();
    public DbSet<HabitPause> HabitPauses => Set<HabitPause>();
    public DbSet<WeekendRound> WeekendRounds => Set<WeekendRound>();
    public DbSet<GameSession> GameSessions => Set<GameSession>();

    /// <summary>
    /// 获取用户数据集合
    /// </summary>
    public DbSet<User> Users => Set<User>();

    /// <summary>
    /// 获取情侣关系数据集合
    /// </summary>
    public DbSet<CoupleRelationship> CoupleRelationships => Set<CoupleRelationship>();

    /// <summary>
    /// 获取花信记录数据集合
    /// </summary>
    public DbSet<CycleRecord> CycleRecords => Set<CycleRecord>();

    /// <summary>
    /// 获取花信每日补充记录数据集合
    /// </summary>
    public DbSet<CycleDailyLog> CycleDailyLogs => Set<CycleDailyLog>();

    /// <summary>
    /// 获取动态数据集合
    /// </summary>
    public DbSet<Moment> Moments => Set<Moment>();

    public DbSet<LoveNote> LoveNotes => Set<LoveNote>();
    public DbSet<SharedPlan> SharedPlans => Set<SharedPlan>();
    public DbSet<WeddingPlan> WeddingPlans => Set<WeddingPlan>();
    public DbSet<ChecklistItem> ChecklistItems => Set<ChecklistItem>();
    public DbSet<ChecklistPlan> ChecklistPlans => Set<ChecklistPlan>();
    public DbSet<StoryCollection> StoryCollections => Set<StoryCollection>();
    public DbSet<StorySelection> StorySelections => Set<StorySelection>();
    public DbSet<ChecklistMoment> ChecklistMoments => Set<ChecklistMoment>();
    public DbSet<YearMemory> YearMemories => Set<YearMemory>();
    public DbSet<FamilyAlbum> FamilyAlbums => Set<FamilyAlbum>();
    public DbSet<FamilyPrint> FamilyPrints => Set<FamilyPrint>();
    public DbSet<PhotoCaption> PhotoCaptions => Set<PhotoCaption>();
    public DbSet<EditorDraft> EditorDrafts => Set<EditorDraft>();
    public DbSet<MomentSubmission> MomentSubmissions => Set<MomentSubmission>();
    public DbSet<SynologyBinding> SynologyBindings => Set<SynologyBinding>();
    public DbSet<SynologyReference> SynologyReferences => Set<SynologyReference>();
    public DbSet<SynologyVideoReference> SynologyVideos => Set<SynologyVideoReference>();

    /// <summary>
    /// 获取纪念日数据集合
    /// </summary>
    public DbSet<Anniversary> Anniversaries => Set<Anniversary>();

    /// <summary>
    /// 获取评论数据集合
    /// </summary>
    public DbSet<Comment> Comments => Set<Comment>();

    /// <summary>
    /// 获取心跳数据集合
    /// </summary>
    public DbSet<Heartbeat> Heartbeats => Set<Heartbeat>();

    /// <summary>
    /// 获取设置数据集合
    /// </summary>
    public DbSet<SettingEntry> Settings => Set<SettingEntry>();

    /// <summary>
    /// 获取心点记录数据集合
    /// </summary>
    public DbSet<HeartPointEntry> HeartPointEntries => Set<HeartPointEntry>();

    /// <summary>
    /// 获取商店物品数据集合
    /// </summary>
    public DbSet<ShopItem> ShopItems => Set<ShopItem>();

    /// <summary>
    /// 获取商店预设数据集合
    /// </summary>
    public DbSet<ShopPreset> ShopPresets => Set<ShopPreset>();

    /// <summary>
    /// 获取推送设备数据集合
    /// </summary>
    public DbSet<PushDevice> PushDevices => Set<PushDevice>();

    /// <summary>
    /// 获取通知设置数据集合
    /// </summary>
    public DbSet<NotificationSetting> NotificationSettings => Set<NotificationSetting>();

    /// <summary>
    /// 获取心有灵犀题目数据集合
    /// </summary>
    public DbSet<AffinityQuestion> AffinityQuestions => Set<AffinityQuestion>();

    /// <summary>
    /// 获取心有灵犀题目选项数据集合
    /// </summary>
    public DbSet<AffinityQuestionOption> AffinityQuestionOptions => Set<AffinityQuestionOption>();

    /// <summary>
    /// 获取心有灵犀每日题目数据集合
    /// </summary>
    public DbSet<AffinityDailyQuestion> AffinityDailyQuestions => Set<AffinityDailyQuestion>();

    /// <summary>
    /// 获取心有灵犀答案数据集合
    /// </summary>
    public DbSet<AffinityAnswer> AffinityAnswers => Set<AffinityAnswer>();

    /// <summary>
    /// 执行模型创建配置
    /// </summary>
    protected override void OnModelCreating(ModelBuilder modelBuilder) {
        base.OnModelCreating(modelBuilder);
        _ = modelBuilder.ApplyConfigurationsFromAssembly(typeof(OurStoryDbContext).Assembly);

        modelBuilder.Entity<GameSession>(e => {
            e.ToTable("game_sessions");
            e.HasKey(g => new { g.RelationshipId, g.Kind, g.LocalUserId });
            e.HasOne<CoupleRelationship>().WithMany().HasForeignKey(g => g.RelationshipId);
            e.Property(g => g.RoundId).IsConcurrencyToken();
            e.Property(g => g.Version).IsConcurrencyToken();
        });

        modelBuilder.Entity<LoveNote>(e => {
            e.Property(n => n.Version).IsConcurrencyToken();
            e.HasIndex(n => new { n.RecipientId, n.SentAt });
            e.HasIndex(n => new { n.SentAt, n.AutoSend, n.OpenOn });
        });
        modelBuilder.Entity<SharedPlan>(e => {
            e.ToTable("shared_plans");
            e.Property(p => p.Title).HasMaxLength(80);
            e.Property(p => p.Kind).HasMaxLength(20);
            e.Property(p => p.Version).IsConcurrencyToken();
            e.HasOne<CoupleRelationship>().WithMany().HasForeignKey(p => p.RelationshipId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(p => p.Anniversary).WithMany().HasForeignKey(p => p.AnniversaryId).OnDelete(DeleteBehavior.SetNull);
            e.Property(p => p.AnniversaryOrdinal).HasDefaultValue(0);
            e.HasIndex(p => new { p.RelationshipId, p.AnniversaryId, p.AnniversaryOrdinal }).IsUnique();
        });
        modelBuilder.Entity<WeddingPlan>(e => {
            e.Property(p => p.Version).IsConcurrencyToken();
            e.HasOne(p => p.SharedPlan).WithMany().HasForeignKey(p => p.SharedPlanId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(p => p.Anniversary).WithMany().HasForeignKey(p => p.AnniversaryId).OnDelete(DeleteBehavior.SetNull);
        });
        modelBuilder.Entity<YearMemory>().HasKey(x => new { x.UserId, x.Year });
        modelBuilder.Entity<PhotoCaption>().HasKey(x => new { x.AuthorId, x.Photo });
        modelBuilder.Entity<FamilyAlbum>(e => {
            e.HasMany(a => a.Photos).WithOne().HasForeignKey(p => p.AlbumId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(a => a.ShareKey).IsUnique();
            e.Property(a => a.ShareKey).IsConcurrencyToken();
        });

        // 在实体映射完成后遍历模型，并将所有时间戳列转换为整数类型
        TimestampConverters.Apply(modelBuilder);
    }
}
