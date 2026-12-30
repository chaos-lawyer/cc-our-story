// Licensed under the MIT License.
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Configuration;
using OurStory.Core.Entities;
using OurStory.Data;
using OurStory.Services.Moments;
using OurStory.Services.Storage;
using OurStory.Web.Infrastructure;
using OurStory.Web.Infrastructure.Games;
using OurStory.Web.Synology;
using System.Text.Json;
using Xunit;

namespace OurStory.Tests;

public sealed class GamePhotosTests : IDisposable {
    private readonly SynologyReadGate _gate = new();
    private readonly EphemeralDataProtectionProvider _keys = new();
    private readonly SynologyOptions _options = new("https://nas.example/");
    private readonly HttpClient _http = new(new NoRequests());

    private sealed class NoRequests : HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new InvalidOperationException("Game state must not contact the NAS.");
    }

    public void Dispose() {
        _gate.Dispose();
        _http.Dispose();
    }

    private GamePhotos Photos(OurStoryDbContext db) {
        var store = new ConfigurationStore(".");
        var clock = TestDoubles.Clock();
        var client = new SynologyPhotosClient(_http);
        var library = new SynologyLibrary(db, client, client, _keys, _options, clock, _gate, new SynologyUploadReceipts(store, _keys));
        var media = new MediaUrls(new StoragePaths("/data/uploads", "/data/thumbs", "/uploads"),
            new ActiveConfiguration(store, new OurStoryConfiguration()));
        return new(new MemoryBook(db, clock, library, _options), media);
    }

    [Fact]
    public async Task OnlyCurrentPublishedImagesAppearAndWithdrawnCardsKeepTheirSlotEmpty() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var photos = Photos(h.Db);
        Assert.Empty(await photos.PickAsync(a, default));
        var local = new Moment {
            AuthorId = a, Slug = "coffee", Title = "下午茶", CoverUrl = "/uploads/coffee.jpg",
            ContentHtml = """<img src="/uploads/coffee.jpg"><img src="https://outside.example/a.jpg"><img src="/uploads/../secret">"""
        };
        var second = new Moment { AuthorId = b, Slug = "sea", Title = "海边", CoverUrl = "https://outside.example/b.jpg",
            ContentHtml = """<img src="/uploads/sea.jpg">""" };
        h.Db.AddRange(local, second, new Moment {
            AuthorId = b, Slug = "private", CoverUrl = "/uploads/private.jpg", Status = MomentStatus.Draft
        });
        await h.Db.SaveChangesAsync();
        var cards = (await photos.PickAsync(a, default)).OrderBy(c => c.MomentId == local.Id ? 0 : 1).ToArray();
        Assert.Equal(2, cards.Length);
        var resolved = await photos.ResolveAsync(b, cards, default);
        Assert.Equal(new GamePhoto("/media/cover/coffee.jpg", "/moments/coffee", "下午茶"), resolved[0]);
        Assert.Equal(new GamePhoto("/media/cover/sea.jpg", "/moments/sea", "海边"), resolved[1]);
        Assert.Empty(await photos.ResolveAsync(9999, cards, default));
        local.Status = MomentStatus.Draft;
        await h.Db.SaveChangesAsync();
        Assert.Equal(1, Assert.Single(await photos.ResolveAsync(b, cards, default)).Key);
        second.ContentHtml = """<img src="/uploads/replacement.jpg">""";
        await h.Db.SaveChangesAsync();
        Assert.Empty(await photos.ResolveAsync(b, cards, default));
    }

    [Fact]
    public async Task PickLimitsTheBoardToSixDifferentFaces() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        for (int i = 0; i < 18; i++) {
            h.Db.Add(new Moment { AuthorId = a, Slug = $"day-{i}", CoverUrl = $"/uploads/{i % 9}.jpg" });
        }
        await h.Db.SaveChangesAsync();
        var photos = Photos(h.Db);
        var cards = await photos.PickAsync(a, default);
        Assert.Equal(6, cards.Length);
        var resolved = await photos.ResolveAsync(b, cards, default);
        Assert.Equal(6, resolved.Values.Select(p => p.Url).Distinct().Count());
        (await h.Db.CoupleRelationships.SingleAsync()).IsActive = false;
        await h.Db.SaveChangesAsync();
        Assert.Empty(await photos.ResolveAsync(b, cards, default));
    }

    [Fact]
    public async Task RepeatedSynologyImageHasOneFaceAndDisappearsWhenBindingIsPaused() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var binding = new SynologyBinding { UserId = a, ProtectedSession = "session", Server = _options.Server!.AbsoluteUri };
        foreach (var slug in new[] { "first", "second" }) {
            var reference = new SynologyReference { Binding = binding };
            reference.Moment = new Moment { AuthorId = a, Slug = slug, CoverUrl = SynologyPictures.Url(reference.Id) };
            reference.ProtectedPhoto = _keys.CreateProtector("OurStory.Synology.v1", binding.Server,
                binding.Id.ToString("N"), reference.Id.ToString("N")).Protect(JsonSerializer.Serialize(new SynologyPhoto(18, "sea.jpg", "sample")));
            h.Db.Add(reference);
        }
        await h.Db.SaveChangesAsync();
        var photos = Photos(h.Db);
        var cards = await photos.PickAsync(b, default);
        Assert.Single(cards);
        var image = Assert.Single(await photos.ResolveAsync(a, cards, default)).Value;
        Assert.StartsWith(SynologyPictures.Prefix, image.Url);
        Assert.EndsWith("/cover", image.Url);
        binding.ProtectedSession = "";
        await h.Db.SaveChangesAsync();
        Assert.Empty(await photos.PickAsync(a, default));
        Assert.Empty(await photos.ResolveAsync(b, cards, default));
    }
}
