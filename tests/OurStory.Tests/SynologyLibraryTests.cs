// Licensed under the MIT License.
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Configuration;
using OurStory.Data;
using OurStory.Services.Moments;
using OurStory.Web.Infrastructure;
using OurStory.Web.Synology;
using Xunit;

namespace OurStory.Tests;

public sealed class SynologyLibraryTests : IDisposable {
    private readonly EphemeralDataProtectionProvider _provider = new();
    private readonly PhotosStub _client = new();
    private readonly SynologyReadGate _gate = new();
    private readonly DirectoryInfo _data = Directory.CreateTempSubdirectory("ourstory-photos-");
    private readonly SynologyUploadReceipts _receipts;

    public SynologyLibraryTests() {
        _receipts = new(new ConfigurationStore(_data.FullName), _provider);
    }

    public void Dispose() {
        _gate.Dispose();
        _data.Delete(recursive: true);
    }

    private SynologyLibrary Library(OurStoryDbContext db, string server = "https://nas.example:5001") =>
        new(db, _client, _client, _provider, new SynologyOptions(server), TestDoubles.Clock(), _gate, _receipts);

    private static MomentService Moments(OurStoryDbContext db) =>
        new(db, new SettingsStub(), TestDoubles.Markdown(), TestDoubles.NoPoints(), TestDoubles.Notifications(),
            TestDoubles.Atmosphere(), TestDoubles.Clock());

    private static MomentEditModel Entry(int author, string? photo, MomentStatus status = MomentStatus.Published) =>
        new() {
            Title = "一起旅行",
            Content = photo is null ? "旅行" : $"旅行\n\n![照片]({photo})",
            Status = status,
            EditorId = author,
            MomentDate = DateTime.Today
        };

    private static Guid Id(string url) => Guid.ParseExact(url[SynologyPictures.Prefix.Length..], "N");

    private static async Task<string> SelectAsync(SynologyLibrary library, int user, string account) {
        await library.ConnectAsync(user, account, "private-password", "123456", default);
        var photo = Assert.Single((await library.PhotosAsync(user, null, 0, default)).Items);
        return Assert.Single(await library.SelectAsync(user, [photo.Token], default));
    }

    [Fact]
    public async Task PickerSeparatesSharedSourcesAndDoesNotUploadAfterRebinding() {
        await using var harness = SqliteHarness.Create();
        var (a, b) = await harness.SeedCoupleAsync();
        var library = Library(harness.Db);
        Assert.Null((await library.PickerStateAsync(a, default)).Scope);
        await library.ConnectAsync(a, "original", "pw", null, default);
        var first = await library.PickerStateAsync(a, default);
        Assert.NotNull(first.Scope);
        async Task<PhotoChoice> Choice(int user, long? album) =>
            Assert.Single((await library.PhotosAsync(user, album, 0, default)).Items);
        var personal = await Choice(a, null);
        var mine = await Choice(a, 17);
        var shared = await Choice(a, 10);
        Assert.Equal(personal.Id, mine.Id);
        Assert.NotEqual(personal.Id, shared.Id);
        Assert.DoesNotContain("private-invite", shared.Id);
        Assert.DoesNotContain("sid-", first.Scope);
        await library.ConnectAsync(a, "original", "pw", null, default);
        var current = await library.PickerStateAsync(a, default);
        Assert.NotEqual(first.Scope, current.Scope);
        await Assert.ThrowsAsync<SynologyException>(() => library.UploadAsync(a, Gif, null, default, first.Scope));
        await Assert.ThrowsAsync<SynologyException>(() => library.SelectAsync(a, [personal.Token], default));
        _client.UserId = "2";
        await library.ConnectAsync(b, "partner", "pw", null, default);
        Assert.NotEqual(personal.Id, (await Choice(b, null)).Id);
        await Assert.ThrowsAsync<SynologyException>(() => library.UploadAsync(b, Gif, null, default, current.Scope));
        Assert.Empty(_client.Uploads);
        _ = await library.UploadAsync(a, Gif, null, default, current.Scope);
        Assert.Single(_client.Uploads);
        await library.UnbindAsync(a, default);
        Assert.Null((await library.PickerStateAsync(a, default)).Scope);
    }

    [Fact]
    public async Task SelectRejectsThirtyOneAndPreservesThirtyOrderedChoices() {
        await using var harness = SqliteHarness.Create();
        var (a, _) = await harness.SeedCoupleAsync();
        var library = Library(harness.Db);
        await library.ConnectAsync(a, "owner", "pw", null, default);
        var choice = Assert.Single((await library.PhotosAsync(a, null, 0, default)).Items);
        await Assert.ThrowsAsync<SynologyException>(() =>
            library.SelectAsync(a, Enumerable.Repeat(choice.Token, 31).ToArray(), default));
        Assert.Empty(await harness.Db.SynologyReferences.ToListAsync());
        var photos = await library.SelectAsync(a, Enumerable.Repeat(choice.Token, 30).ToArray(), default);
        Assert.Equal(30, photos.Distinct().Count());
    }

