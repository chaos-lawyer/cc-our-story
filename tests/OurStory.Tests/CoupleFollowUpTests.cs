// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Entities;
using OurStory.Web.Infrastructure;
using Xunit;

namespace OurStory.Tests;

public sealed class CoupleFollowUpTests {
    [Fact]
    public async Task 等待确认不消耗分享时间且不能重复延长或替别人批准() {
        await using var h = SqliteHarness.Create();
        var (one, two) = await h.SeedCoupleAsync();
        var start = new DateTimeOffset(2026, 12, 30, 8, 0, 0, TimeSpan.Zero);
        FamilyAlbum Album() => new() { CreatorId = one, ReviewerId = two, Title = "我们的婚礼", ShareDays = 1,
            Expires = start.AddDays(FamilySharing.ReviewDays), Photos = [new() { Content = [1] }] };
        var album = Album();
        var waiting = Album();
        var legacy = new FamilyAlbum { CreatorId = one, Expires = start.AddHours(3), Title = "旧相册" };
        h.Db.AddRange(album, waiting, legacy);
        await h.Db.SaveChangesAsync();
        Assert.False(FamilySharing.Approve(waiting, two, one, waiting.Expires));
        Assert.False(FamilySharing.Approve(album, one, two, start));
        Assert.False(FamilySharing.Approve(album, two + 1, one, start));
        Assert.False(await h.Db.FamilyAlbums.ForPair(one, two + 1).AnyAsync(a => a.Id == album.Id));
        Assert.True(await h.Db.FamilyAlbums.ForPair(two, one).AnyAsync(a => a.Id == album.Id));
        Assert.Null(album.ShareKey);
        var reviewed = start.AddHours(35);
        Assert.True(FamilySharing.Approve(album, two, one, reviewed));
        Assert.NotNull(album.ShareKey);
        Assert.False(FamilySharing.Approve(album, two, one, reviewed.AddHours(1)));
        Assert.Equal(reviewed.AddDays(1), album.Expires);
        await h.Db.SaveChangesAsync();
        Assert.Equal(0, await FamilySharing.ClearPendingAsync(h.Db, reviewed, default));
        Assert.Equal(1, await FamilySharing.ClearPendingAsync(h.Db, waiting.Expires, default));
        Assert.Equal(2, await h.Db.FamilyAlbums.CountAsync());
        Assert.Equal(album.Id, (await h.Db.FamilyPrints.SingleAsync()).AlbumId);
    }

    [Fact]
    public async Task 原信件旧相册与故事集可升级且多周年回退仍保留分工() {
        await using var h = SqliteHarness.Create(false);
        var db = h.Db;
        const string previous = "20261230031137_ChecklistPlans";
        await db.Database.MigrateAsync(previous);
        var (one, two) = await h.SeedCoupleAsync();
        var pair = await db.CoupleRelationships.Select(p => p.Id).SingleAsync();
        var original = new Anniversary { Title = "第一次牵手", AnniversaryDate = new(2024, 1, 5), RepeatYearly = true };
        db.Add(original);
        await db.SaveChangesAsync();
        var key = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO FamilyAlbums (Id,CreatorId,Title,ApprovedBy,Expires,ShareKey)
                VALUES ({Guid.NewGuid()},{one},'婚礼',{two},2000000000000,{key});
            INSERT INTO LoveNotes (Id,SenderId,RecipientId,Body,OpenOn,AutoSend,SentAt,Seen,Version)
                VALUES ({Guid.NewGuid()},{one},{two},'下班见','2026-12-30',0,1800000000000,0,1);
            INSERT INTO shared_plans (Id,RelationshipId,Title,Kind,AnniversaryId,TargetDate,Archived,Version)
                VALUES (17,{pair},'牵手','custom',{original.Id},'2024-01-05',0,1);
            INSERT INTO story_collections (Id,RelationshipId,CreatedById,Title,IsTrip,CreatedAt,Version)
                VALUES (15,{pair},{one},'大理',1,1800000000000,1);
            INSERT INTO story_selections (CollectionId,AnniversaryId,Photo) VALUES (15,{original.Id},'');
            """);
        db.ChangeTracker.Clear();
        await db.Database.MigrateAsync();
        var old = await db.FamilyAlbums.SingleAsync();
        Assert.Null(old.ShareDays);
        Assert.Equal(key, old.ShareKey);
        Assert.Equal(2000000000000, old.Expires.ToUnixTimeMilliseconds());
        var letter = await db.LoveNotes.SingleAsync();
        Assert.False(letter.Seen || letter.ReplyLater);
        Assert.Equal("下班见", letter.Body);
        Assert.Null((await db.StoryCollections.SingleAsync()).SharedPlanId);
        Assert.Equal(0, (await db.SharedPlans.SingleAsync()).AnniversaryOrdinal);
        var plan = new SharedPlan { RelationshipId = pair, Title = "三周年", AnniversaryOrdinal = 3,
            AnniversaryId = original.Id, TargetDate = new(2027, 1, 5) };
        db.Add(new WeddingPlan { SharedPlan = plan, AnniversaryId = original.Id, Due = plan.TargetDate.Value,
            Title = "订餐厅", AssignedTo = one, AuthorId = two });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await db.Database.MigrateAsync(previous);
        var task = await db.WeddingPlans.SingleAsync();
        Assert.Null(task.AnniversaryId);
        Assert.Equal(one, task.AssignedTo);
        Assert.Equal(plan.Id, task.SharedPlanId);
        Assert.Single(await db.StorySelections.ToListAsync());
        await db.Database.MigrateAsync();
        var restored = await db.SharedPlans.FindAsync(plan.Id);
        Assert.Null(restored!.AnniversaryId);
        Assert.Equal(plan.TargetDate, restored.TargetDate);
        Assert.Empty(await db.Database.SqlQueryRaw<string>("SELECT [table] AS Value FROM pragma_foreign_key_check").ToListAsync());
    }
}
