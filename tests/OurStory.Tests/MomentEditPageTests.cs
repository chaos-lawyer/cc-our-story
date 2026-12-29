// Copyright (c) 2026 Keeleycenc.
// Licensed under the MIT License.
// See LICENSE file in the project root for full license information.

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using OurStory.Core;
using OurStory.Services.Moments;
using MomentEditPage = OurStory.Web.Areas.Admin.Pages.Moments.EditModel;
using Xunit;

namespace OurStory.Tests;

/// <summary>点点滴滴后台保存流程测试。</summary>
public class MomentEditPageTests {
    /// <summary>创建成功后返回列表，而不是停留在编辑页面。</summary>
    [Fact]
    public async Task 新建保存后返回点点滴滴列表() {
        await using var db = TestDoubles.Database(nameof(新建保存后返回点点滴滴列表));
        var service = Service(db);
        var page = Page(service, db);
        page.Intent = "publish";
        page.Input = Input("新的记录");

        var result = await page.OnPostAsync(null, default);

        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal("/admin/moments", redirect.Url);
        Assert.Equal("已发布，对方现在可以查看。", page.TempData["Flash"]);
    }

    /// <summary>更新成功后也返回列表，避免误以为下一次保存是新建。</summary>
    [Fact]
    public async Task 更新保存后返回点点滴滴列表() {
        await using var db = TestDoubles.Database(nameof(更新保存后返回点点滴滴列表));
        var service = Service(db);
        var created = await service.CreateAsync(new MomentEditModel {
            Title = "旧标题",
            Content = "旧正文",
            MomentDate = new DateTime(2026, 8, 14),
            Status = MomentStatus.Published
        }, 1);
        var page = Page(service, db);
        page.SourceVersion = created.UpdatedAt.ToUnixTimeMilliseconds();
        page.Intent = "update";
        page.Input = Input("新标题");

        var result = await page.OnPostAsync(created.Id, default);

        var redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal("/admin/moments", redirect.Url);
        Assert.Equal("已更新发布的日记。", page.TempData["Flash"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("update")]
    [InlineData("withdraw")]
    [InlineData("delete")]
    public async Task MissingOrInvalidIntentCannotPublish(string? intent) {
        await using var db = TestDoubles.Database(nameof(MissingOrInvalidIntentCannotPublish));
        var page = Page(Service(db), db);
        page.Intent = intent;
        page.Input = Input("即使旧表单带有发布状态");
        Assert.IsType<BadRequestObjectResult>(await page.OnPostAsync(null, default));
        Assert.Empty(db.Moments);
    }

    [Fact]
    public async Task PublishingAndWithdrawalRequireSeparateConfirmations() {
        await using var h = SqliteHarness.Create();
        var (a, _) = await h.SeedCoupleAsync();
        var service = Service(h.Db);
        var page = Page(service, h.Db, a);
        page.Intent = "publish";
        page.ConfirmAudience = false;
        page.Input = Input("核对后发布");
        Assert.IsType<PageResult>(await page.OnPostAsync(null, default));
        Assert.Empty(h.Db.Moments);

        var moment = await service.CreateAsync(new() { Title = "保留发布状态", Content = "正文" }, a);
        page = Page(service, h.Db, a);
        await page.OnGetAsync(moment.Id, null, default);
        page.Intent = "withdraw";
        page.ConfirmWithdrawal = false;
        Assert.IsType<PageResult>(await page.OnPostAsync(moment.Id, default));
        Assert.Equal(MomentStatus.Published, (await h.Db.Moments.SingleAsync()).Status);
        Assert.Empty(h.Db.MomentSubmissions);
    }

    [Fact]
    public async Task OldEditorCannotPublishWithoutANewSubmissionToken() {
        await using var db = TestDoubles.Database(nameof(OldEditorCannotPublishWithoutANewSubmissionToken));
        var page = Page(Service(db), db);
        page.EditorId = null;
        page.SubmissionId = Guid.Empty;
        page.Input = Input("旧版页面");
        Assert.IsType<BadRequestObjectResult>(await page.OnPostAsync(null, default));
        Assert.Empty(db.Moments);
    }

    [Fact]
    public async Task NewEntryDefaultsToDraftAndOnlyAcceptsCalendarDate() {
        await using var db = TestDoubles.Database(nameof(NewEntryDefaultsToDraftAndOnlyAcceptsCalendarDate));
        var page = Page(Service(db), db);
        page.Origin = "calendar";
        page.OriginDate = "2024-02-29";
        _ = await page.OnGetAsync(null, null, default);
        Assert.Equal(new DateTime(2024, 2, 29), page.Input.MomentDate);
        Assert.Equal(MomentStatus.Draft, page.Input.Status);
        Assert.Equal("/memories/calendar?year=2024&month=2#day-29", page.ReturnPath);
        page.OriginDate = "2025-02-29";
        Assert.Equal("/admin/moments", page.ReturnPath);
        page.Origin = "//example.com";
        Assert.Equal("/admin/moments", page.ReturnPath);
    }

    [Fact]
    public async Task DuplicatePublishHasOneReceiptOneNotificationAndNoResurrectionAfterDeletion() {
        await using var h = SqliteHarness.Create();
        var (user, _) = await h.SeedCoupleAsync();
        var queue = TestDoubles.Notifications();
        var service = new MomentService(h.Db, new SettingsStub(), TestDoubles.Markdown(), TestDoubles.NoPoints(),
            queue, TestDoubles.Atmosphere(), TestDoubles.Clock());
        var page = Page(service, h.Db, user);
        page.Intent = "publish";
        page.Input = Input("只发布一次");
        Assert.IsType<RedirectResult>(await page.OnPostAsync(null, default));
        Assert.IsType<RedirectResult>(await page.OnPostAsync(null, default));
        var moment = Assert.Single(h.Db.Moments);
        var receipt = Assert.Single(h.Db.MomentSubmissions);
        Assert.Equal(moment.Id, receipt.MomentId);
        Assert.Single(queue.Sent);
        page.Intent = "draft";
        Assert.Equal(409, Assert.IsType<StatusCodeResult>(await page.OnPostAsync(null, default)).StatusCode);
        page.Intent = "publish";
        Assert.True(await service.DeleteAsync(moment.Id, user));
        Assert.Equal(409, Assert.IsType<StatusCodeResult>(await page.OnPostAsync(null, default)).StatusCode);
        Assert.Empty(h.Db.Moments);
    }

    [Fact]
    public async Task NewDraftRemainsPrivateEvenIfStatusWasPostedAsPublished() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var service = Service(h.Db);
        var page = Page(service, h.Db, a);
        page.Intent = "draft";
        page.Input = Input("我的日记");
        page.WriteId = Guid.NewGuid();
        Assert.IsType<JsonResult>(await page.OnPostAutosaveAsync(null, default));
        Assert.Equal(page.WriteId, Assert.Single(h.Db.EditorDrafts).LastWriteId);
        page.DraftRevision = 1;
        var result = Assert.IsType<RedirectResult>(await page.OnPostAsync(null, default));
        Assert.Equal("/admin/moments?filter=drafts", result.Url);
        Assert.Empty(h.Db.EditorDrafts);
        Assert.Equal(MomentStatus.Draft, Assert.Single(h.Db.Moments).Status);
        Assert.Empty((await service.ListForAdminAsync(1, 10, viewerId: b, draftsOnly: true)).Items);
        Assert.Single((await service.ListForAdminAsync(1, 10, viewerId: a, draftsOnly: true)).Items);
        Assert.Equal(409, Assert.IsType<StatusCodeResult>(await page.OnPostAutosaveAsync(null, default)).StatusCode);
    }

    [Fact]
    public async Task ScopeChangeAndAccountSwitchCannotSubmitWithoutReview() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var page = Page(Service(h.Db), h.Db, a);
        page.Intent = "publish";
        page.Input = Input("请核对");
        page.EditorId = b;
        Assert.IsType<UnauthorizedResult>(await page.OnPostAsync(null, default));
        Assert.IsType<UnauthorizedResult>(await page.OnPostAutosaveAsync(null, default));
        page.EditorId = a;
        h.Db.Settings.Add(new() { Key = "site.private", Value = "false" });
        await h.Db.SaveChangesAsync();
        Assert.IsType<PageResult>(await page.OnPostAsync(null, default));
        Assert.False(page.ReviewedPrivate);
        Assert.Empty(h.Db.Moments);
        Assert.Empty(h.Db.MomentSubmissions);
    }

