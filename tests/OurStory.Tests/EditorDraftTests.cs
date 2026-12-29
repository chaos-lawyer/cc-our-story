// Licensed under the MIT License.
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Data;
using OurStory.Services.Moments;
using OurStory.Web.Infrastructure;
using Input = OurStory.Web.Areas.Admin.Pages.Moments.EditModel.InputModel;
using Xunit;

namespace OurStory.Tests;

public sealed class EditorDraftTests {
    private readonly EphemeralDataProtectionProvider _keys = new();
    private EditorDrafts Copies(OurStoryDbContext db) => new(db, _keys, TestDoubles.Markdown());
    private static MomentService Moments(OurStoryDbContext db) =>
        new(db, new SettingsStub(), TestDoubles.Markdown(), TestDoubles.NoPoints(), TestDoubles.Notifications(),
            TestDoubles.Atmosphere(), TestDoubles.Clock());

    private static MomentEditModel Entry(int author, MomentStatus status = MomentStatus.Published) =>
        new() { Title = "原来的记录", Status = status, Content = "正文", MomentDate = DateTime.Today, EditorId = author };

    [Fact]
    public async Task PrivateTextIsHiddenEvenIfPartnerKnowsSlugIdAndPassword() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var service = Moments(h.Db);
        var input = Entry(a, MomentStatus.Draft);
        input.Password = "secret";
        var moment = await service.CreateAsync(input, a);
        var partner = new MomentViewer(true, new HashSet<int> { moment.Id }, b);
        Assert.Null(await service.GetDetailAsync(moment.Slug, partner));
        Assert.Null(await service.GetByIdAsync(moment.Id, viewerId: b));
        Assert.Null(await service.UnlockAsync(moment.Slug, input.Password));
        Assert.Empty(await service.GetLatestAsync(10, partner));
        Assert.Empty((await service.ListForAdminAsync(1, 10, viewerId: b)).Items);
        Assert.Equal(0, await service.CountAsync(viewerId: b));
        Assert.False(await service.UpdateAsync(moment.Id, Entry(b)));
        Assert.False(await service.DeleteAsync(moment.Id, b));
        Assert.NotNull(await service.GetDetailAsync(moment.Slug, new MomentViewer(true, new HashSet<int>(), a)));
        Assert.True(await service.UpdateAsync(moment.Id, Entry(a)));
        Assert.False(await service.UpdateAsync(moment.Id, Entry(b, MomentStatus.Draft)));
        Assert.NotNull(await service.GetDetailAsync(moment.Slug, partner));
    }

    [Fact]
    public async Task OnlyOwnerCanResumeAndSaveTheCurrentRevision() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var copies = Copies(h.Db);
        var id = Guid.NewGuid();
        var input = new Input { Title = "", Content = "尚未公开", Password = "lock" };
        Assert.Equal(1, await copies.SaveAsync(a, id, 0, null, null, input, default));
        Assert.Empty(h.Db.Moments);
        Assert.DoesNotContain("lock", (await h.Db.EditorDrafts.SingleAsync()).ProtectedInput);
        Assert.Empty(await copies.ListAsync(b, default));
        Assert.Null(await copies.ResumeAsync(b, id, null, default));
        Assert.Equal(0, await copies.DiscardAsync(b, id, 1, default));
        Assert.Equal(input.Content, (await copies.ResumeAsync(a, id, null, default))!.Value.Input.Content);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => copies.SaveAsync(b, id, 1, null, null, input, default));
        input.Title = "第二次";
        Assert.Equal(2, await copies.SaveAsync(a, id, 1, null, null, input, default));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => copies.SaveAsync(a, id, 1, null, null, input, default));
        Assert.Equal(0, await copies.DiscardAsync(a, id, 1, default));
        Assert.Equal(1, await copies.DiscardAsync(a, id, 2, default));
        h.Db.ChangeTracker.Clear();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => copies.SaveAsync(a, id, 2, null, null, input, default));
    }

    [Fact]
    public async Task PinnedPhotosSurviveExpiryOnlyForTheRightCopyThenMoveAtomically() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var db = h.Db;
        var binding = new SynologyBinding { UserId = a };
        var first = new SynologyReference { Binding = binding };
        var second = new SynologyReference { Binding = binding };
        var unrelated = new SynologyReference { Binding = new SynologyBinding { UserId = b } };
        db.SynologyReferences.AddRange(first, second, unrelated);
        await db.SaveChangesAsync();

        var copies = Copies(db);
        var id = Guid.NewGuid();
        var body = $"![景色]({SynologyPictures.Url(first.Id)})";
        var input = new Input {
            CoverUrl = SynologyPictures.Url(second.Id),
            Content = $"{body}\n\n![不可用]({SynologyPictures.Url(unrelated.Id)})"
        };
        await copies.SaveAsync(a, id, 0, null, null, input, default);
        Assert.Equal(id, first.EditorDraftId);
        Assert.Equal(id, second.EditorDraftId);
        Assert.Null(unrelated.EditorDraftId);
        first.CreatedAt = DateTimeOffset.UtcNow.AddDays(-5);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var moment = Entry(a);
        moment.Content = body;
        var service = Moments(db);
        await Assert.ThrowsAsync<PhotoSelectionException>(() => service.CreateAsync(moment, a));
        moment.EditorDraftId = id;
        moment.DraftRevision = 1;
        var saved = await service.CreateAsync(moment, a);
        db.ChangeTracker.Clear();
        Assert.Empty(db.EditorDrafts);
        var photo = await db.SynologyReferences.SingleAsync(r => r.Id == first.Id);
        Assert.Equal(saved.Id, photo.MomentId);
        Assert.Null(photo.EditorDraftId);
        Assert.False(await db.SynologyReferences.AnyAsync(r => r.Id == second.Id));
        Assert.True(await db.SynologyReferences.AnyAsync(r => r.Id == unrelated.Id));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.CreateAsync(moment, a));
    }

    [Fact]
    public async Task AutosaveLeavesLiveTextUntouchedAndStaleEditorCannotRevertNewPublication() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var db = h.Db;
        var moments = Moments(db);
        var moment = await moments.CreateAsync(Entry(a), a);
        var version = moment.UpdatedAt.ToUnixTimeMilliseconds();
        var id = Guid.NewGuid();
        var input = new Input { Title = "私人修改" };
        await Copies(db).SaveAsync(a, id, 0, moment.Id, version, input, default);
        Assert.Equal("原来的记录", (await moments.GetByIdAsync(moment.Id, viewerId: b))!.Title);
        var newer = Entry(a);
        newer.Title = "最新内容";
        Assert.True(await moments.UpdateAsync(moment.Id, newer));
        var old = Entry(a);
        old.SourceVersion = version;
        old.EditorDraftId = id;
        old.DraftRevision = 1;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => moments.UpdateAsync(moment.Id, old));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => Copies(db).SaveAsync(a, id, 1, moment.Id, version, input, default));
        Assert.Equal("最新内容", (await moments.GetByIdAsync(moment.Id, viewerId: b))!.Title);
        Assert.Equal("私人修改", (await Copies(db).ResumeAsync(a, id, moment.Id, default))!.Value.Input.Title);
    }
}
