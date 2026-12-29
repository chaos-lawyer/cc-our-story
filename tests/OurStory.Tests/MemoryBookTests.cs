// Licensed under the MIT License.
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using OurStory.Core;
using OurStory.Core.Configuration;
using OurStory.Core.Entities;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Services.Moments;
using OurStory.Web.Infrastructure;
using OurStory.Web.Synology;
using Xunit;

namespace OurStory.Tests;

public sealed class MemoryBookTests : IDisposable {
    private readonly EphemeralDataProtectionProvider _keys = new();
    private readonly SynologyReadGate _gate = new();
    private readonly HttpClient _http = new(new NoRequests());
    private readonly SynologyOptions _options = new("https://nas.example/");
    private readonly ConfigurationStore _store = new(".");
    private readonly SiteClock _clock;

    private sealed class NoRequests : HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new InvalidOperationException("Browsing the album should not scan the NAS.");
    }

    public MemoryBookTests() {
        var config = new OurStoryConfiguration();
        config.Site.TimeZone = "Asia/Shanghai";
        _clock = new SiteClock(new ActiveConfiguration(_store, config));
    }

    public void Dispose() {
        _gate.Dispose();
        _http.Dispose();
    }

    private MemoryBook Book(OurStoryDbContext db) {
        var client = new SynologyPhotosClient(_http);
        var library = new SynologyLibrary(db, client, client, _keys, _options, _clock, _gate,
            new SynologyUploadReceipts(_store, _keys));
        return new MemoryBook(db, _clock, library, _options);
    }

    private static Moment Story(int author, string slug, DateTimeOffset time, bool draft = false) => new() {
        Title = slug, Slug = slug, AuthorId = author, MomentDate = time,
        Status = draft ? MomentStatus.Draft : MomentStatus.Published
    };

    [Theory]
    [InlineData(null, 64)]
    [InlineData("", 64)]
    [InlineData("0", 0)]
    [InlineData("19", 19)]
    [InlineData("800", 500)]
    public void CacheCapacityHonorsExplicitOverrides(string? setting, int expected) {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["OURSTORY_PHOTO_CACHE_MB"] = setting
        }).Build();
        Assert.Equal(expected, PrivatePhotoCache.Capacity(config));
    }

    [Fact]
    public async Task CalendarAndOnThisDayUseTheLocalDiaryDateAndExcludeBothDrafts() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var book = Book(h.Db);
        var edge = new DateTimeOffset(2024, 12, 31, 16, 0, 0, TimeSpan.Zero);
        h.Db.Moments.AddRange(Story(a, "before", edge.AddMinutes(-1)), Story(a, "first", edge),
            Story(b, "partner", edge.AddHours(3)), Story(a, "private", edge, true), Story(b, "draft", edge, true),
            Story(a, "today", edge.AddYears(1)), Story(a, "future", edge.AddYears(2)));
        await h.Db.SaveChangesAsync();
        Assert.Equal("before", Assert.Single(await book.EntriesAsync(b, 2024, 12, default)).Slug);
        var jan = await book.EntriesAsync(a, 2025, 1, default, groupPhotos: false);
        Assert.Equal(["partner", "first"], jan.Select(m => m.Slug).ToArray());
        Assert.Equal(["partner", "first"], (await book.OnThisDayAsync(b, new DateOnly(2026, 1, 1), default))
            .Select(m => m.Slug).ToArray());
        Assert.Empty(await book.EntriesAsync(12345, null, null, default));
        (await h.Db.CoupleRelationships.SingleAsync()).IsActive = false;
        await h.Db.SaveChangesAsync();
        Assert.Equal("first", Assert.Single(await book.EntriesAsync(a, 2025, 1, default)).Slug);
        Assert.Equal("partner", Assert.Single(await book.EntriesAsync(b, 2025, 1, default)).Slug);
    }

    [Fact]
    public async Task OnThisDayDoesNotMoveLeapDayToFebruary28() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        h.Db.Moments.Add(Story(a, "leap", new DateTimeOffset(2020, 2, 29, 4, 0, 0, TimeSpan.Zero)));
        await h.Db.SaveChangesAsync();
        var book = Book(h.Db);
        Assert.Empty(await book.OnThisDayAsync(b, new DateOnly(2023, 2, 28), default));
        Assert.Equal("leap", Assert.Single(await book.OnThisDayAsync(b, new DateOnly(2024, 2, 29), default)).Slug);
    }

    [Fact]
    public async Task AlbumLinksMultipleDiariesWithoutAcceptingForeignOrPendingReferences() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var time = DateTimeOffset.UtcNow;
        var one = Story(a, "one", time);
        var two = Story(b, "two", time.AddDays(2));
        var draft = Story(a, "unpublished", time, true);
        var binding = new SynologyBinding { UserId = a, Server = _options.Server!.AbsoluteUri, ProtectedSession = "session" };
        var original = new SynologyReference { Binding = binding, Moment = one };
        var temp = new SynologyReference { Binding = binding };
        var wrongOwner = new SynologyReference { Binding = binding, Moment = two };
        var hidden = new SynologyReference { Binding = binding, Moment = draft };
        const string shared = "/uploads/ourstory/shared.jpg";
        one.CoverUrl = shared;
        one.ContentHtml = $"""<img src="{shared}"><img src="https://outside.example/test.jpg"><img src="/uploads/../other"><img src="{SynologyPictures.Url(original.Id)}">""";
        two.ContentHtml = $"""<img src="{shared}"><img src="{SynologyPictures.Url(temp.Id)}">""";
        two.CoverUrl = SynologyPictures.Url(temp.Id);
        h.Db.SynologyReferences.AddRange(original, temp, wrongOwner, hidden);
        await h.Db.SaveChangesAsync();
        var book = Book(h.Db);
        var entries = await book.EntriesAsync(b, null, null, default);
        Assert.Equal(2, entries.Count);
        Assert.All(entries, entry => Assert.Equal(shared, entry.Thumbnail));
        var photos = MemoryBook.Album(entries);
        Assert.Equal(2, photos.Count);
        Assert.Equal(["two", "one"], photos.Single(p => p.Url == shared).Stories.Select(s => s.Slug).ToArray());
        Assert.Single(photos.Single(p => p.Url == SynologyPictures.Url(original.Id)).Stories);
        binding.ProtectedSession = "";
        await h.Db.SaveChangesAsync();
        Assert.Equal(shared, Assert.Single(MemoryBook.Album(await book.EntriesAsync(b, null, null, default))).Url);
    }

    [Fact]
    public async Task DiaryListAppliesAuthorAndLocalYearBeforePagingWithoutUncoveringDraftsOrLockedText() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var rollover = new DateTimeOffset(2024, 12, 31, 16, 0, 0, TimeSpan.Zero);
        var locked = Story(a, "secret", rollover);
        locked.Password = "password";
        locked.Summary = "private text";
        h.Db.Moments.AddRange(locked, Story(a, "old", rollover.AddSeconds(-1)), Story(a, "draft", rollover, true),
            Story(b, "partner", rollover));
        await h.Db.SaveChangesAsync();
        var service = new MomentService(h.Db, new SettingsStub(), TestDoubles.Markdown(),
            TestDoubles.NoPoints(), TestDoubles.Notifications(), TestDoubles.Atmosphere(), _clock);
        var guest = await service.GetPageAsync(1, MomentViewer.Anonymous, author: UserRole.Boy, year: 2025);
        var card = Assert.Single(guest.Items);
        Assert.Equal("secret", card.Slug);
        Assert.DoesNotContain("private text", card.Excerpt);
        Assert.True(card.IsLocked);
        var partner = new MomentViewer(true, new HashSet<int>(), b);
        Assert.Single((await service.GetPageAsync(1, partner, author: UserRole.Boy, year: 2025)).Items);
        var owner = new MomentViewer(true, new HashSet<int>(), a);
        Assert.Equal(2, (await service.GetPageAsync(1, owner, author: UserRole.Boy, year: 2025)).TotalCount);
    }

    [Fact]
    public async Task AnnualReviewHandlesLunarRepeatAndOneOffEvents() {
        await using var h = SqliteHarness.Create();
        var db = h.Db;
        db.Anniversaries.AddRange(
            new Anniversary { Title = "春节", AnniversaryDate = new(2024, 2, 10), CalendarType = AnniversaryCalendarType.Lunar },
            new Anniversary { Title = "闰日", AnniversaryDate = new(2024, 2, 29) },
            new Anniversary { Title = "启程", AnniversaryDate = new(2025, 8, 1), RepeatYearly = false },
            new Anniversary { Title = "以后", AnniversaryDate = new(2027, 2, 28) });
        await db.SaveChangesAsync();
        var book = Book(db);
        var days = await book.AnniversariesAsync(2025, default);
        Assert.Equal([new DateOnly(2025, 1, 29), new DateOnly(2025, 2, 28), new DateOnly(2025, 8, 1)],
            days.Select(e => e.Date).ToArray());
        Assert.Equal(2, (await book.AnniversariesAsync(2026, default)).Count);
        Assert.Empty(await book.AnniversariesAsync(2023, default));
    }
}
