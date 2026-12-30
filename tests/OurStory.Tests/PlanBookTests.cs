// Licensed under the MIT License.
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Core.Time;
using OurStory.Services.Anniversaries;
using OurStory.Services.Settings;
using OurStory.Web.Infrastructure;
using OurStory.Web.Synology;
using System.Security.Claims;
using Xunit;
using PlanDetail = OurStory.Web.Pages.Plans.DetailModel;
using NewPlan = OurStory.Web.Pages.Plans.NewModel;
using PlansPage = OurStory.Web.Pages.Plans.IndexModel;

namespace OurStory.Tests;

public sealed class PlanBookTests {
    private static PageContext PageFor(int user) => new() {
        HttpContext = new DefaultHttpContext {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.ToString())], "test"))
        }
    };

    [Theory]
    [InlineData("travel", "一起旅行", AnniversaryKind.Travel)]
    [InlineData("study", "一起备考", AnniversaryKind.Milestone)]
    [InlineData("wedding", "一起备婚", AnniversaryKind.Promise)]
    [InlineData("custom", "自定义", AnniversaryKind.Promise)]
    public void KindsOfferDistinctStartingPoints(string key, string name, AnniversaryKind anniversary) {
        var kind = Assert.Single(PlanBook.Kinds, k => k.Key == key);
        Assert.Same(kind, PlanBook.Find(key));
        Assert.Same(kind, PlanBook.KindOf(new SharedPlan { Kind = key }));
        Assert.Equal(name, kind.Name);
        Assert.Equal(anniversary, kind.Anniversary);
        Assert.NotEmpty(kind.Ideas);
        Assert.All(kind.Ideas, idea => Assert.InRange(idea.Trim().Length, 1, 80));
    }

    [Fact]
    public void UnsupportedKindsFallBackToCustomWithoutChangingStoredData() {
        var plan = new SharedPlan { Kind = "future" };
        Assert.Null(PlanBook.Find(null));
        Assert.Null(PlanBook.Find(plan.Kind));
        Assert.Equal("custom", PlanBook.KindOf(plan).Key);
        Assert.Equal("future", plan.Kind);
        Assert.Equal("travel", PlanBook.SuggestedKind(AnniversaryKind.Travel));
        Assert.Equal("wedding", PlanBook.SuggestedKind(AnniversaryKind.Wedding));
        Assert.Equal("custom", PlanBook.SuggestedKind(AnniversaryKind.Promise));
    }

    [Fact]
    public void DatesAreOptionalAndFollowTheLinkedAnniversaryWhenItMoves() {
        var plan = new SharedPlan();
        Assert.Null(PlanBook.Date(plan));
        var target = new DateOnly(2028, 2, 29);
        plan.TargetDate = target;
        Assert.Equal(target, PlanBook.Date(plan));
        plan.Anniversary = new Anniversary { AnniversaryDate = target.AddDays(1) };
        Assert.Equal(target.AddDays(1), PlanBook.Date(plan));
        plan.Anniversary.AnniversaryDate = target.AddDays(2);
        Assert.Equal(target.AddDays(2), PlanBook.Date(plan));
        plan.Anniversary = null;
        Assert.Equal(target, PlanBook.Date(plan));
    }

    [Theory]
    [InlineData(null, null, "/plans/detail")]
    [InlineData(null, 8, "/plans/detail#plan-8")]
    [InlineData(13, null, "/plans/detail?project=13")]
    [InlineData(13, 8, "/plans/detail?project=13#plan-8")]
    public void LinksCanTargetAProjectOrAnUngroupedItem(int? project, int? item, string expected) =>
        Assert.Equal(expected, PlanBook.Link(project, item));

    [Fact]
    public async Task BothPartnersCanFindOldItemsButOnlyTheirOwnActivePlansReachTheCalendar() {
        await using var h = SqliteHarness.Create();
        var (boy, girl) = await h.SeedCoupleAsync();
        var db = h.Db;
        var ownId = await db.CoupleRelationships.Select(r => r.Id).SingleAsync();
        var other = new CoupleRelationship();
        var outsider = new User { UserName = "other", Role = UserRole.Boy, PasswordHash = "test", CoupleRelationship = other };
        db.Add(outsider);
        await db.SaveChangesAsync();

        var trip = new SharedPlan { RelationshipId = ownId, Kind = "travel", Title = "去大理" };
        var archived = new SharedPlan { RelationshipId = ownId, Kind = "study", Title = "上次考试", Archived = true };
        var foreign = new SharedPlan { RelationshipId = other.Id, Title = "别人的计划" };
        var day = new DateOnly(2028, 2, 1);
        WeddingPlan Item(int author, string title, SharedPlan? plan = null, bool done = false) =>
            new() { AuthorId = author, Title = title, SharedPlan = plan, Due = day, Done = done };
        db.WeddingPlans.AddRange(
            Item(boy, "旧事项"), Item(girl, "查车次", trip, true), Item(boy, "订房", trip),
            Item(girl, "已归档的安排", archived), Item(outsider.Id, "别人的旧事项"),
            Item(outsider.Id, "作者不符", trip), Item(boy, "关系不符", foreign));
        await db.SaveChangesAsync();

        var clock = TestDoubles.Clock();
        var calendar = new CoupleDays(db, clock, new MemoryBook(db, clock, null!, new SynologyOptions(null)));
        foreach (var user in new[] { boy, girl }) {
            var page = new PlansPage(db, new TogetherService(db, clock)) { PageContext = PageFor(user) };
            Assert.IsType<PageResult>(await page.OnGetAsync(default));
            Assert.Equal(2, page.Active.Count);
            var legacy = Assert.Single(page.Active, c => c.Project == null);
            Assert.Equal(1, legacy.Total);
            Assert.Equal("旧事项", legacy.Next);
            var travel = Assert.Single(page.Active, c => c.Project?.Id == trip.Id);
            Assert.Equal(2, travel.Total);
            Assert.Equal(1, travel.Done);
            Assert.Equal("订房", travel.Next);
            var old = Assert.Single(page.Archived);
            Assert.Equal(archived.Id, old.Project?.Id);
            Assert.Equal("已归档的安排", old.Next);

            var events = await calendar.CalendarAsync(user, day, default);
            Assert.Equal(new[] { "旧事项", "查车次", "订房" }.Order(), events.Select(e => e.Title).Order());
        }
    }

    [Fact]
    public async Task OldItemCanOnlyMoveIntoAnActivePlanInThisRelationship() {
        await using var h = SqliteHarness.Create();
        var (boy, girl) = await h.SeedCoupleAsync();
        var db = h.Db;
        var ownId = await db.CoupleRelationships.Select(r => r.Id).SingleAsync();
        var other = new CoupleRelationship();
        db.Add(other);
        await db.SaveChangesAsync();
        var trip = new SharedPlan { RelationshipId = ownId, Title = "去大理", Kind = "travel" };
        var archived = new SharedPlan { RelationshipId = ownId, Title = "去年", Archived = true };
        var foreign = new SharedPlan { RelationshipId = other.Id, Title = "另一段关系" };
        var item = new WeddingPlan { AuthorId = girl, Title = "订票", Due = new DateOnly(2028, 2, 10) };
        db.AddRange(trip, archived, foreign, item);
        await db.SaveChangesAsync();
        var clock = TestDoubles.Clock();
        var queue = TestDoubles.Notifications();
        var page = new PlanDetail(db, new MemoryBook(db, clock, null!, new SynologyOptions(null)),
            new Mailbox(db, clock, queue), clock, new TogetherService(db, clock), queue,
            new AnniversaryService(db, clock, TestDoubles.Markdown(), TestDoubles.NoPoints(), queue, new SettingsStub())) { PageContext = PageFor(boy) };
        Task<IActionResult> Group(SharedPlan plan) =>
            page.OnPostChangeAsync(item.Id, item.Version, "group", null, null, null, plan.Id, default);
        Assert.IsType<NotFoundResult>(await Group(archived));
        Assert.IsType<NotFoundResult>(await Group(foreign));
        Assert.Empty(queue.Sent);
        Assert.Null(item.SharedPlanId);
        var redirect = Assert.IsType<LocalRedirectResult>(await Group(trip));
        Assert.Equal(PlanBook.Link(trip.Id), redirect.Url);
        Assert.Equal(trip.Id, (await db.WeddingPlans.AsNoTracking().SingleAsync()).SharedPlanId);
        Assert.Equal(PlanBook.Link(trip.Id, item.Id), Assert.Single(queue.Sent).Message.Url);

        trip.Archived = true;
        await db.SaveChangesAsync();
        var stale = await page.OnPostChangeAsync(item.Id, item.Version, "toggle", null, null, null, null, default);
        Assert.IsType<NotFoundResult>(stale);
        Assert.False((await db.WeddingPlans.AsNoTracking().SingleAsync()).Done);
        Assert.Single(queue.Sent);
    }

    [Fact]
    public async Task 心愿转旅行校验先后日期并支持跨月返程与当天往返() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var db = h.Db;
        var clock = TestDoubles.Clock();
        var together = new TogetherService(db, clock);
        var queue = TestDoubles.Notifications();
        var dates = new AnniversaryService(db, clock, TestDoubles.Markdown(), TestDoubles.NoPoints(), queue, new SettingsStub());
        var book = new MemoryBook(db, clock, null!, new SynologyOptions(null));
        var calendar = new CoupleDays(db, clock, book);
        var wish = new ChecklistItem { RelationshipId = await db.CoupleRelationships.Select(r => r.Id).SingleAsync(),
            Title = "一起去看海" };
        db.Add(wish);
        await db.SaveChangesAsync();
        var first = new DateOnly(2028, 1, 31);
        var last = first.AddDays(2);
        Task<IActionResult> Create(DateOnly? start, DateOnly end) =>
            new NewPlan(db, together, dates) { PageContext = PageFor(a) }
                .OnPostAsync("travel", wish.Title, start, false, null, default, wish.Id, wish.Version, returnDate: end);

        Assert.IsType<PageResult>(await Create(null, last));
        Assert.IsType<PageResult>(await Create(last, first));
        Assert.IsType<PageResult>(await Create(first, new(2100, 1, 1)));
        Assert.Empty(await db.SharedPlans.ToListAsync());
        Assert.Empty(await db.ChecklistPlans.ToListAsync());

        var created = Assert.IsType<LocalRedirectResult>(await Create(first, last));
        var trip = await db.SharedPlans.SingleAsync();
        Assert.Equal(trip.Id, (await db.ChecklistPlans.SingleAsync()).SharedPlanId);
        Assert.Equal(last, trip.ReturnDate);
        Assert.Equal("出发", Assert.Single(await calendar.RangeAsync(b, first, first, default)).Kind);
        var returning = Assert.Single(await calendar.CalendarAsync(b, new DateOnly(2028, 2, 1), default));
        Assert.Equal((last, "返程", created.Url), (returning.Date, returning.Kind, returning.Url));

        var page = new PlanDetail(db, book, new Mailbox(db, clock, queue), clock, together, queue, dates) {
            PageContext = PageFor(b)
        };
        Task<IActionResult> Edit(string kind, DateOnly? start, DateOnly end) => page.OnPostProjectAsync(
            trip.Id, trip.Version, "save", kind, trip.Title, start, default, returnDate: end);
        var version = trip.Version;
        await Edit("travel", null, last);
        await Edit("travel", last, first);
        Assert.Equal(version, trip.Version);
        Assert.Equal(last, trip.ReturnDate);
        await Edit("travel", first, first);
        Assert.Equal("当日往返", Assert.Single(await calendar.RangeAsync(a, first, last, default)).Kind);
        await Edit("study", first, last);
        Assert.Null((await db.SharedPlans.AsNoTracking().SingleAsync()).ReturnDate);
        Assert.Equal("计划", Assert.Single(await calendar.RangeAsync(a, first, last, default)).Kind);
    }

    [Fact]
    public async Task 同一纪念日只建一份计划且改期后不重复显示在日历中() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var db = h.Db;
        var clock = TestDoubles.Clock();
        var together = new TogetherService(db, clock);
        var service = new AnniversaryService(db, clock, TestDoubles.Markdown(), TestDoubles.NoPoints(),
            TestDoubles.Notifications(), new SettingsStub());
        var calendar = new CoupleDays(db, clock, new MemoryBook(db, clock, null!, new SynologyOptions(null)));
        var first = new DateOnly(2028, 3, 1);
        var day = new Anniversary { Title = "去海边", AnniversaryDate = first, Kind = AnniversaryKind.Travel,
            RepeatYearly = false, IsPrivate = true };
        db.Anniversaries.Add(day);
        await db.SaveChangesAsync();
        var page = new NewPlan(db, together, service) { PageContext = PageFor(a) };
        Assert.IsType<PageResult>(await page.OnGetAsync(null, day.Id, default));
        Assert.Equal("travel", page.Kind.Key);
        Assert.Equal(day.Title, page.Title);
        var created = Assert.IsType<LocalRedirectResult>(
            await page.OnPostAsync("travel", "春天去海边", null, false, day.Id, default, returnDate: first.AddDays(3)));
        var other = new NewPlan(db, together, service) { PageContext = PageFor(b) };
        var repeated = Assert.IsType<LocalRedirectResult>(
            await other.OnPostAsync("study", "不应覆盖原计划", first.AddDays(2), false, day.Id, default));
        Assert.Equal(created.Url, repeated.Url);
        Assert.Equal("春天去海边", (await db.SharedPlans.SingleAsync()).Title);

        var changed = new AnniversaryEditModel { Title = day.Title, AnniversaryDate = first.AddDays(1),
            Kind = day.Kind, RepeatYearly = false, IsPrivate = true };
        Assert.True(await service.UpdateAsync(day.Id, changed));
        Assert.False(changed.TravelReturnCleared);
        Assert.Equal(first.AddDays(3), (await db.SharedPlans.AsNoTracking().SingleAsync()).ReturnDate);
        var date = first.AddDays(10);
        changed.AnniversaryDate = date;
        Assert.True(await service.UpdateAsync(day.Id, changed));
        Assert.True(changed.TravelReturnCleared);
        Assert.Null((await db.SharedPlans.AsNoTracking().SingleAsync()).ReturnDate);
        var entry = Assert.Single(await calendar.CalendarAsync(b, first, default));
        Assert.Equal(date, entry.Date);
        Assert.Equal($"/anniversaries/{day.Id}", entry.Url);
        Assert.True(await service.DeleteAsync(day.Id));
        db.ChangeTracker.Clear();
        var plan = await db.SharedPlans.SingleAsync();
        Assert.Null(plan.AnniversaryId);
        Assert.Equal(date, plan.TargetDate);
        Assert.Equal(new CoupleEvent(date, "出发", plan.Title, created.Url),
            Assert.Single(await calendar.CalendarAsync(a, first, default)));
        plan.Archived = true;
        await db.SaveChangesAsync();
        Assert.Empty(await calendar.CalendarAsync(b, first, default));
    }

    [Theory]
    [InlineData(AnniversaryCalendarType.Solar)]
    [InlineData(AnniversaryCalendarType.Lunar)]
    public async Task 每次周年独立准备并回看原始日和已发布日记(AnniversaryCalendarType calendar) {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var db = h.Db;
        var clock = TestDoubles.Clock();
        var together = new TogetherService(db, clock);
        var service = new AnniversaryService(db, clock, TestDoubles.Markdown(), TestDoubles.NoPoints(),
            TestDoubles.Notifications(), new SettingsStub());
        var day = new Anniversary { Title = "牵手", CalendarType = calendar, AnniversaryDate = new(2020, 2, 29) };
        db.Add(day);
        await db.SaveChangesAsync();
        var occurrence = AnniversaryTimeline.Calculate(day, clock.Today);
        var last = AnniversaryTimeline.DateAt(occurrence, 1);
        Assert.Equal(calendar == AnniversaryCalendarType.Solar ? new DateOnly(2021, 2, 28) :
            ChineseLunarCalendar.RecurrenceInYear(occurrence.LunarDate, occurrence.LunarDate.Year + 1), last);
        db.Add(new SharedPlan { RelationshipId = await db.CoupleRelationships.Select(r => r.Id).SingleAsync(),
            Title = "最初的计划", AnniversaryId = day.Id, TargetDate = day.AnniversaryDate });
        db.AddRange(new Moment { AuthorId = a, Title = "那天的花", Slug = "flowers",
                MomentDate = clock.ToUtc(last.ToDateTime(TimeOnly.MinValue)) },
            new Moment { AuthorId = b, Slug = "draft", Status = MomentStatus.Draft,
                MomentDate = clock.ToUtc(last.ToDateTime(TimeOnly.MinValue)) });
        await db.SaveChangesAsync();
        NewPlan Page(int user) => new(db, together, service) { PageContext = PageFor(user) };
        var prepared = Page(a);
        Assert.IsType<PageResult>(await prepared.OnGetAsync(null, day.Id, default));
        Assert.Equal(occurrence.NextDate, prepared.Date);
        Assert.Equal(occurrence.Years, prepared.Ordinal);
        Assert.IsType<BadRequestResult>(await Page(a).OnGetAsync(null, day.Id, default, ordinal: prepared.Ordinal + 1));
        Assert.IsType<LocalRedirectResult>(await Page(a).OnPostAsync("custom", "一周年", null, false,
            day.Id, default, ordinal: 1));
        var created = Assert.IsType<LocalRedirectResult>(await Page(a).OnPostAsync("custom", "今年的安排",
            null, false, day.Id, default, ordinal: prepared.Ordinal));
        var repeated = Assert.IsType<LocalRedirectResult>(await Page(b).OnPostAsync("custom", "重复",
            null, false, day.Id, default));
        Assert.Equal(created.Url, repeated.Url);
        Assert.Equal(3, await db.SharedPlans.CountAsync());
        var book = new MemoryBook(db, clock, null!, new SynologyOptions(null));
        OurStory.Web.Pages.Anniversaries.DetailModel Detail(PageContext context) =>
            new(service, new ArticleMedia(null!, null!, null!), clock, db, together, book) { PageContext = context };
        var owner = Detail(PageFor(b));
        Assert.IsType<PageResult>(await owner.OnGetAsync(day.Id, default));
        Assert.Equal("今年的安排", owner.CurrentPlan!.Title);
        Assert.Equal(occurrence.NextDate, PlanBook.Date(owner.CurrentPlan));
        Assert.Equal("最初的计划", owner.History.Single(y => y.Ordinal == 0).Plan!.Title);
        var prior = owner.History.Single(y => y.Ordinal == 1);
        Assert.Equal(last, prior.Date);
        Assert.Equal("一周年", prior.Plan!.Title);
        Assert.Equal("那天的花", Assert.Single(prior.Diaries).Title);
        var guest = Detail(new PageContext { HttpContext = new DefaultHttpContext() });
        Assert.IsType<PageResult>(await guest.OnGetAsync(day.Id, default));
        Assert.Empty(guest.History);
        Assert.Null(guest.CurrentPlan);
        var changedDate = day.AnniversaryDate.AddDays(1);
        Assert.True(await service.UpdateAsync(day.Id, new AnniversaryEditModel { Title = day.Title,
            CalendarType = calendar, AnniversaryDate = changedDate, RepeatYearly = true }));
        var plans = await db.SharedPlans.AsNoTracking().Include(p => p.Anniversary).ToDictionaryAsync(p => p.AnniversaryOrdinal);
        Assert.Equal(changedDate, PlanBook.Date(plans[0]));
        Assert.Equal(last, PlanBook.Date(plans[1]));
        Assert.Equal(occurrence.NextDate, PlanBook.Date(plans[prepared.Ordinal]));
    }

    [Fact]
    public async Task 补日期只生成一条私密纪念日且不足一周的事项不会误设提醒() {
        await using var h = SqliteHarness.Create();
        var (a, _) = await h.SeedCoupleAsync();
        var db = h.Db;
        var clock = TestDoubles.Clock();
        var together = new TogetherService(db, clock);
        var queue = TestDoubles.Notifications();
        var service = new AnniversaryService(db, clock, TestDoubles.Markdown(), TestDoubles.NoPoints(), queue, new SettingsStub());
        var page = new PlanDetail(db, new MemoryBook(db, clock, null!, new SynologyOptions(null)),
            new Mailbox(db, clock, queue), clock, together, queue, service) { PageContext = PageFor(a) };
        var plan = new SharedPlan { RelationshipId = await db.CoupleRelationships.Select(r => r.Id).SingleAsync(),
            Title = "去大理" };
        db.Add(plan);
        await db.SaveChangesAsync();
        var date = clock.Today.AddDays(6);
        await page.OnPostAddAsync(plan.Id, "收好行李", date, null, true, null, null, null, null, null, default);
        var task = await db.WeddingPlans.SingleAsync();
        Assert.False(task.RemindWeek);
        await page.OnPostChangeAsync(task.Id, task.Version, "move", clock.Today.AddDays(8), null, null, null, default,
            remind: true);
        Assert.True(task.RemindWeek);
        await page.OnPostChangeAsync(task.Id, task.Version, "move", date, null, null, null, default);
        Assert.False(task.RemindWeek);
        var original = plan.Version;
        Task<IActionResult> Save(DateOnly? when) => page.OnPostProjectAsync(plan.Id, original,
            "save", "travel", plan.Title, when, default, remember: true);
        await Save(null);
        Assert.Empty(await db.Anniversaries.ToListAsync());
        await Save(date);
        await Save(date.AddDays(1));
        var day = await db.Anniversaries.SingleAsync();
        Assert.True(day.IsPrivate);
        Assert.False(day.RepeatYearly);
        Assert.Equal(AnniversaryKind.Travel, day.Kind);
        Assert.Equal(date, day.AnniversaryDate);
        Assert.Equal(day.Id, (await db.SharedPlans.AsNoTracking().SingleAsync()).AnniversaryId);
        Assert.Equal(day.Id, (await db.WeddingPlans.AsNoTracking().SingleAsync()).AnniversaryId);
    }

    [Fact]
    public async Task 未选日期可以先建计划但不会自动新增纪念日() {
        await using var h = SqliteHarness.Create();
        var (a, _) = await h.SeedCoupleAsync();
        var db = h.Db;
        var clock = TestDoubles.Clock();
        var together = new TogetherService(db, clock);
        var service = new AnniversaryService(db, clock, TestDoubles.Markdown(), TestDoubles.NoPoints(),
            TestDoubles.Notifications(), new SettingsStub());
        NewPlan Page() => new(db, together, service) { PageContext = PageFor(a) };
        Assert.IsType<BadRequestResult>(await Page().OnPostAsync("unknown", "选个方向", null, false, null, default));
        Assert.IsType<PageResult>(await Page().OnPostAsync("study", "备考", null, true, null, default));
        Assert.Empty(await db.SharedPlans.ToListAsync());
        Assert.IsType<LocalRedirectResult>(await Page().OnPostAsync("study", "备考", null, false, null, default));
        Assert.Null((await db.SharedPlans.SingleAsync()).TargetDate);
        Assert.Empty(await db.Anniversaries.ToListAsync());
    }

    [Theory]
    [InlineData("/plans/detail", "?project=17&token=secret", "?project=17")]
    [InlineData("/plans/detail", "?day=12&comment=3&kind=wedding", "?day=12&comment=3")]
    [InlineData("/wedding", "?day=0&comment=6&handler=Change", "?day=0&comment=6")]
    [InlineData("/plans/new", "?kind=travel&returnUrl=evil", "?kind=travel")]
    [InlineData("/plans/new", "?kind=study", "?kind=study")]
    [InlineData("/plans/new", "?item=36&title=private&version=4", "?item=36")]
    [InlineData("/plans/new", "?item=-1", "")]
    [InlineData("/checklist", "?focus=55&q=private", "?focus=55")]
    [InlineData("/plans/new", "?kind=wedding", "?kind=wedding")]
    [InlineData("/plans/new", "?kind=custom&memo=secret", "?kind=custom")]
    [InlineData("/plans/new", "?kind=travel&kind=study", "")]
    [InlineData("/plans/new", "?kind=unknown", "")]
    [InlineData("/plans/detail", "?project=1&project=2&day=7&day=7&comment=3&comment=4", "")]
    [InlineData("/plans/detail", "?project=0&day=-1&comment=0", "")]
    [InlineData("/plans/detail", "?project=2147483648&day=abc&comment=12.5", "")]
    public async Task LoginKeepsOnlyValidPlanLocations(string path, string query, string expected) {
        await using var services = new ServiceCollection().AddSingleton<ISettingsService>(new SettingsStub()).BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = services };
        context.Request.Path = path;
        context.Request.Method = "GET";
        context.Request.QueryString = new QueryString(query);
        await SiteAccess.GateAsync(context, _ => Task.CompletedTask);
        Assert.Equal("/login" + QueryString.Create("returnUrl", path + expected), context.Response.Headers.Location.ToString());
    }
}