    [Fact]
    public async Task UpgradeKeepsExistingDiaryAndDoesNotRequireBinding() {
        await using var harness = SqliteHarness.Create(false);
        var db = harness.Db;
        await db.Database.MigrateAsync("20260902090000_AddCycleNotificationSetting");
        // 此时旧版 users 表尚无 SessionVersion，不能使用当前版本的实体写入。
        const int b = 2;
        _ = await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO couple_relationships (Id, IsActive, CreatedAt) VALUES (1, 1, 0);
            INSERT INTO users (Id, UserName, Role, PasswordHash, IsActive, CreatedAt, CoupleRelationshipId)
            VALUES (1, 'boy', 1, 'test', 1, 0, 1), (2, 'girl', 2, 'test', 1, 0, 1);
            """);
        var service = Moments(db);
        _ = await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO moments (Id, Title, Slug, Content, ContentHtml, CoverUrl, MomentDate, Status, AllowComment, ViewCount, AuthorId, CreatedAt, UpdatedAt)
            VALUES (1, '旅行', 'trip', '![照片](/uploads/personal.png)', '<p><img src="/uploads/personal.png"></p>', '/uploads/personal.png', 0, 1, 1, 0, 1, 0, 0);
            """);
        db.ChangeTracker.Clear();
        await db.Database.MigrateAsync();
        var after = await service.GetByIdAsync(1);
        Assert.Equal("""<p><img src="/uploads/personal.png"></p>""", after!.ContentHtml);
        Assert.False(after.IsTrip);
        Assert.Equal("/uploads/personal.png", after.CoverUrl);
        Assert.False(new SynologyOptions("").Enabled);
        Assert.False(await service.UpdateAsync(after.Id, Entry(b, "/uploads/ordinary.png")));
        Assert.True(await service.UpdateAsync(after.Id, Entry(after.AuthorId, "/uploads/ordinary.png")));
        Assert.Empty(await db.SynologyBindings.ToListAsync());
        Assert.Empty(await db.SynologyReferences.ToListAsync());
    }

    [Fact]
    public async Task ConcurrentPublicationCannotGrantAccessToNewDraftPhotos() {
        await using var harness = SqliteHarness.Create();
        var (a, b) = await harness.SeedCoupleAsync();
        var library = Library(harness.Db);
        var service = Moments(harness.Db);
        var draft = await service.CreateAsync(Entry(a, null, MomentStatus.Draft), a);
        await using var other = harness.CreateContext();
        var stale = await other.Moments.SingleAsync();
        var url = await SelectAsync(library, a, "A");
        Assert.True(await service.UpdateAsync(draft.Id, Entry(a, url, MomentStatus.Draft)));
        stale.Status = MomentStatus.Published;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => other.SaveChangesAsync());
        Assert.Null(await library.ReadAsync(b, Id(url), SynologySize.Original, default));
    }

    [Fact]
    public async Task ExpiredPendingReferencesCannotBeReadOrPublished() {
        await using var harness = SqliteHarness.Create();
        var (a, _) = await harness.SeedCoupleAsync();
        var db = harness.Db;
        var library = Library(db);
        var url = await SelectAsync(library, a, "A");
        (await db.SynologyReferences.SingleAsync()).CreatedAt = DateTimeOffset.UtcNow.AddDays(-2);
        await db.SaveChangesAsync();
        Assert.Null(await library.ReadAsync(a, Id(url), SynologySize.Preview, default));
        await Assert.ThrowsAsync<PhotoSelectionException>(() => Moments(db).CreateAsync(Entry(a, url), a));
        _ = await SelectAsync(library, a, "A");
        Assert.NotEqual(Id(url), (await db.SynologyReferences.SingleAsync()).Id);
    }

    [Fact]
    public async Task BindingAndSelectionsArePrivateAndCannotBeTransferred() {
        await using var harness = SqliteHarness.Create(false);
        var db = harness.Db;
        await db.Database.MigrateAsync();
        var (a, b) = await harness.SeedCoupleAsync();
        var library = Library(db);
        var url = await SelectAsync(library, a, "A");
        await library.ConnectAsync(b, "B", "pw", null, default);
        var item = Assert.Single((await library.PhotosAsync(a, 10, 0, default)).Items);
        Assert.DoesNotContain("private-invite", item.Token);
        Assert.DoesNotContain(item.Name, item.ThumbUrl);
        Assert.DoesNotContain("sid-A", item.ThumbUrl);
        Assert.DoesNotContain("sid-A", (await db.SynologyBindings.SingleAsync(x => x.UserId == a)).ProtectedSession);
        Assert.DoesNotContain("private-invite", (await db.SynologyReferences.SingleAsync()).ProtectedPhoto);
        Assert.Equal("A", (await library.StatusAsync(a, default)).Account);
        Assert.Equal("B", (await library.StatusAsync(b, default)).Account);
        await Assert.ThrowsAsync<SynologyException>(() => library.ThumbAsync(b, item.Token, default));
        await Assert.ThrowsAsync<SynologyException>(() => library.SelectAsync(b, [item.Token], default));
        await Assert.ThrowsAsync<SynologyException>(() => library.SelectAsync(a, ["invalid"], default));
        await Assert.ThrowsAsync<PhotoSelectionException>(() => Moments(db).CreateAsync(Entry(b, url), b));
        Assert.Empty(await db.Moments.ToListAsync());
        Assert.Null(await library.ReadAsync(b, Id(url), SynologySize.Original, default));
        Assert.Empty(_client.Reads);
    }

    [Fact]
    public async Task PartnerAccessFollowsPublicationAndOnlySelectedPhotos() {
        await using var harness = SqliteHarness.Create();
        var (a, b) = await harness.SeedCoupleAsync();
        var db = harness.Db;
        var library = Library(db);
        var url = await SelectAsync(library, a, "A");
        var unselected = await SelectAsync(library, a, "A");
        await library.ConnectAsync(b, "B", "pw", null, default);
        var service = Moments(db);
        var entry = Entry(a, url, MomentStatus.Draft);
        entry.Password = "open";
        var moment = await service.CreateAsync(entry, a);
        var partner = new MomentViewer(true, new HashSet<int>(), b);
        var guestWithPassword = new MomentViewer(false, new HashSet<int> { moment.Id });
        Assert.Null(await service.GetDetailAsync(moment.Slug, partner));
        Assert.Empty(await service.GetLatestAsync(1, partner));
        Assert.NotNull(await library.ReadAsync(a, Id(url), SynologySize.Preview, default));
        Assert.Null(await library.ReadAsync(b, Id(url), SynologySize.Preview, default));
        await using (var other = harness.CreateContext()) {
            await Assert.ThrowsAsync<PhotoSelectionException>(() => Moments(other).UpdateAsync(moment.Id, Entry(b, url)));
        }

        entry.Status = MomentStatus.Published;
        Assert.True(await service.UpdateAsync(moment.Id, entry));
        Assert.Contains(url, (await service.GetDetailAsync(moment.Slug, partner))!.ContentHtml);
        Assert.Equal(url, Assert.Single(await service.GetLatestAsync(1, partner)).CoverUrl);
        Assert.DoesNotContain(url, (await service.GetDetailAsync(moment.Slug, guestWithPassword))!.ContentHtml);
        Assert.Empty(Assert.Single(await service.GetLatestAsync(1, guestWithPassword)).CoverUrl);
        foreach (var size in Enum.GetValues<SynologySize>()) {
            Assert.NotNull(await library.ReadAsync(b, Id(url), size, default));
            Assert.Null(await library.ReadAsync(b, Id(unselected), size, default));
            Assert.Null(await library.ReadAsync(0, Id(url), size, default));
        }
        Assert.All(_client.Reads, r => Assert.StartsWith("sid-A", r.Sid));

        entry.Status = MomentStatus.Draft;
        Assert.True(await service.UpdateAsync(moment.Id, entry));
        Assert.Null(await library.ReadAsync(b, Id(url), SynologySize.Thumb, default));
        Assert.True(await service.UpdateAsync(moment.Id, Entry(a, null)));
        Assert.Null(await library.ReadAsync(a, Id(url), SynologySize.Original, default));
        Assert.Null(await library.ReadAsync(b, Id(url), SynologySize.Preview, default));
    }

    [Fact]
    public async Task CoverRequiresActiveRelationshipAndDeletionRevokesIt() {
        await using var harness = SqliteHarness.Create();
        var (a, b) = await harness.SeedCoupleAsync();
        var db = harness.Db;
        var library = Library(db);
        var url = await SelectAsync(library, b, "B");
        var entry = Entry(b, null);
        entry.CoverUrl = url;
        var moment = await Moments(db).CreateAsync(entry, b);
        await Assert.ThrowsAsync<PhotoSelectionException>(() => Moments(db).CreateAsync(Entry(b, url), b));
        Assert.NotNull(await library.ReadAsync(a, Id(url), SynologySize.Thumb, default));
        var couple = await db.CoupleRelationships.SingleAsync();
        couple.IsActive = false;
        await db.SaveChangesAsync();
        Assert.Null(await library.ReadAsync(a, Id(url), SynologySize.Thumb, default));
        db.ChangeTracker.Clear();
        Assert.False(await Moments(db).DeleteAsync(moment.Id, a));
        Assert.True(await Moments(db).DeleteAsync(moment.Id, b));
        Assert.Single(await db.SynologyReferences.ToListAsync());
        Assert.Null(await library.ReadAsync(b, Id(url), SynologySize.Thumb, default));
        Assert.True(await Moments(db).RestoreAsync(moment.Id, b));
        Assert.NotNull(await library.ReadAsync(b, Id(url), SynologySize.Thumb, default));
        Assert.Null(await library.ReadAsync(a, Id(url), SynologySize.Thumb, default));
        Assert.Equal("B", (await library.StatusAsync(b, default)).Account);
    }

    [Fact]
    public async Task PauseRetainsReferencesAndRestoreRequiresSameServerAccountAndUserId() {
        await using var harness = SqliteHarness.Create();
        var (a, b) = await harness.SeedCoupleAsync();
        var db = harness.Db;
        var library = Library(db);
        var url = await SelectAsync(library, a, "A");
        await Moments(db).CreateAsync(Entry(a, url), a);
        var other = Library(db, "https://other.example");
        Assert.Null(await other.ReadAsync(b, Id(url), SynologySize.Thumb, default));
        await Assert.ThrowsAsync<SynologyException>(() => other.ConnectAsync(a, "A", "pw", null, default));
        await Assert.ThrowsAsync<SynologyException>(() => library.ConnectAsync(a, "B", "pw", null, default));
        _client.UserId = "999";
        await Assert.ThrowsAsync<SynologyException>(() => library.ConnectAsync(a, "A", "pw", null, default));
        _client.UserId = "1";
        await library.ConnectAsync(a, "A", "pw", null, default);
        Assert.NotNull(await library.ReadAsync(b, Id(url), SynologySize.Original, default));

        db.ChangeTracker.Clear();
        var token = Assert.Single((await library.PhotosAsync(a, null, 0, default)).Items).Token;
        var initial = await library.StatusAsync(a, default);
        Assert.Equal(1, initial.PhotoCount);
        Assert.Equal(1, initial.MomentCount);
        await library.UnbindAsync(a, default);
        var paused = await library.StatusAsync(a, default);
        Assert.Equal("A", paused.Account);
        Assert.True(paused.Paused);
        Assert.Empty((await db.SynologyBindings.SingleAsync()).ProtectedSession);
        Assert.Single(await db.SynologyReferences.ToListAsync());
        Assert.Null(await library.ReadAsync(a, Id(url), SynologySize.Thumb, default));
        Assert.Null(await library.ReadAsync(b, Id(url), SynologySize.Preview, default));
        await Assert.ThrowsAsync<SynologyException>(() => library.SelectAsync(a, [token], default));
        await Assert.ThrowsAsync<SynologyException>(() => library.ForgetAsync(a, initial.ForgetToken, default));
        await Assert.ThrowsAsync<SynologyException>(() => other.ConnectAsync(a, "A", "pw", null, default));
        await Assert.ThrowsAsync<SynologyException>(() => library.ConnectAsync(a, "B", "pw", null, default));
        _client.UserId = "999";
        await Assert.ThrowsAsync<SynologyException>(() => library.ConnectAsync(a, "A", "pw", null, default));
        _client.UserId = "1";
        await library.ConnectAsync(a, "A", "pw", null, default);
        await Assert.ThrowsAsync<SynologyException>(() => library.SelectAsync(a, [token], default));
        Assert.NotNull(await library.ReadAsync(b, Id(url), SynologySize.Preview, default));
        var restored = await library.StatusAsync(a, default);
        Assert.False(restored.Paused);
        await Assert.ThrowsAsync<SynologyException>(() => library.ForgetAsync(a, paused.ForgetToken, default));
        await library.ForgetAsync(a, restored.ForgetToken, default);
        Assert.Null((await library.StatusAsync(a, default)).Account);
        await library.ConnectAsync(a, "B", "pw", null, default);
        Assert.Null(await library.ReadAsync(b, Id(url), SynologySize.Original, default));
        Assert.Empty(await db.SynologyReferences.ToListAsync());
    }

    [Fact]
    public async Task DiagnosticsCheckOnlyAuthorReferencesAndReportRecoverableErrors() {
        await using var harness = SqliteHarness.Create();
        var (a, b) = await harness.SeedCoupleAsync();
        var library = Library(harness.Db);
        var url = await SelectAsync(library, a, "A");
        var moment = await Moments(harness.Db).CreateAsync(Entry(a, url), a);
        Assert.Null(await library.CheckAsync(b, moment.Id, 0, default));
        Assert.Equal("serverChanged", (await Library(harness.Db, "https://other.example").CheckAsync(a, moment.Id, 0, default))!.Status);
        Assert.Empty(_client.Reads);
        var report = await library.CheckAsync(a, moment.Id, 0, default);
        Assert.Equal("ok", report!.Status);
        Assert.Equal(new PhotoCheck(url, true), Assert.Single(report.Items));
        Assert.Equal(SynologySize.Thumb, Assert.Single(_client.Reads).Size);
        _client.Failure = new SynologyException("removed");
        report = await library.CheckAsync(a, moment.Id, 0, default);
        Assert.Equal("unavailable", report!.Status);
        Assert.Equal(1, report.UnavailableCount);
        _client.Failure = new SynologyException("offline", offline: true);
        Assert.Equal("offline", (await library.CheckAsync(a, moment.Id, 0, default))!.Status);
        _client.Failure = new SynologyException("expired", expired: true);
        Assert.Equal("reconnect", (await library.CheckAsync(a, moment.Id, 0, default))!.Status);
        await library.UnbindAsync(a, default);
        Assert.Equal("paused", (await library.CheckAsync(a, moment.Id, 0, default))!.Status);
        await library.ForgetAsync(a, (await library.StatusAsync(a, default)).ForgetToken, default);
        var forgotten = await library.CheckAsync(a, moment.Id, 0, default);
        Assert.Equal("unbound", forgotten!.Status);
        Assert.Equal(new PhotoCheck(url, false), Assert.Single(forgotten.Items));
        await library.ConnectAsync(a, "other", "pw", null, default);
        var orphaned = await library.CheckAsync(a, moment.Id, 0, default);
        Assert.Equal("unavailable", orphaned!.Status);
        Assert.Equal(new PhotoCheck(url, false), Assert.Single(orphaned.Items));
        Assert.Equal(4, _client.Reads.Count);
    }

    [Fact]
    public async Task DiagnosticsPaginateOneDiaryAndDoNotDoubleCountItsCover() {
        await using var harness = SqliteHarness.Create();
        var (a, _) = await harness.SeedCoupleAsync();
        var library = Library(harness.Db);
        await library.ConnectAsync(a, "A", "pw", null, default);
        var token = Assert.Single((await library.PhotosAsync(a, null, 0, default)).Items).Token;
        var first = await library.SelectAsync(a, Enumerable.Repeat(token, 30).ToArray(), default);
        var last = Assert.Single(await library.SelectAsync(a, [token], default));
        var entry = Entry(a, null);
        entry.Content = string.Join("\n\n", first.Append(last).Select(url => $"![照片]({url})"));
        var moment = await Moments(harness.Db).CreateAsync(entry, a);
        var page = await library.CheckAsync(a, moment.Id, 0, default);
        Assert.Equal(30, page!.CheckedCount);
        Assert.True(page.HasMore);
        Assert.Equal(30, page.NextOffset);
        var tail = await library.CheckAsync(a, moment.Id, 30, default);
        Assert.Single(tail!.Items);
        Assert.False(tail.HasMore);
        Assert.Equal(31, page.Items.Concat(tail.Items).Select(x => x.Url).Distinct().Count());
    }

    [Fact]
    public async Task DraftReferencesSurvivePendingCleanupAndAreOnlyVisibleToTheAuthor() {
        await using var harness = SqliteHarness.Create();
        var (a, b) = await harness.SeedCoupleAsync();
        var db = harness.Db;
        var library = Library(db);
        var url = await SelectAsync(library, a, "A");
        var draftId = Guid.NewGuid();
        db.EditorDrafts.Add(new() { Id = draftId, UserId = a, UpdatedAt = DateTimeOffset.UtcNow, ProtectedInput = "draft" });
        var reference = await db.SynologyReferences.SingleAsync();
        reference.EditorDraftId = draftId;
        reference.CreatedAt = DateTimeOffset.UtcNow.AddDays(-2);
        await db.SaveChangesAsync();
        _ = await SelectAsync(library, a, "A");
        Assert.NotNull(await library.ReadAsync(a, Id(url), SynologySize.Thumb, default));
        Assert.Null(await library.ReadAsync(b, Id(url), SynologySize.Thumb, default));
    }

    [Fact]
    public async Task ForgetConfirmationCannotTransferAcrossAccountsOrChangedPhotoCounts() {
        await using var harness = SqliteHarness.Create();
        var (a, b) = await harness.SeedCoupleAsync();
        var library = Library(harness.Db);
        await library.ConnectAsync(a, "A", "pw", null, default);
        await library.ConnectAsync(b, "B", "pw", null, default);
        var status = await library.StatusAsync(a, default);
        await Assert.ThrowsAsync<SynologyException>(() => library.ForgetAsync(b, status.ForgetToken, default));
        var photo = Assert.Single((await library.PhotosAsync(a, null, 0, default)).Items);
        _ = await library.SelectAsync(a, [photo.Token], default);
        await Assert.ThrowsAsync<SynologyException>(() => library.ForgetAsync(a, status.ForgetToken, default));
        Assert.Equal(2, await harness.Db.SynologyBindings.CountAsync());
        Assert.Single(await harness.Db.SynologyReferences.ToListAsync());
    }

    [Fact]
    public async Task UploadReceiptsAreEncryptedIsolatedDurableAndPermitReuploadAfterDeletion() {
        await using var harness = SqliteHarness.Create();
        var (a, b) = await harness.SeedCoupleAsync();
        var library = Library(harness.Db);
        await library.ConnectAsync(a, "A", "pw", null, default);
        _client.UserId = "2";
        await library.ConnectAsync(b, "B", "pw", null, default);
        var first = await library.UploadAsync(a, Gif, null, default);
        Assert.False(first.Duplicate);
        var encrypted = await File.ReadAllBytesAsync(Assert.Single(_data.GetFiles("*.bin", SearchOption.AllDirectories)).FullName);
        Assert.Equal(-1, encrypted.AsSpan().IndexOf("upload.png"u8));
        Assert.Equal(-1, encrypted.AsSpan().IndexOf(Gif));
        var restarted = new SynologyLibrary(harness.Db, _client, _client, _provider, new SynologyOptions("https://nas.example:5001"),
            TestDoubles.Clock(), _gate, new SynologyUploadReceipts(new ConfigurationStore(_data.FullName), _provider));
        var repeat = await restarted.UploadAsync(a, Gif, null, default);
        Assert.True(repeat.Duplicate);
        Assert.Null(repeat.Item);
        Assert.Single(_client.Uploads);
        Assert.False((await restarted.UploadAsync(b, Gif, null, default)).Duplicate);
        _client.UploadExists = false;
        Assert.False((await restarted.UploadAsync(a, Gif, null, default)).Duplicate);
        Assert.Equal(3, _client.Uploads.Count);
        await restarted.ForgetAsync(a, (await library.StatusAsync(a, default)).ForgetToken, default);
        Assert.Single(_data.GetFiles("*.bin", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task CacheRequiresFreshNasAuthorizationAndNeverSharesAcrossSessionsOrStoresOriginals() {
        using var cache = new PrivatePhotoCache(1);
        using var gate = new SynologyReadGate(cache);
        var id = Guid.NewGuid();
        var owner = new SynologySession("session-one", UserId: "1");
        var photo = new SynologyPhoto(1, "image.jpg", "key", ThumbnailId: 55);
        var first = await gate.ReadAsync(_client, id, owner, photo, SynologySize.Preview, default);
        Assert.Same(first, await gate.ReadAsync(_client, id, owner, photo, SynologySize.Preview, default));
        Assert.Single(_client.Reads);
        Assert.Equal(1, _client.Validations);
        _client.Expired = true;
        await Assert.ThrowsAsync<SynologyException>(() => gate.ReadAsync(_client, id, owner, photo, SynologySize.Preview, default));
        Assert.Equal(2, _client.Validations);
        _client.Expired = false;
        var newSession = owner with { Sid = "session-two" };
        Assert.NotSame(first, await gate.ReadAsync(_client, id, newSession, photo, SynologySize.Preview, default));
        Assert.NotSame(first, await gate.ReadAsync(_client, id, owner, photo with { SharedContext = "other" }, SynologySize.Preview, default));
        using var original = await gate.ReadAsync(_client, id, owner, photo, SynologySize.Original, default);
        using var second = await gate.ReadAsync(_client, id, owner, photo, SynologySize.Original, default);
        Assert.NotSame(original, second);
        Assert.Equal(5, _client.Reads.Count);
        Assert.Equal(2, _client.Validations);
    }

    [Fact]
    public async Task ConcurrentPreviewsShareOnlyTheSameActiveRequestAndALeavingViewerDoesNotCancelOthers() {
        var id = Guid.NewGuid();
        var owner = new SynologySession("sid", UserId: "1");
        var photo = new SynologyPhoto(1, "image.jpg", "key", ThumbnailId: 55);
        var pending = new TaskCompletionSource<SynologyImage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _client.Pending = pending.Task;
        using var stop = new CancellationTokenSource();
        var one = _gate.ReadAsync(_client, id, owner, photo, SynologySize.Preview, stop.Token);
        var two = _gate.ReadAsync(_client, id, owner, photo, SynologySize.Preview, default);
        var other = _gate.ReadAsync(_client, Guid.NewGuid(), owner, photo, SynologySize.Preview, default);
        Assert.Equal(2, _client.Reads.Count);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => one);
        pending.SetResult(new SynologyImage([1], "image/jpeg"));
        await Task.WhenAll(two, other);
        Assert.Equal(2, _client.Reads.Count);
    }

    [Fact]
    public async Task SlowPhotoRequestStopsIfTheAuthorPausesOrWithdrawsBeforeTheResponse() {
        await using var harness = SqliteHarness.Create();
        var (a, b) = await harness.SeedCoupleAsync();
        var library = Library(harness.Db);
        var url = await SelectAsync(library, a, "A");
        var moment = await Moments(harness.Db).CreateAsync(Entry(a, url), a);
        await using var viewer = harness.CreateContext();
        var request = Library(viewer);
        var slow = new TaskCompletionSource<SynologyImage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _client.Pending = slow.Task;
        var read = request.ReadAsync(b, Id(url), SynologySize.Preview, default);
        Assert.Single(_client.Reads);
        Assert.True(await Moments(harness.Db).UpdateAsync(moment.Id, Entry(a, url, MomentStatus.Draft)));
        slow.SetResult(new SynologyImage([1], "image/jpeg"));
        Assert.Null(await read);

        var picker = Assert.Single((await request.PhotosAsync(a, null, 0, default)).Items);
        slow = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _client.Pending = slow.Task;
        var thumb = request.ThumbAsync(a, picker.Token, default);
        Assert.Equal(2, _client.Reads.Count);
        await library.UnbindAsync(a, default);
        slow.SetResult(new SynologyImage([1], "image/jpeg"));
        await Assert.ThrowsAsync<SynologyException>(() => thumb);
    }

    [Fact]
    public async Task ThirdOriginalWaitsUntilThePreviousStreamIsDisposed() {
        var id = Guid.NewGuid();
        var owner = new SynologySession("sid", UserId: "1");
        var photo = new SynologyPhoto(1, "image.jpg", "key", ThumbnailId: 55);
        using var first = await _gate.ReadAsync(_client, id, owner, photo, SynologySize.Original, default);
        using var second = await _gate.ReadAsync(_client, id, owner, photo, SynologySize.Original, default);
        var third = _gate.ReadAsync(_client, id, owner, photo, SynologySize.Original, default);
        Assert.False(third.IsCompleted);
        Assert.Equal(2, _client.Reads.Count);
        first.Dispose();
        using var result = await third.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(3, _client.Reads.Count);
    }

    [Fact]
    public async Task ViewOnlyAlbumUsesItsExistingPreviewWithoutAnotherDownloadOnFailure() {
        await using var harness = SqliteHarness.Create();
        var (a, _) = await harness.SeedCoupleAsync();
        var library = Library(harness.Db);
        var url = await SelectAsync(library, a, "A");
        _client.BlockOriginal = true;
        Assert.NotNull(await library.ReadAsync(a, Id(url), SynologySize.Preview, default));
        await Assert.ThrowsAsync<SynologyException>(() => library.ReadAsync(a, Id(url), SynologySize.Original, default));
        Assert.Equal([SynologySize.Preview, SynologySize.Original], _client.Reads.Select(x => x.Size));
        _client.Expired = true;
        Assert.Equal("已过期", (await library.StatusAsync(a, default)).Warning);
        await Assert.ThrowsAsync<SynologyException>(() => library.ReadAsync(a, Id(url), SynologySize.Original, default));
        Assert.Equal(3, _client.Reads.Count);
    }

    private static readonly byte[] Gif = Convert.FromHexString("47494638396101000100800000FF00000000FF2C00000000010001000002024401003B");

    [Fact]
    public async Task DiaryDefaultIsBoundToTheOwnerAndRequiresCurrentSessionAndPrivateAlbum() {
        await using var harness = SqliteHarness.Create();
        var (a, b) = await harness.SeedCoupleAsync();
        var library = Library(harness.Db);
        await library.ConnectAsync(a, "A", "pw", null, default);
        var scope = (await library.PickerStateAsync(a, default)).Scope;
        await library.SetDefaultAlbumAsync(a, 17, scope, default);
        Assert.Empty(_client.Uploads);
        await Assert.ThrowsAsync<SynologyException>(() => library.SetDefaultAlbumAsync(a, 0, scope, default));
        await Assert.ThrowsAsync<SynologyException>(() => library.SetDefaultAlbumAsync(a, 99, scope, default));
        await Assert.ThrowsAsync<SynologyException>(() => library.SetDefaultAlbumAsync(a, null, null, default));
        await library.ConnectAsync(b, "B", "pw", null, default);
        await Assert.ThrowsAsync<SynologyException>(() => library.SetDefaultAlbumAsync(b, 17, scope, default));
        Assert.Null((await library.UploadAlbumsAsync(b, 0, default, diary: true)).DefaultAlbumId);
        Assert.Null((await library.UploadAlbumsAsync(a, 0, default)).DefaultAlbumId); // 头像不沿用日记选择。

        await using var other = harness.CreateContext();
        var restarted = Library(other);
        await restarted.ConnectAsync(a, "A", "pw", null, default);
        await Assert.ThrowsAsync<SynologyException>(() => restarted.SetDefaultAlbumAsync(a, null, scope, default));
        var page = await restarted.UploadAlbumsAsync(a, 0, default, diary: true);
        Assert.Equal(17, page.DefaultAlbumId);
        Assert.Equal(17, Assert.Single(page.Items).Id);
        _ = await restarted.UploadAsync(a, Gif, null, default, page.Scope);
        Assert.Null(Assert.Single(_client.Uploads).AlbumId); // 本批明确选择仅存图库。
        await restarted.SetDefaultAlbumAsync(a, null, page.Scope, default);
        Assert.Null((await restarted.UploadAlbumsAsync(a, 0, default, diary: true)).DefaultAlbumId);
    }

    [Fact]
    public async Task DiaryCanPreselectALaterAlbumButMustNotSubstituteWhenItBecomesUnavailable() {
        await using var harness = SqliteHarness.Create();
        var (a, _) = await harness.SeedCoupleAsync();
        var library = Library(harness.Db);
        await library.ConnectAsync(a, "A", "pw", null, default);
        var scope = (await library.PickerStateAsync(a, default)).Scope;
        await library.SetDefaultAlbumAsync(a, 28, scope, default);
        var page = await library.UploadAlbumsAsync(a, 0, default, diary: true);
        Assert.Equal(28, page.DefaultAlbumId);
        Assert.Equal([28L, 17L], page.Items.Select(x => x.Id));
        _client.AlbumAvailable = false;
        page = await library.UploadAlbumsAsync(a, 0, default, diary: true);
        Assert.Equal(28, page.DefaultAlbumId);
        Assert.Equal(17, Assert.Single(page.Items).Id);
        await Assert.ThrowsAsync<SynologyException>(() => library.SetDefaultAlbumAsync(a, 28, scope, default));
        await library.SetDefaultAlbumAsync(a, null, scope, default);
        Assert.Null((await library.UploadAlbumsAsync(a, 0, default, diary: true)).DefaultAlbumId);
        Assert.Empty(_client.Uploads);
    }

    [Fact]
    public async Task OriginalGoesToTheBoundAccountAndOnlyItCanCropOrSelectTheResult() {
        await using var harness = SqliteHarness.Create();
        var (a, b) = await harness.SeedCoupleAsync();
        var library = Library(harness.Db);
        await library.ConnectAsync(a, "A", "pw", null, default);
        await Assert.ThrowsAsync<SynologyException>(() => library.UploadAsync(b, Gif, null, default));
        _client.UserId = "2";
        await library.ConnectAsync(b, "B", "pw", null, default);
        Assert.Equal("2", Assert.Single((await library.UploadAlbumsAsync(b, 0, default)).Items).Name);
        Assert.Equal("1", Assert.Single((await library.UploadAlbumsAsync(a, 0, default)).Items).Name);
        await Assert.ThrowsAsync<InvalidDataException>(() => library.UploadAsync(a, [1], null, default));
        await Assert.ThrowsAsync<SynologyException>(() => library.UploadAsync(a, Gif, 0, default));
        var result = await library.UploadAsync(b, Gif, 17, default);
        var upload = Assert.Single(_client.Uploads);
        Assert.StartsWith("sid-B", upload.Sid);
        Assert.Equal(17, upload.AlbumId);
        Assert.Matches(@"^OurStory-\d{8}-\d{6}-[0-9a-f]{32}\.gif$", upload.Name);
        Assert.Equal(Gif, upload.Bytes);
        Assert.False(result.Partial);
        var token = result.Item!.Token;
        await Assert.ThrowsAsync<SynologyException>(() => library.PreviewAsync(a, token, default));
        await Assert.ThrowsAsync<SynologyException>(() => library.SelectAsync(a, [token], default));
        await library.PreviewAsync(b, token, default);
        Assert.Equal((upload.Sid, SynologySize.Preview), Assert.Single(_client.Reads));
        Assert.Empty(await harness.Db.SynologyReferences.ToListAsync());
        var url = Assert.Single(await library.SelectAsync(b, [token], default));
        Assert.Null(await library.ReadAsync(a, Id(url), SynologySize.Original, default));
        await Moments(harness.Db).CreateAsync(Entry(b, url), b);
        Assert.NotNull(await library.ReadAsync(a, Id(url), SynologySize.Original, default));
        Assert.Equal((upload.Sid, SynologySize.Original), _client.Reads.Last());
    }

    [Fact]
    public async Task UnindexedUploadAndPartialAlbumSuccessDoNotTriggerRetriesOrAutomaticDiaryLinks() {
        await using var harness = SqliteHarness.Create();
        var (a, _) = await harness.SeedCoupleAsync();
        var library = Library(harness.Db);
        await library.ConnectAsync(a, "A", "pw", null, default);
        _client.Result = new(null);
        var pending = await library.UploadAsync(a, Gif, null, default);
        Assert.Null(pending.Item);
        Assert.Contains("索引", pending.Message);
        Assert.True((await library.UploadAsync(a, Gif, null, default)).Duplicate);
        _client.Result = new(new SynologyPhoto(90, "upload.gif", ""), "未加入相册");
        var otherGif = Gif.ToArray();
        otherGif[13] = 0;
        var partial = await library.UploadAsync(a, otherGif, 17, default);
        Assert.NotNull(partial.Item);
        Assert.True(partial.Partial);
        Assert.Equal("未加入相册", partial.Message);
        var retry = await library.UploadAsync(a, otherGif, 17, default);
        Assert.True(retry.Duplicate);
        Assert.Contains("未更改相册", retry.Message);
        Assert.Equal(2, _client.Uploads.Count);
        Assert.NotEqual(_client.Uploads[0].Name, _client.Uploads[1].Name);
        Assert.Empty(await harness.Db.SynologyReferences.ToListAsync());
    }

    [Theory]
    [InlineData("http://nas.example:5000")]
    [InlineData("https://user:password@nas.example")]
    [InlineData("https://nas.example/photos")]
    [InlineData("https://nas.example/?token=something")]
    [InlineData("file:///")]
    public void RejectsUnsafeServerConfiguration(string url) =>
        Assert.Throws<InvalidOperationException>(() => new SynologyOptions(url));

    private sealed class PhotosStub : ISynologyPhotosClient, ISynologyUploadClient {
        public List<(string Sid, string Name, byte[] Bytes, long? AlbumId)> Uploads { get; } = [];
        public SynologyUploadResult Result { get; set; } = new(new SynologyPhoto(88, "upload.png", "uploaded-key"));
        public Task<SynologyPage<SynologyAlbum>> UploadAlbumsAsync(SynologySession session, int offset, int limit, CancellationToken cancellationToken) =>
            Task.FromResult(new SynologyPage<SynologyAlbum>([new SynologyAlbum(17, session.UserId!)], false));
        public bool AlbumAvailable { get; set; } = true;
        public Task<SynologyAlbum?> UploadAlbumAsync(SynologySession session, long albumId, CancellationToken ct) =>
            Task.FromResult(AlbumAvailable && albumId is 17 or 28 ? new SynologyAlbum(albumId, session.UserId!) : null);
        public bool UploadExists { get; set; } = true;
        public Task<bool> UploadedItemExistsAsync(SynologySession session, SynologyPhoto photo, CancellationToken ct) =>
            Task.FromResult(UploadExists);
        public Task<SynologyUploadResult> UploadAsync(SynologySession session, string fileName, byte[] bytes,
            long? albumId, DateOnly uploadDate, CancellationToken cancellationToken) {
            Uploads.Add((session.Sid, fileName, bytes, albumId));
            return Task.FromResult(Result);
        }

        public string UserId { get; set; } = "1";
        public bool Expired { get; set; }
        public SynologyException? Failure { get; set; }
        public Task<SynologyImage>? Pending { get; set; }
        public int Validations { get; private set; }
        public Task<string?> ValidateThumbnailAsync(SynologySession session, SynologyPhoto photo, CancellationToken ct) {
            Validations++;
            return Expired ? throw new SynologyException("expired", true) : Task.FromResult<string?>(photo.ThumbnailKey);
        }
        public bool BlockOriginal { get; set; }
        public List<(string Sid, SynologySize Size)> Reads { get; } = [];
        public Task<SynologySession> LoginAsync(string account, string password, string? otp, CancellationToken cancellationToken) =>
            Task.FromResult(new SynologySession("sid-" + account + Guid.NewGuid(), "token", UserId));
        public Task LogoutAsync(SynologySession session, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<SynologyPage<SynologyAlbum>> AlbumsAsync(SynologySession session, bool shared, int offset, int limit, CancellationToken cancellationToken) =>
            Expired ? throw new SynologyException("已过期", true) : Task.FromResult(new SynologyPage<SynologyAlbum>([], false));
        public Task<SynologyPage<SynologyPhoto>> PhotosAsync(SynologySession session, long? albumId, int offset, int limit,
            CancellationToken cancellationToken, DateOnly? date = null) =>
            Task.FromResult(new SynologyPage<SynologyPhoto>([new SynologyPhoto(44, "personal.jpg", "key", albumId, SharedContext: albumId == 10 ? "private-invite" : null)], false));
        public Task<SynologyImage> ImageAsync(SynologySession session, SynologyPhoto photo, SynologySize size, CancellationToken cancellationToken) {
            Reads.Add((session.Sid, size));
            if (Failure is not null) {
                throw Failure;
            }
            if (Expired || (BlockOriginal && size == SynologySize.Original)) {
                throw new SynologyException("unavailable", Expired);
            }

            return Pending?.WaitAsync(cancellationToken) ?? Task.FromResult(new SynologyImage([1, 2, 3], "image/jpeg"));
        }
    }
}
