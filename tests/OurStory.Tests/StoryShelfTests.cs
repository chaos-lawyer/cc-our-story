// Licensed under the MIT License.
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Configuration;
using OurStory.Core.Entities;
using OurStory.Data;
using OurStory.Web.Infrastructure;
using OurStory.Web.Synology;
using System.Text.Json;
using Xunit;

namespace OurStory.Tests;

public sealed class StoryShelfTests : IDisposable {
    private readonly SynologyReadGate _gate = new();
    private readonly HttpClient _client = new();
    private readonly EphemeralDataProtectionProvider _keys = new();
    private readonly SynologyOptions _options = new("https://nas.example/");
    private readonly ConfigurationStore _store = new(".");

    public void Dispose() {
        _gate.Dispose();
        _client.Dispose();
    }

    private StoryShelf Shelf(OurStoryDbContext db) {
        var clock = TestDoubles.Clock();
        var client = new SynologyPhotosClient(_client);
        var library = new SynologyLibrary(db, client, client, _keys, _options, clock, _gate, new SynologyUploadReceipts(_store, _keys));
        var book = new MemoryBook(db, clock, library, _options);
        return new(db, book, new MemoryLocations(db, clock, book, library, _options, _keys), clock);
    }

    [Fact]
    public async Task UpgradeKeepsOriginalStoryAndSupportsReferencesWithoutCopyingOrDeletingItsSources() {
        await using var h = SqliteHarness.Create(createSchema: false);
        var db = h.Db;
        await db.Database.MigrateAsync("20261230014046_MomentWeatherAndTags");
        var (a, b) = await h.SeedCoupleAsync();
        var date = new DateOnly(2026, 5, 20);
        var trip = new Moment {
            Title = "看海", Slug = "sea", Content = "早起", ContentHtml = "<p>早起</p>", Tags = "假期", Weather = "晴",
            AuthorId = a, MomentDate = TestDoubles.Clock().ToUtc(date.ToDateTime(TimeOnly.MinValue)),
            CoverUrl = "/uploads/sea.jpg"
        };
        var check = new ChecklistItem { Title = "坐船", RelationshipId = (await db.CoupleRelationships.SingleAsync()).Id,
            Done = true, CompletedOn = date };
        var anniversary = new Anniversary { Title = "第一次旅行", AuthorId = b, AnniversaryDate = date };
        db.AddRange(check, trip, anniversary);
        await db.SaveChangesAsync();
        await db.Database.MigrateAsync();
        var shelf = Shelf(db);
        Assert.False(await db.StoryCollections.AnyAsync());
        var id = (await shelf.CreateAsync(a, new("旅行", "一路向南", true, date, date), default))!.Value;
        var version = 1;
        foreach (var kind in new[] { "diary", "photo", "check", "date" }) {
            var page = await shelf.ChoicesAsync(a, kind, null, 1, date, date, default);
            var value = Assert.Single(page.Items).Key;
            Assert.True(await shelf.AddAsync(b, id, version++, kind, null, 1, false, [value, value], default));
        }
        var view = await shelf.ReadAsync(b, id, true, default);
        Assert.Equal(4, view.Items.Count);
        Assert.Equal("早起", Assert.Single(view.Readings).Value.Body);
        Assert.True(await shelf.LinkAsync(a, check.Id, trip.Id, false, default));
        Assert.True(await shelf.LinkAsync(b, check.Id, trip.Id, false, default));
        Assert.Single(await shelf.ByChecklistAsync(a, [check.Id], default));
        Assert.Equal(2, (await shelf.ByDiaryAsync(b, trip.Id, default)).Count);
        check.Done = false;
        trip.CoverUrl = null;
        db.Remove(anniversary);
        await db.SaveChangesAsync();
        Assert.Equal("diary", Assert.Single((await shelf.ReadAsync(a, id, false, default)).Items).Kind);
        trip.Status = MomentStatus.Draft;
        await db.SaveChangesAsync();
        Assert.Empty((await shelf.ReadAsync(b, id, true, default)).Items);
        Assert.Empty(await shelf.ByChecklistAsync(b, [check.Id], default));
        db.Remove(await db.StoryCollections.SingleAsync());
        await db.SaveChangesAsync();
        Assert.Empty(await db.StorySelections.ToListAsync());
        var original = await db.Moments.AsNoTracking().SingleAsync();
        Assert.Equal(("早起", "晴", "假期"), (original.Content, original.Weather, original.Tags));
        Assert.True(await db.ChecklistItems.AnyAsync());
    }

