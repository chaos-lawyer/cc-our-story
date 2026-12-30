// Licensed under the MIT License.
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Core.Models;
using OurStory.Data;
using OurStory.Services.Comments;
using OurStory.Services.Moments;
using OurStory.Web.Infrastructure;
using Xunit;

namespace OurStory.Tests;

public class DayStoryTests {
    private static readonly DateTime Day = new(2026, 8, 1);
    private static MomentService Service(OurStoryDbContext db) =>
        new(db, new SettingsStub(new SiteSettings { LoveStartedAt = Day.AddHours(20) }), TestDoubles.Markdown(),
            TestDoubles.NoPoints(), TestDoubles.Notifications(), TestDoubles.Atmosphere(), TestDoubles.Clock());
    private static MomentViewer Viewer(int userId) => new(true, new HashSet<int>(), userId);
    private static MomentEditModel Entry(int author, string title, int days = 0, MomentStatus status = MomentStatus.Published) =>
        new() { Title = title, Slug = title, Content = "我们在海边", Status = status, MomentDate = Day.AddDays(days), EditorId = author };

    [Fact]
    public async Task SameDayNavigationUsesIdAndDraftIsOnlyVisibleThroughAuthorsDirectPreview() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var service = Service(h.Db);
        var earlier = await service.CreateAsync(Entry(b, "earlier", -1), b);
        var first = await service.CreateAsync(Entry(a, "first"), a);
        var draft = await service.CreateAsync(Entry(a, "draft", status: MomentStatus.Draft), a);
        var second = await service.CreateAsync(Entry(b, "second"), b);
        var next = await service.CreateAsync(Entry(a, "later", 1), a);
        var list = await service.GetPageAsync(1, Viewer(a));
        Assert.Equal([next.Id, second.Id, first.Id, earlier.Id], list.Items.Select(m => m.Id).ToArray());
        Assert.Equal([2, 1, 1, 0], list.Items.Select(m => m.LoveDay).ToArray());
        var left = await service.GetDetailAsync(first.Slug, Viewer(b));
        var right = await service.GetDetailAsync(second.Slug, Viewer(a));
        Assert.Equal(earlier.Slug, left!.Previous!.Slug);
        Assert.Equal(second.Slug, left.Next!.Slug);
        Assert.Equal(first.Slug, right!.Previous!.Slug);
        Assert.Equal(next.Slug, right.Next!.Slug);
        Assert.Equal(1, left.LoveDay);
        Assert.Equal(second.Id, Assert.Single(left.OtherStories).Id);
        Assert.Empty((await service.GetDetailAsync(first.Slug, MomentViewer.Anonymous))!.OtherStories);
        Assert.DoesNotContain(await service.GetLatestAsync(10, Viewer(a)), m => m.Id == draft.Id);
        Assert.Null(await service.GetDetailAsync(draft.Slug, Viewer(b)));
        Assert.Null(await service.GetDetailAsync(draft.Slug, MomentViewer.Anonymous));
        var preview = await service.GetDetailAsync(draft.Slug, Viewer(a));
        Assert.True(preview!.IsDraft && preview.IsMine);
        Assert.False(preview.AllowComment);
        Assert.Empty(preview.OtherStories);
        var copies = new EditorDrafts(h.Db, new EphemeralDataProtectionProvider(), TestDoubles.Markdown());
        Assert.True(await copies.HasAnyAsync(a, default));
        Assert.False(await copies.HasAnyAsync(b, default));
    }

    [Fact]
    public async Task PairingIsMutualNeverStealsAnExistingPairAndClearsOnRedatingOrWithdrawal() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var service = Service(h.Db);
        var first = await service.CreateAsync(Entry(a, "first"), a);
        var second = await service.CreateAsync(Entry(b, "second"), b);
        var another = await service.CreateAsync(Entry(b, "another"), b);
        var elsewhere = await service.CreateAsync(Entry(b, "elsewhere", 1), b);
        Assert.False(await service.PairAsync(first.Id, elsewhere.Id, a, false));
        Assert.False(await service.PairAsync(second.Id, another.Id, b, false));
        Assert.False(await service.PairAsync(first.Id, second.Id, 123456, false));
        Assert.True(await service.PairAsync(first.Id, second.Id, a, false));
        Assert.False(await service.PairAsync(first.Id, another.Id, b, false));
        h.Db.ChangeTracker.Clear();
        var stories = (await service.GetDetailAsync(first.Slug, Viewer(a)))!.OtherStories;
        Assert.Equal(2, stories.Count);
        Assert.True(stories[0].Paired);
        Assert.False(stories[1].CanPair);
        Assert.True(await service.PairAsync(second.Id, first.Id, b, true));
        Assert.True(await service.PairAsync(second.Id, first.Id, b, false));
        Assert.True(await service.UpdateAsync(second.Id, Entry(b, "second", 1)));
        Assert.False(await h.Db.Moments.AnyAsync(m => m.PairedMomentId != null));
        Assert.True(await service.PairAsync(first.Id, another.Id, a, false));
        Assert.True(await service.UpdateAsync(another.Id, Entry(b, "another", status: MomentStatus.Draft)));
        Assert.Empty((await service.GetDetailAsync(first.Slug, Viewer(a)))!.OtherStories);
        Assert.False(await h.Db.Moments.AnyAsync(m => m.PairedMomentId != null));
        Assert.False(await service.PairAsync(first.Id, another.Id, b, false));
    }

    [Fact]
    public async Task SearchMatchesTitleBodyAndApprovedRepliesWithinYearAndAuthorButNeverPrivateOrTrashedText() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var service = Service(h.Db);
        var item = await service.CreateAsync(Entry(a, "SUNSET"), a);
        await service.CreateAsync(Entry(a, "secret", status: MomentStatus.Draft), a);
        h.Db.Comments.AddRange(
            new Comment { MomentId = item.Id, AuthorId = b, Content = "红色的云" },
            new Comment { MomentId = item.Id, AuthorId = b, Content = "待审", IsApproved = false });
        await h.Db.SaveChangesAsync();
        foreach (var query in new[] { "sunset", "海边", "的云" }) {
            Assert.Single((await service.GetPageAsync(1, Viewer(b), author: UserRole.Boy, year: 2026, search: query)).Items);
            Assert.Empty((await service.GetPageAsync(1, Viewer(b), author: UserRole.Girl, search: query)).Items);
            Assert.Empty((await service.GetPageAsync(1, Viewer(b), year: 2025, search: query)).Items);
            Assert.Empty((await service.GetPageAsync(1, MomentViewer.Anonymous, search: query)).Items);
        }
        Assert.Empty((await service.GetPageAsync(1, Viewer(a), search: "secret")).Items);
        Assert.Empty((await service.GetPageAsync(1, Viewer(a), search: "待审")).Items);
        Assert.True(await service.DeleteAsync(item.Id, a));
        Assert.Empty((await service.GetPageAsync(1, Viewer(b), search: "红色的云")).Items);
    }

    [Fact]
    public async Task OnlyTheAuthorCanTrashAndRestoreWithoutLosingRepliesOrDisplayingTheStoryPrematurely() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var service = Service(h.Db);
        var comments = new CommentService(h.Db, new SettingsStub(), TestDoubles.Configuration(), TestDoubles.Atmosphere(),
            TestDoubles.Notifications(), TestDoubles.Clock());
        var copies = new EditorDrafts(h.Db, new EphemeralDataProtectionProvider(), TestDoubles.Markdown());
        var original = await service.CreateAsync(Entry(a, "original"), a);
        var other = await service.CreateAsync(Entry(b, "other"), b);
        var root = new Comment { Moment = original, AuthorId = b, Content = "第一句" };
        h.Db.Comments.Add(new Comment { Moment = original, AuthorId = a, Content = "第二句", Parent = root });
        await h.Db.SaveChangesAsync();
        var copy = Guid.NewGuid();
        var version = original.UpdatedAt.ToUnixTimeMilliseconds();
        await copies.SaveAsync(a, copy, 0, original.Id, version, new() { Title = "未完成的修改" }, default);
        Assert.True(await service.PairAsync(other.Id, original.Id, b, false));
        Assert.False(await service.UpdateAsync(original.Id, Entry(b, "attempt")));
        Assert.False(await service.DeleteAsync(original.Id, b));
        Assert.True(await service.DeleteAsync(original.Id, a));
        h.Db.ChangeTracker.Clear();
        Assert.Null(await service.GetByIdAsync(original.Id, viewerId: a));
        Assert.Empty((await service.GetDetailAsync(other.Slug, Viewer(b)))!.OtherStories);
        Assert.Empty(await comments.GetTreeAsync(original.Id, viewerId: a));
        Assert.Empty(await copies.ListAsync(a, default));
        Assert.Null(await copies.ResumeAsync(a, copy, original.Id, default));
        Assert.Empty((await service.ListForAdminAsync(1, 10, viewerId: b, trashedOnly: true)).Items);
        Assert.Single((await service.ListForAdminAsync(1, 10, viewerId: a, trashedOnly: true)).Items);
        Assert.False(await service.RestoreAsync(original.Id, b));
        Assert.True(await service.RestoreAsync(original.Id, a));
        Assert.Equal(MomentStatus.Draft, (await service.GetByIdAsync(original.Id, viewerId: a))!.Status);
        Assert.Null(await service.GetDetailAsync(original.Slug, Viewer(b)));
        Assert.Single(await copies.ListAsync(a, default));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() =>
            copies.SaveAsync(a, copy, 1, original.Id, version, new(), default));
        Assert.True(await service.UpdateAsync(original.Id, Entry(a, "original")));
        Assert.Equal("<p>第二句</p>", Assert.Single(Assert.Single(await comments.GetTreeAsync(original.Id, viewerId: b)).Replies).ContentHtml);
    }
}
