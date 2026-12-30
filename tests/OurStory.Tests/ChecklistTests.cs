// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Entities;
using OurStory.Web.Infrastructure;
using Xunit;

namespace OurStory.Tests;

public sealed class ChecklistTests {
    [Fact]
    public async Task UpgradeDoesNotSeedExamplesOrOverwriteOldPlans() {
        await using var h = SqliteHarness.Create(createSchema: false);
        await h.Db.Database.MigrateAsync("20261230005943_SharedHome");
        var (boy, girl) = await h.SeedCoupleAsync();
        // SharedHome 版本尚无 SharedPlanId，按当时的列写入旧记录。
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO WeddingPlans (AuthorId, Title, Due, Memo, Done, RemindWeek, IsDecision,
                OptionA, OptionB, BoyReason, GirlReason, Version)
            VALUES ({girl}, '订捧花', {TestDoubles.Clock().Today}, '', 0, 0, 0, '', '', '', '', 0)
            """);
        await h.Db.Database.MigrateAsync();
        var list = new CoupleChecklist(h.Db, TestDoubles.Clock());
        Assert.Equal((0, 0), await list.ProgressAsync(boy, default));
        Assert.True((await list.AddAsync(girl, [new("看日出")], default)).Saved);
        await using var other = h.CreateContext();
        await other.Database.MigrateAsync();
        Assert.Equal("订捧花", (await other.WeddingPlans.SingleAsync()).Title);
        Assert.Equal("看日出", (await other.ChecklistItems.SingleAsync()).Title);
        Assert.Empty(await other.Database.SqlQueryRaw<string>("SELECT [table] AS Value FROM pragma_foreign_key_check").ToListAsync());
    }

    [Fact]
    public async Task BatchPreservesOldChecksWithoutInventingDatesAndRejectsInvalidBatch() {
        await using var h = SqliteHarness.Create();
        var (boy, girl) = await h.SeedCoupleAsync();
        var list = new CoupleChecklist(h.Db, TestDoubles.Clock());
        var lines = CoupleChecklist.ParseLines("  采草莓  \r\n - [X] 看海 \r\n\n[ ] 去听音乐会\n看海");
        Assert.True((await list.AddAsync(girl, lines, default)).Saved);
        var rows = await list.RowsAsync(boy, false, default);
        Assert.Equal(["采草莓", "看海", "去听音乐会"], rows.Select(r => r.Title));
        Assert.True(rows[1].Done);
        Assert.Null(rows[1].CompletedOn);
        Assert.Equal((1, 3), await list.ProgressAsync(boy, default));
        Assert.False((await list.AddAsync(girl, [new("吃蛋糕"), new(new string('长', 101))], default)).Saved);
        Assert.False((await list.AddAsync(girl, CoupleChecklist.ParseLines("- [x]   "), default)).Saved);
        Assert.Equal(3, await h.Db.ChecklistItems.CountAsync());
    }

    [Fact]
    public async Task CustomizingIdeaIsSharedAndLaterSelectionsWillNotOverwriteIt() {
        await using var h = SqliteHarness.Create();
        var (boy, girl) = await h.SeedCoupleAsync();
        var list = new CoupleChecklist(h.Db, TestDoubles.Clock());
        var ideas = ChecklistIdeas.All.Select(i => new ChecklistLine(i.Title, IdeaId: i.Id)).ToArray();
        Assert.Equal(100, ideas.Length);
        Assert.Equal(100, ideas.Select(i => i.IdeaId).Distinct().Count());
        Assert.True((await list.AddAsync(boy, ideas, default)).Saved);
        var item = (await list.RowsAsync(girl, false, default)).First();
        Assert.True((await list.ChangeAsync(girl, item.Id, item.Version, "edit",
            new("去河边散步", "老地方", null, null, false), default)).Saved);
        Assert.False((await list.AddAsync(boy, ideas, default)).Saved);
        Assert.Equal(100, (await list.UsedIdeasAsync(boy, default)).Count);
        Assert.Equal("去河边散步", (await list.RowsAsync(boy, false, default)).First().Title);
        Assert.Equal((0, 100), await list.ProgressAsync(girl, default));
    }

    [Fact]
    public async Task PhotoRequiresActiveMembershipAndCurrentVersionEvenAfterRestore() {
        await using var h = SqliteHarness.Create();
        var (boy, girl) = await h.SeedCoupleAsync();
        var list = new CoupleChecklist(h.Db, TestDoubles.Clock());
        var clock = TestDoubles.Clock();
        var id = (await list.AddAsync(boy, [new("骑车穿过小巷")], default)).Focus!.Value;
        Assert.False((await list.ChangeAsync(girl, id, 1, "edit", new("明天", "", clock.Today.AddDays(1), null, false), default)).Saved);
        byte[] data = [1, 2, 3];
        Assert.True((await list.ChangeAsync(girl, id, 1, "edit", new("一起骑车", "", clock.Today, data, false), default)).Saved);
        Assert.Equal(data, await list.PhotoAsync(boy, id, 2, default));
        Assert.Equal((1, 1), await list.ProgressAsync(boy, default));
        Assert.Null(await list.PhotoAsync(0, id, 2, default));
        Assert.False((await list.ChangeAsync(boy, id, 1, "remove", null, default)).Saved);
        Assert.False((await list.ChangeAsync(boy, id, 2, "purge", null, default)).Saved);
        Assert.True((await list.ChangeAsync(boy, id, 2, "remove", null, default)).Saved);
        Assert.Equal((0, 0), await list.ProgressAsync(girl, default));
        Assert.Null(await list.PhotoAsync(girl, id, 3, default));
        Assert.True((await list.ChangeAsync(girl, id, 3, "restore", null, default)).Saved);
        Assert.Null(await list.PhotoAsync(boy, id, 2, default));
        Assert.Equal(data, await list.PhotoAsync(boy, id, 4, default));
        var user = await h.Db.Users.SingleAsync(u => u.Id == boy);
        user.CoupleRelationship = new CoupleRelationship();
        await h.Db.SaveChangesAsync();
        Assert.Empty(await list.RowsAsync(boy, false, default));
        Assert.Null(await list.PhotoAsync(boy, id, 4, default));
        Assert.False((await list.ChangeAsync(boy, id, 4, "remove", null, default)).Saved);
        Assert.True((await list.ChangeAsync(girl, id, 4, "remove", null, default)).Saved);
        Assert.True((await list.ChangeAsync(girl, id, 5, "purge", null, default)).Saved);
        Assert.Empty(await h.Db.Set<ChecklistPicture>().ToListAsync());
    }

    [Fact]
    public async Task MovingChangesBothVersionsAndDisabledAccountsCannotReadOrWrite() {
        await using var h = SqliteHarness.Create();
        var (boy, girl) = await h.SeedCoupleAsync();
        var list = new CoupleChecklist(h.Db, TestDoubles.Clock());
        await list.AddAsync(boy, [new("爬山"), new("野餐")], default);
        var rows = await list.RowsAsync(boy, false, default);
        Assert.True((await list.ChangeAsync(girl, rows[1].Id, 1, "up", null, default)).Saved);
        var changed = await list.RowsAsync(boy, false, default);
        Assert.Equal(["野餐", "爬山"], changed.Select(i => i.Title));
        Assert.All(changed, row => Assert.Equal(2, row.Version));
        (await h.Db.Users.SingleAsync(u => u.Id == boy)).IsActive = false;
        await h.Db.SaveChangesAsync();
        Assert.False(await list.AllowedAsync(boy, default));
        Assert.False((await list.AddAsync(boy, [new("吃西瓜")], default)).Saved);
        (await h.Db.CoupleRelationships.SingleAsync()).IsActive = false;
        await h.Db.SaveChangesAsync();
        Assert.Empty(await list.RowsAsync(girl, false, default));
    }
}