    [Fact]
    public async Task OnlySelectedDiariesBringTheirConsentedPlacesAndPhotoAccessIsRechecked() {
        await using var h = SqliteHarness.Create();
        var db = h.Db;
        var (a, b) = await h.SeedCoupleAsync();
        var shelf = Shelf(db);
        var binding = new SynologyBinding { UserId = a, Server = _options.Server!.AbsoluteUri, ProtectedSession = "sample" };
        SynologyReference Photo(string title) {
            var reference = new SynologyReference {
                Binding = binding, ProtectedPhoto = "sample",
                Moment = new Moment { AuthorId = a, Slug = title, Title = title, MomentDate = DateTimeOffset.UtcNow }
            };
            reference.ProtectedLocation = _keys.CreateProtector("OurStory.Map.v1", reference.Id.ToString("N"))
                .Protect("""{"Latitude":25.65,"Longitude":100.17}""");
            return reference;
        }
        var chosen = Photo("lake");
        db.AddRange(chosen, Photo("other"));
        await db.SaveChangesAsync();
        var id = (await shelf.CreateAsync(a, new("旅行", null, true, null, null), default))!.Value;
        var key = Assert.Single((await shelf.ChoicesAsync(b, "photo", "lake", 1, null, null, default)).Items).Key;
        Assert.True(await shelf.AddAsync(b, id, 1, "photo", "lake", 1, true, [key], default));
        Assert.Empty((await shelf.ReadAsync(b, id, false, default)).Places);
        Assert.True(await shelf.AddAsync(a, id, 2, "diary", null, 1, true, [$"diary:{chosen.MomentId}:"], default));
        Assert.Equal(chosen.MomentId, Assert.Single((await shelf.ReadAsync(b, id, false, default)).Places).MomentId);
        chosen.ProtectedLocation = null;
        await db.SaveChangesAsync();
        var noPosition = await shelf.ReadAsync(b, id, false, default);
        Assert.Empty(noPosition.Places);
        Assert.Equal(2, noPosition.Items.Count);
        binding.ProtectedSession = "";
        await db.SaveChangesAsync();
        var withoutPhotos = await shelf.ReadAsync(b, id, true, default);
        Assert.Null(Assert.Single(withoutPhotos.Items).Picture);
        Assert.Empty(withoutPhotos.Places);
    }

