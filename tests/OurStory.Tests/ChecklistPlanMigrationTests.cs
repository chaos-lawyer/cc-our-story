// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Entities;
using Xunit;

namespace OurStory.Tests;

public sealed class ChecklistPlanMigrationTests {
    [Fact]
    public async Task 升级和回退均保留原来的清单照片与计划事项且不会凭标题自动关联() {
        await using var h = SqliteHarness.Create(createSchema: false);
        var db = h.Db;
        const string previous = "20261230025740_CoupleGames";
        await db.Database.MigrateAsync(previous);
        var (boy, girl) = await h.SeedCoupleAsync();
        var pair = await db.CoupleRelationships.Select(c => c.Id).SingleAsync();
        var when = new DateOnly(2026, 11, 20);
        var item = new ChecklistItem {
            RelationshipId = pair, Title = "一起去大理", Note = "想坐火车", Done = true, CompletedOn = when,
            Picture = new ChecklistPicture { Content = [1, 2, 3] }, Version = 4
        };
        // 旧库没有 AnniversaryOrdinal，按当时的列准备夹具。
        var plan = new SharedPlan { Id = 17, RelationshipId = pair, Title = item.Title, Kind = "travel", TargetDate = when };
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO shared_plans (Id, RelationshipId, Title, Kind, TargetDate, Archived, Version)
            VALUES ({plan.Id}, {pair}, {plan.Title}, {plan.Kind}, {when}, 0, 0)
            """);
        var task = new WeddingPlan { SharedPlanId = plan.Id, AuthorId = boy, AssignedTo = girl, Title = "选住处", Due = when };
        db.AddRange(item, task);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        await db.Database.MigrateAsync();
        Assert.Empty(await db.ChecklistPlans.ToListAsync());
        db.ChecklistPlans.Add(new ChecklistPlan { ChecklistItemId = item.Id, SharedPlanId = plan.Id });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var link = await db.ChecklistPlans.Include(l => l.Item).Include(l => l.Plan).SingleAsync();
        Assert.Equal((item.Title, plan.TargetDate), (link.Item.Title, link.Plan.TargetDate));

        await db.Database.MigrateAsync(previous);
        db.ChangeTracker.Clear();
        var wish = await db.ChecklistItems.Include(i => i.Picture).SingleAsync();
        Assert.Equal((item.Id, item.Note, item.Done, item.CompletedOn, item.Version),
            (wish.Id, wish.Note, wish.Done, wish.CompletedOn, wish.Version));
        Assert.Equal(item.Picture.Content, wish.Picture!.Content);
        var step = await db.WeddingPlans.Select(p => new { p.SharedPlanId, PlanTitle = p.SharedPlan!.Title,
            p.Title, p.AssignedTo }).SingleAsync();
        Assert.Equal((plan.Id, plan.Title, task.Title, task.AssignedTo),
            (step.SharedPlanId, step.PlanTitle, step.Title, step.AssignedTo));
        await db.Database.MigrateAsync();
        Assert.Empty(await db.ChecklistPlans.ToListAsync());
    }

    [Fact]
    public async Task 一个计划可以关联多个心愿但每个心愿只有一个计划且解除关联不删除两端() {
        await using var h = SqliteHarness.Create(createSchema: false);
        var db = h.Db;
        await db.Database.MigrateAsync();
        var couple = new CoupleRelationship();
        db.Add(couple);
        await db.SaveChangesAsync();
        var one = new ChecklistItem { RelationshipId = couple.Id, Title = "看海" };
        var two = new ChecklistItem { RelationshipId = couple.Id, Title = "坐船" };
        var plan = new SharedPlan { RelationshipId = couple.Id, Title = "青岛" };
        var other = new SharedPlan { RelationshipId = couple.Id, Title = "三亚" };
        db.AddRange(new ChecklistPlan { Item = one, Plan = plan }, new ChecklistPlan { Item = two, Plan = plan }, other);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        db.ChecklistPlans.Add(new ChecklistPlan { ChecklistItemId = one.Id, SharedPlanId = other.Id });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        db.ChangeTracker.Clear();
        Assert.Equal(2, await db.ChecklistPlans.CountAsync(l => l.SharedPlanId == plan.Id));
        await db.ChecklistPlans.Where(l => l.ChecklistItemId == two.Id).ExecuteDeleteAsync();
        Assert.Equal(2, await db.ChecklistItems.CountAsync());
        Assert.Equal(2, await db.SharedPlans.CountAsync());

        db.ChecklistPlans.Add(new ChecklistPlan { ChecklistItemId = two.Id, SharedPlanId = other.Id });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await db.ChecklistItems.Where(i => i.Id == one.Id).ExecuteDeleteAsync();
        Assert.Equal(two.Id, (await db.ChecklistPlans.SingleAsync()).ChecklistItemId);
        await db.SharedPlans.Where(p => p.Id == other.Id).ExecuteDeleteAsync();
        Assert.Empty(await db.ChecklistPlans.ToListAsync());
        Assert.Equal(two.Id, (await db.ChecklistItems.SingleAsync()).Id);
        Assert.Equal(plan.Id, (await db.SharedPlans.SingleAsync()).Id);
        Assert.Empty(await db.Database.SqlQueryRaw<string>("SELECT [table] AS Value FROM pragma_foreign_key_check").ToListAsync());
    }
}
