// Licensed under the MIT License.
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Data;
using Xunit;

namespace OurStory.Tests;

public sealed class SharedPlanMigrationTests {
    [Fact]
    public async Task 旧事项按关系和纪念日分组并保留原有分工选择和未归类事项() {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        await using var db = new OurStoryDbContext(
            new DbContextOptionsBuilder<OurStoryDbContext>().UseSqlite(connection).Options);
        const string previous = "20261230022443_LovePacts";
        await db.Database.MigrateAsync(previous);

        var couple = new CoupleRelationship();
        var other = new CoupleRelationship { IsActive = false };
        var him = new User { UserName = "him", Role = UserRole.Boy, CoupleRelationship = couple };
        var her = new User { UserName = "her", Role = UserRole.Girl, CoupleRelationship = couple };
        var past = new User { UserName = "past", CoupleRelationship = other };
        var single = new User { UserName = "single" };
        var date = new DateOnly(2027, 5, 20);
        var promise = new Anniversary { Title = "一起领证", Kind = AnniversaryKind.Promise, AnniversaryDate = date };
        var travel = new Anniversary { Title = "去看海", Kind = AnniversaryKind.Travel, AnniversaryDate = date };
        var birthday = new Anniversary { Title = "过生日", Kind = AnniversaryKind.Birthday, AnniversaryDate = date };
        db.AddRange(him, her, past, single, promise, travel, birthday,
            new Anniversary { Title = "只有日子", Kind = AnniversaryKind.Wedding, AnniversaryDate = date });
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO WeddingPlans (Id, AuthorId, AnniversaryId, AssignedTo, Due, Title, Memo, Done, RemindWeek,
                IsDecision, OptionA, OptionB, PhotoA, BoyChoice, GirlChoice, BoyReason, GirlReason, Version)
            VALUES
                (1, {him.Id}, {promise.Id}, {her.Id}, '2027-05-07', '选鞋', '原话', 1, 1,
                 1, '皮鞋', '帆布鞋', '/a.jpg', 'B', 'B', '舒服', '好看', 8),
                (2, {her.Id}, {promise.Id}, NULL, '2027-05-08', '花', '', 0, 0, 0, '', '', NULL, NULL, NULL, '', '', 0),
                (3, {her.Id}, {travel.Id}, NULL, '2027-05-08', '订票', '', 0, 0, 0, '', '', NULL, NULL, NULL, '', '', 0),
                (4, {him.Id}, NULL, NULL, '2027-05-08', '一起吃饭', '', 0, 0, 0, '', '', NULL, NULL, NULL, '', '', 0),
                (5, {past.Id}, {promise.Id}, NULL, '2027-05-08', '旧事', '', 0, 0, 0, '', '', NULL, NULL, NULL, '', '', 0),
                (6, {single.Id}, {promise.Id}, NULL, '2027-05-08', '其他', '', 0, 0, 0, '', '', NULL, NULL, NULL, '', '', 0),
                (7, {her.Id}, {birthday.Id}, NULL, '2027-05-08', '蛋糕', '', 0, 0, 0, '', '', NULL, NULL, NULL, '', '', 0);
            """);
        await db.Database.MigrateAsync();
        var tasks = await db.WeddingPlans.AsNoTracking().Include(w => w.SharedPlan).ToDictionaryAsync(w => w.Id);
        Assert.Equal(7, tasks.Count);
        Assert.Equal(4, await db.SharedPlans.CountAsync());
        var first = tasks[1];
        Assert.Equal(couple.Id, first.SharedPlan!.RelationshipId);
        Assert.Equal(("wedding", promise.Title, (DateOnly?)date),
            (first.SharedPlan.Kind, first.SharedPlan.Title, first.SharedPlan.TargetDate));
        Assert.Equal(promise.Id, first.AnniversaryId);
        Assert.Equal(promise.Id, first.SharedPlan.AnniversaryId);
        Assert.Equal(0, first.SharedPlan.AnniversaryOrdinal);
        Assert.Equal(her.Id, first.AssignedTo);
        Assert.Equal(new DateOnly(2027, 5, 7), first.Due);
        Assert.True(first.IsDecision && first.RemindWeek && first.Done);
        Assert.Equal(("B", "B", "舒服", "好看", "/a.jpg", "原话", 8),
            (first.BoyChoice, first.GirlChoice, first.BoyReason, first.GirlReason, first.PhotoA, first.Memo, first.Version));
        Assert.Equal(first.SharedPlanId, tasks[2].SharedPlanId);
        Assert.Equal("travel", tasks[3].SharedPlan!.Kind);
        Assert.Null(tasks[4].SharedPlanId);
        Assert.Equal(other.Id, tasks[5].SharedPlan!.RelationshipId);
        Assert.Null(tasks[6].SharedPlanId);
        Assert.Equal("custom", tasks[7].SharedPlan!.Kind);

        await db.Database.MigrateAsync(previous);
        Assert.Equal(7, await db.WeddingPlans.CountAsync());
    }

    [Fact]
    public async Task 同一关系可以有多个独立计划但同一次周年只能关联一次且删除日子不丢事项() {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        await using var db = new OurStoryDbContext(
            new DbContextOptionsBuilder<OurStoryDbContext>().UseSqlite(connection).Options);
        await db.Database.MigrateAsync();
        var couple = new CoupleRelationship();
        var day = new Anniversary { Title = "婚礼", AnniversaryDate = new DateOnly(2027, 5, 20) };
        db.AddRange(couple, day);
        await db.SaveChangesAsync();
        var plan = new SharedPlan { RelationshipId = couple.Id, AnniversaryId = day.Id, Title = day.Title };
        db.AddRange(new WeddingPlan { SharedPlan = plan, Title = "试衣服", AnniversaryId = day.Id },
            new SharedPlan { RelationshipId = couple.Id, Title = "备考" },
            new SharedPlan { RelationshipId = couple.Id, Title = "旅行" });
        await db.SaveChangesAsync();
        db.SharedPlans.Add(new SharedPlan { RelationshipId = couple.Id, AnniversaryId = day.Id,
            AnniversaryOrdinal = 1, TargetDate = day.AnniversaryDate.AddYears(1), Title = "一周年" });
        await db.SaveChangesAsync();
        db.SharedPlans.Add(new SharedPlan { RelationshipId = couple.Id, AnniversaryId = day.Id,
            AnniversaryOrdinal = 1, Title = "重复" });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        await db.Anniversaries.Where(a => a.Id == day.Id).ExecuteDeleteAsync();
        var task = await db.WeddingPlans.Include(w => w.SharedPlan).SingleAsync();
        Assert.Null(task.AnniversaryId);
        Assert.Null(task.SharedPlan!.AnniversaryId);
        Assert.Equal(plan.Id, task.SharedPlanId);
        Assert.Equal(4, await db.SharedPlans.CountAsync());
        Assert.All(await db.SharedPlans.ToListAsync(), p => Assert.Null(p.AnniversaryId));
    }
}