    [Fact]
    public async Task TravelPreviewRequiresConfirmationAndRechecksThePlanAndEverySelection() {
        await using var h = SqliteHarness.Create();
        var db = h.Db;
        var (a, b) = await h.SeedCoupleAsync();
        var pair = (await db.CoupleRelationships.SingleAsync()).Id;
        var shelf = Shelf(db);
        var date = new DateOnly(2026, 6, 1);
        var start = TestDoubles.Clock().ToUtc(date.ToDateTime(TimeOnly.MinValue));
        var trip = new SharedPlan { Title = "出海", Kind = "travel", RelationshipId = pair };
        var other = new SharedPlan { Title = "考试", Kind = "study", RelationshipId = pair };
        var early = new ChecklistItem { Title = "订船", RelationshipId = pair, Done = true, CompletedOn = date.AddDays(-1) };
        var done = new ChecklistItem { Title = "喂海鸥", RelationshipId = pair, Done = true, CompletedOn = date };
        var diary = new Moment { AuthorId = b, Title = "海风", Slug = "wind", MomentDate = start, CoverUrl = "/uploads/sea.jpg" };
        var draft = new Moment { AuthorId = a, Title = "草稿", Slug = "draft", MomentDate = start, Status = MomentStatus.Draft };
        db.AddRange(trip, other, diary, draft, done, new ChecklistPlan { Item = early, Plan = trip },
            new ChecklistItem { Title = "未实现", RelationshipId = pair },
            new ChecklistItem { Title = "别的日子", RelationshipId = pair, Done = true, CompletedOn = date.AddDays(-1) },
            new Moment { AuthorId = a, Title = "归途", Slug = "back", MomentDate = start.AddDays(1) });
        await db.SaveChangesAsync();
        Assert.Null(await shelf.TravelAsync(-1, trip.Id, default));
        Assert.Null(await shelf.TravelAsync(a, other.Id, default));
        var source = (await shelf.TravelAsync(a, trip.Id, default))!;
        Assert.Equal(early.CompletedOn, source.SuggestedDate);
        Assert.Equal(early.Id, Assert.Single(source.Wishes));
        var preview = await shelf.PreviewAsync(a, source, date, date, default);
        Assert.False(preview.Limited);
        Assert.Equal(4, preview.Items.Count);
        Assert.Contains(preview.Items, i => i.Title == done.Title);
        var selected = preview.Items.Select(i => i.Key).ToArray();
        var info = new CollectionInfo("写给海风", null, true, date, date);
        Assert.Null(await shelf.CreateTravelAsync(b, trip.Id, trip.Version, info, [], default));
        Assert.Null(await shelf.CreateTravelAsync(a, trip.Id, trip.Version + 1, info, selected, default));
        Assert.Null(await shelf.CreateTravelAsync(a, trip.Id, trip.Version, info, [.. selected, $"diary:{draft.Id}:"], default));
        Assert.Null(await shelf.CreateTravelAsync(a, trip.Id, trip.Version, info, [$"photo:{diary.Id}:/uploads/fake.jpg"], default));
        done.Done = false;
        await db.SaveChangesAsync();
        Assert.Null(await shelf.CreateTravelAsync(a, trip.Id, trip.Version, info, selected, default));
        Assert.Empty(await db.StoryCollections.ToListAsync());
        var diaryKey = $"diary:{diary.Id}:";
        var result = (await shelf.CreateTravelAsync(b, trip.Id, trip.Version, info, [diaryKey, diaryKey], default))!.Value;
        Assert.True(result.Created);
        Assert.Equal((result.Id, false), await shelf.CreateTravelAsync(a, trip.Id, trip.Version, info, selected, default));
        Assert.Equal(trip.Id, (await db.StoryCollections.SingleAsync()).SharedPlanId);
        Assert.Equal(diaryKey, Assert.Single(await shelf.SelectedKeysAsync(a, result.Id, default)));
        db.Remove(trip);
        await db.SaveChangesAsync();
        Assert.Null((await db.StoryCollections.AsNoTracking().SingleAsync()).SharedPlanId);
        Assert.Single((await shelf.ReadAsync(a, result.Id, false, default)).Items);
    }

