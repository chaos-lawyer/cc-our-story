// Licensed under the MIT License.
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Entities;
using OurStory.Data;
using OurStory.Services.Anniversaries;
using OurStory.Web.Infrastructure;
using OurStory.Web.Synology;
using System.Security.Claims;
using Xunit;
using NewPlan = OurStory.Web.Pages.Plans.NewModel;
using PlanDetail = OurStory.Web.Pages.Plans.DetailModel;

namespace OurStory.Tests;

public sealed class ChecklistPlanFlowTests {
    private static PageContext PageFor(int user) => new() {
        HttpContext = new DefaultHttpContext {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.ToString())], "test"))
        }
    };

    private static NewPlan New(OurStoryDbContext db, int user) {
        var clock = TestDoubles.Clock();
        var dates = new AnniversaryService(db, clock, TestDoubles.Markdown(), TestDoubles.NoPoints(),
            TestDoubles.Notifications(), new SettingsStub());
        return new(db, new TogetherService(db, clock), dates) { PageContext = PageFor(user) };
    }

    private static PlanDetail Detail(OurStoryDbContext db, int user) {
        var clock = TestDoubles.Clock();
        var queue = TestDoubles.Notifications();
        return new(db, new MemoryBook(db, clock, null!, new SynologyOptions(null)),
            new Mailbox(db, clock, queue), clock, new TogetherService(db, clock), queue,
            new AnniversaryService(db, clock, TestDoubles.Markdown(), TestDoubles.NoPoints(), queue, new SettingsStub())) { PageContext = PageFor(user) };
    }

    private static Task<ChecklistItem> Read(OurStoryDbContext db, int id) =>
        db.ChecklistItems.AsNoTracking().SingleAsync(i => i.Id == id);

    [Fact]
    public async Task 两人同时打开同一心愿只生成一份计划和一个纪念日() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var db = h.Db;
        var wish = new ChecklistItem { RelationshipId = await db.CoupleRelationships.Select(r => r.Id).SingleAsync(),
            Title = "一起去大理看洱海", Note = "挑一个能慢慢散步的清晨" };
        db.Add(wish);
        await db.SaveChangesAsync();
        var version = wish.Version;
        await using var second = h.CreateContext();
        foreach (var draft in new[] { New(db, a), New(second, b) }) {
            Assert.IsType<PageResult>(await draft.OnGetAsync(null, null, default, wish.Id));
            Assert.Equal(wish.Title, draft.Title);
            Assert.Equal("travel", draft.Kind.Key);
        }
        Assert.Empty(await db.SharedPlans.ToListAsync());
        var date = new DateOnly(2029, 5, 20);
        var first = await New(db, a).OnPostAsync("travel", "大理四日游", date, true, null, default, wish.Id, version);
        var retry = await New(second, b).OnPostAsync("custom", "另一个名字", date.AddDays(3), true, null, default, wish.Id, version);
        var plan = await db.SharedPlans.AsNoTracking().SingleAsync();
        Assert.Equal(PlanBook.Link(plan.Id), Assert.IsType<LocalRedirectResult>(first).Url);
        Assert.Equal(PlanBook.Link(plan.Id), Assert.IsType<LocalRedirectResult>(retry).Url);
        Assert.Equal("大理四日游", plan.Title);
        Assert.Equal("travel", plan.Kind);
        Assert.Equal(date, plan.TargetDate);
        Assert.Equal((await db.Anniversaries.SingleAsync()).Id, plan.AnniversaryId);
        var link = await db.ChecklistPlans.AsNoTracking().SingleAsync();
        Assert.Equal(wish.Id, link.ChecklistItemId);
        Assert.Equal(plan.Id, link.SharedPlanId);
        var current = await Read(db, wish.Id);
        Assert.False(current.Done);
        Assert.Null(current.CompletedOn);
        Assert.Equal("一起去大理看洱海", current.Title);
        Assert.Equal("挑一个能慢慢散步的清晨", current.Note);
    }

    [Fact]
    public async Task 多个心愿可共用计划且完成和解绑只影响所选心愿() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var db = h.Db;
        var pair = await db.CoupleRelationships.Select(r => r.Id).SingleAsync();
        var plan = new SharedPlan { RelationshipId = pair, Kind = "travel", Title = "云南之行" };
        var first = new ChecklistItem { RelationshipId = pair, Title = "去大理" };
        var next = new ChecklistItem { RelationshipId = pair, Title = "去丽江" };
        db.AddRange(plan, first, next);
        await db.SaveChangesAsync();
        foreach (var item in new[] { first, next }) {
            var created = await New(db, a).OnPostLinkAsync(item.Id, item.Version, plan.Id, default);
            Assert.Equal(PlanBook.Link(plan.Id), Assert.IsType<LocalRedirectResult>(created).Url);
        }
        var before = await Read(db, first.Id);
        var retry = await New(db, b).OnPostLinkAsync(first.Id, before.Version, plan.Id, default);
        Assert.Equal(PlanBook.Link(plan.Id), Assert.IsType<LocalRedirectResult>(retry).Url);
        Assert.Equal(2, await db.ChecklistPlans.CountAsync());
        var linked = await Read(db, first.Id);
        var complete = await Detail(db, b).OnPostWishAsync(plan.Id, first.Id, linked.Version, "complete", default);
        Assert.Equal(PlanBook.Link(plan.Id), Assert.IsType<LocalRedirectResult>(complete).Url);
        await Detail(db, a).OnPostWishAsync(plan.Id, first.Id, linked.Version, "complete", default);
        var done = await Read(db, first.Id);
        Assert.True(done.Done);
        Assert.Equal(TestDoubles.Clock().Today, done.CompletedOn);
        Assert.False((await Read(db, next.Id)).Done);
        var removed = await Detail(db, a).OnPostWishAsync(plan.Id, first.Id, done.Version, "unlink", default);
        Assert.Equal(PlanBook.Link(plan.Id), Assert.IsType<LocalRedirectResult>(removed).Url);
        Assert.Equal(next.Id, (await db.ChecklistPlans.AsNoTracking().SingleAsync()).ChecklistItemId);
        Assert.Equal(plan.Id, (await db.SharedPlans.AsNoTracking().SingleAsync()).Id);
        Assert.Equal(done.CompletedOn, (await Read(db, first.Id)).CompletedOn);
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("remove")]
    [InlineData("toggle")]
    public async Task 过期表单不能用已变更的心愿创建计划或关联已有计划(string action) {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var db = h.Db;
        var pair = await db.CoupleRelationships.Select(r => r.Id).SingleAsync();
        var wish = new ChecklistItem { RelationshipId = pair, Title = "去大理" };
        var existing = new SharedPlan { RelationshipId = pair, Title = "云南之行" };
        db.AddRange(wish, existing);
        await db.SaveChangesAsync();
        var oldVersion = wish.Version;
        await using var other = h.CreateContext();
        var changed = await new CoupleChecklist(other, TestDoubles.Clock()).ChangeAsync(b, wish.Id, oldVersion,
            action, action == "edit" ? new ChecklistEdit("去昆明", "", null, null, false) : null, default);
        Assert.True(changed.Saved);
        db.ChangeTracker.Clear();
        var current = await Read(db, wish.Id);
        await New(db, a).OnPostAsync("travel", "大理", new DateOnly(2029, 5, 20), true, null, default, wish.Id, oldVersion);
        await New(db, a).OnPostLinkAsync(wish.Id, oldVersion, existing.Id, default);
        if (action == "remove") {
            await New(db, a).OnPostAsync("travel", "大理", null, false, null, default, wish.Id, current.Version);
            await New(db, a).OnPostLinkAsync(wish.Id, current.Version, existing.Id, default);
        }
        Assert.Empty(await db.ChecklistPlans.ToListAsync());
        Assert.Empty(await db.Anniversaries.ToListAsync());
        Assert.Equal(existing.Id, (await db.SharedPlans.SingleAsync()).Id);
        Assert.Equal(current.Version, (await Read(db, wish.Id)).Version);
    }

    [Fact]
    public async Task 不能跨关系读取或关联也不能通过错误的计划修改心愿() {
        await using var h = SqliteHarness.Create();
        var (a, _) = await h.SeedCoupleAsync();
        var db = h.Db;
        var pair = await db.CoupleRelationships.Select(r => r.Id).SingleAsync();
        var other = new CoupleRelationship();
        db.Add(other);
        await db.SaveChangesAsync();
        var wish = new ChecklistItem { RelationshipId = pair, Title = "取车票" };
        var foreignWish = new ChecklistItem { RelationshipId = other.Id, Title = "别人的心愿" };
        var plan = new SharedPlan { RelationshipId = pair, Title = "春游" };
        var foreign = new SharedPlan { RelationshipId = other.Id, Title = "别人的计划" };
        var archived = new SharedPlan { RelationshipId = pair, Title = "去年的旅行", Archived = true };
        db.AddRange(wish, foreignWish, plan, foreign, archived);
        await db.SaveChangesAsync();
        var draft = New(db, a);
        await draft.OnGetAsync(null, null, default, foreignWish.Id);
        Assert.NotEqual(foreignWish.Title, draft.Title);
        await New(db, a).OnPostAsync("travel", "不能创建", null, false, null, default, foreignWish.Id, foreignWish.Version);
        await New(db, a).OnPostLinkAsync(foreignWish.Id, foreignWish.Version, plan.Id, default);
        await New(db, a).OnPostLinkAsync(wish.Id, wish.Version, foreign.Id, default);
        await New(db, a).OnPostLinkAsync(wish.Id, wish.Version, archived.Id, default);
        Assert.Empty(await db.ChecklistPlans.ToListAsync());
        Assert.Equal(3, await db.SharedPlans.CountAsync());

        db.Add(new ChecklistPlan { Item = foreignWish, Plan = foreign });
        await db.SaveChangesAsync();
        foreach (var action in new[] { "complete", "unlink" }) {
            await Detail(db, a).OnPostWishAsync(foreign.Id, foreignWish.Id, foreignWish.Version, action, default);
            await Detail(db, a).OnPostWishAsync(plan.Id, foreignWish.Id, foreignWish.Version, action, default);
            await Detail(db, a).OnPostWishAsync(plan.Id, wish.Id, wish.Version, action, default);
        }
        Assert.False((await Read(db, foreignWish.Id)).Done);
        Assert.False((await Read(db, wish.Id)).Done);
        Assert.Equal(foreignWish.Id, (await db.ChecklistPlans.SingleAsync()).ChecklistItemId);
    }

    [Fact]
    public async Task 回收站暂时隐藏关联恢复后仍可在原计划找到() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var db = h.Db;
        var pair = await db.CoupleRelationships.Select(r => r.Id).SingleAsync();
        var plan = new SharedPlan { RelationshipId = pair, Title = "去看雪" };
        var wish = new ChecklistItem { RelationshipId = pair, Title = "滑雪" };
        db.Add(new ChecklistPlan { Item = wish, Plan = plan });
        await db.SaveChangesAsync();
        var checklist = new CoupleChecklist(db, TestDoubles.Clock());
        Assert.True((await checklist.ChangeAsync(a, wish.Id, wish.Version, "remove", null, default)).Saved);
        Assert.Empty((await checklist.PlansAsync(b, [wish.Id], default))!);
        await Detail(db, b).OnPostWishAsync(plan.Id, wish.Id, wish.Version, "complete", default);
        Assert.False((await Read(db, wish.Id)).Done);
        Assert.True((await checklist.ChangeAsync(b, wish.Id, wish.Version, "restore", null, default)).Saved);
        Assert.Equal(plan.Id, (await checklist.PlansAsync(a, [wish.Id], default))![wish.Id].Project);
        Assert.Single(await db.ChecklistPlans.ToListAsync());
    }

    [Fact]
    public async Task 超长心愿只缩短建议名且保留完整表情() {
        await using var h = SqliteHarness.Create();
        var (a, _) = await h.SeedCoupleAsync();
        var title = new string('雪', 78) + "🏔️去看雪";
        var wish = new ChecklistItem { RelationshipId = await h.Db.CoupleRelationships.Select(r => r.Id).SingleAsync(),
            Title = title };
        h.Db.Add(wish);
        await h.Db.SaveChangesAsync();
        var draft = New(h.Db, a);
        Assert.IsType<PageResult>(await draft.OnGetAsync(null, null, default, wish.Id));
        Assert.Equal(new string('雪', 78) + "…", draft.Title);
        Assert.Equal(title, draft.Wish!.Title);
    }

    [Theory]
    [InlineData(51, "travel")]
    [InlineData(85, "wedding")]
    [InlineData(2, "custom")]
    public void 根据灵感建议类型但优先看两人改过的内容(int ideaId, string kind) {
        var idea = ChecklistIdeas.All.Single(i => i.Id == ideaId);
        Assert.Equal(kind, PlanBook.SuggestedKind(ideaId, idea.Title));
        Assert.Equal("study", PlanBook.SuggestedKind(ideaId, "一起准备英语考试"));
        Assert.Equal("travel", PlanBook.SuggestedKind(ideaId, "去成都看熊猫"));
    }
}