    [Fact]
    public async Task UpdateAndWithdrawalHaveDifferentIntentsAndRespectOwnership() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var service = Service(h.Db);
        var moment = await service.CreateAsync(new() { Title = "已发布", Content = "原文" }, a);
        foreach (var id in new[] { b, a }) {
            var page = Page(service, h.Db, id);
            await page.OnGetAsync(moment.Id, null, default);
            page.Intent = "draft";
            Assert.IsType<BadRequestObjectResult>(await page.OnPostAsync(moment.Id, default));
            page.Intent = "withdraw";
            if (id == b) Assert.IsType<BadRequestObjectResult>(await page.OnPostAsync(moment.Id, default));
            else Assert.IsType<RedirectResult>(await page.OnPostAsync(moment.Id, default));
        }
        Assert.Equal(MomentStatus.Draft, (await h.Db.Moments.SingleAsync()).Status);
    }

    private static MomentService Service(Data.OurStoryDbContext db) =>
        new(db, new SettingsStub(), new MarkdownRenderer(), TestDoubles.NoPoints(), TestDoubles.Notifications(), TestDoubles.Atmosphere(), TestDoubles.Clock());

    private static MomentEditPage Page(IMomentService service, Data.OurStoryDbContext db, int userId = 1) {
        var httpContext = new DefaultHttpContext {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "test")),
            RequestServices = new ServiceCollection()
                .AddSingleton<ITempDataProvider, MemoryTempDataProvider>()
                .AddSingleton<ITempDataDictionaryFactory, TempDataDictionaryFactory>()
                .BuildServiceProvider()
        };
        var drafts = new OurStory.Web.Infrastructure.EditorDrafts(db,
            new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider(), TestDoubles.Markdown());
        return new MomentEditPage(service, TestDoubles.Clock(), drafts) {
            DraftId = Guid.NewGuid(), SubmissionId = Guid.NewGuid(), EditorId = userId, ReviewedPrivate = true,
            ConfirmAudience = true, ConfirmWithdrawal = true,
            PageContext = new PageContext { HttpContext = httpContext }
        };
    }

    private static MomentEditPage.InputModel Input(string title) => new() {
        Title = title,
        Content = "**值得记住**",
        MomentDate = new DateTime(2026, 8, 14),
        Status = MomentStatus.Published,
        AllowComment = true
    };

    private sealed class MemoryTempDataProvider : ITempDataProvider {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();

        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }
}