    [Fact]
    public async Task TravelPreviewGroupsTheSameAuthorizedPhotoAndRechecksBindingBeforeConfirm() {
        await using var h = SqliteHarness.Create();
        var db = h.Db;
        var (a, b) = await h.SeedCoupleAsync();
        var shelf = Shelf(db);
        var day = new DateOnly(2026, 12, 26);
        var plan = new SharedPlan { Title = "看海", Kind = "travel", RelationshipId = (await db.CoupleRelationships.SingleAsync()).Id };
        db.Add(plan);
        var binding = new SynologyBinding { UserId = a, Server = _options.Server!.AbsoluteUri, ProtectedSession = "sample" };
        foreach (var slug in new[] { "sun", "sea" }) {
            var photo = new SynologyReference { Binding = binding,
                Moment = new Moment { AuthorId = a, Slug = slug, MomentDate = TestDoubles.Clock().ToUtc(day.ToDateTime(TimeOnly.MinValue)) } };
            photo.ProtectedPhoto = _keys.CreateProtector("OurStory.Synology.v1", binding.Server,
                binding.Id.ToString("N"), photo.Id.ToString("N")).Protect(JsonSerializer.Serialize(new SynologyPhoto(32, "wave.jpg", "test")));
            db.Add(photo);
        }
        await db.SaveChangesAsync();
        var source = (await shelf.TravelAsync(b, plan.Id, default))!;
        var preview = await shelf.PreviewAsync(b, source, day, day, default);
        Assert.Equal(2, preview.Items.Count(i => i.Kind == "diary"));
        var pick = Assert.Single(preview.Items, i => i.Kind == "photo");
        Assert.DoesNotContain("wave.jpg", pick.Key);
        binding.ProtectedSession = "";
        await db.SaveChangesAsync();
        Assert.Null(await shelf.CreateTravelAsync(b, plan.Id, plan.Version, new("海", null, true, day, day), [pick.Key], default));
        Assert.Empty(await db.StoryCollections.ToListAsync());
    }

    [Fact]
    public async Task TripDoesNotIncludeAnotherDayOrAPrivateCopyOrAcceptArbitraryPictures() {
        await using var h = SqliteHarness.Create();
        var db = h.Db;
        var (a, b) = await h.SeedCoupleAsync();
        var shelf = Shelf(db);
        var day = new DateOnly(2026, 4, 9);
        var start = TestDoubles.Clock().ToUtc(day.ToDateTime(TimeOnly.MinValue));
        var original = new Moment { Title = "春天", Slug = "spring", AuthorId = a, MomentDate = start };
        var next = new Moment { Title = "第二天", Slug = "next", AuthorId = b, MomentDate = start.AddDays(1) };
        var draft = new Moment { Title = "草稿", Slug = "draft", AuthorId = b, MomentDate = start, Status = MomentStatus.Draft };
        db.AddRange(original, next, draft);
        await db.SaveChangesAsync();
        Assert.Null(await shelf.CreateAsync(a, new("倒置", null, true, day, day.AddDays(-1)), default));
        Assert.Null(await shelf.CreateAsync(-1, new("无效", null, false, null, null), default));
        var id = (await shelf.CreateAsync(a, new("春游", null, true, day, day), default))!.Value;
        var key = Assert.Single((await shelf.ChoicesAsync(a, "diary", null, 1, day, day, default)).Items).Key;
        Assert.False(await shelf.AddAsync(a, id, 1, "diary", null, 1, false, [key, $"diary:{draft.Id}:"], default));
        Assert.False(await shelf.AddAsync(b, id, 1, "diary", null, 1, false, [$"diary:{next.Id}:"], default));
        Assert.False(await shelf.AddAsync(b, id, 1, "photo", null, 1, false, [$"photo:{original.Id}:/uploads/foreign.jpg"], default));
        Assert.Empty(await shelf.SelectedKeysAsync(a, id, default));
        Assert.True(await shelf.AddAsync(b, id, 1, "diary", null, 1, false, [key], default));
        Assert.False(await shelf.AddAsync(a, id, 1, "diary", null, 1, true, [$"diary:{next.Id}:"], default));
        Assert.Single((await shelf.ReadAsync(a, id, false, default)).Items);
        (await db.CoupleRelationships.SingleAsync()).IsActive = false;
        await db.SaveChangesAsync();
        Assert.Empty((await shelf.ReadAsync(b, id, true, default)).Items);
        Assert.Empty(await shelf.ByDiaryAsync(b, original.Id, default));
        Assert.False(await shelf.AddAsync(a, id, 2, "diary", null, 1, false, [key], default));
    }
}
