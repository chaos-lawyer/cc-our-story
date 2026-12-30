// Licensed under the MIT License.
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Configuration;
using OurStory.Core.Entities;
using OurStory.Data;
using OurStory.Services.Moments;
using OurStory.Web.Infrastructure;
using OurStory.Web.Pages.Memories;
using OurStory.Web.Synology;
using System.Security.Claims;
using Xunit;

namespace OurStory.Tests;

public sealed class KeepsakeTests : IDisposable {
    private readonly SynologyReadGate _gate = new();
    private readonly HttpClient _client = new();
    private readonly SynologyOptions _options = new("https://nas.example/");
    private readonly ConfigurationStore _store = new(".");
    private readonly EphemeralDataProtectionProvider _keys = new();

    public void Dispose() {
        _gate.Dispose();
        _client.Dispose();
    }

    private sealed class LocalTempData : ITempDataProvider {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }

    private IndexModel Page(OurStoryDbContext db, int userId) {
        var clock = TestDoubles.Clock();
        var client = new SynologyPhotosClient(_client);
        var library = new SynologyLibrary(db, client, client, _keys, _options, clock, _gate, new SynologyUploadReceipts(_store, _keys));
        var book = new MemoryBook(db, clock, library, _options);
        var locations = new MemoryLocations(db, clock, book, library, _options, _keys);
        var context = new DefaultHttpContext {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "test"))
        };
        return new IndexModel(book, locations, clock, new SettingsStub(), library, _options, db) {
            PageContext = new PageContext { HttpContext = context },
            TempData = new TempDataDictionary(context, new LocalTempData())
        };
    }

    [Fact]
    public async Task AnnotationsRespectOwnerOfTheNoteAndYearPhotoMustBelongToTheWriter() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        const string url = "/uploads/personal.jpg";
        var story = new Moment {
            AuthorId = a, Title = "试婚纱", Slug = "wedding", CoverUrl = url,
            MomentDate = new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero)
        };
        h.Db.Moments.Add(story);
        await h.Db.SaveChangesAsync();
        var writer = Page(h.Db, a);
        var partner = Page(h.Db, b);
        await writer.OnPostSignatureAsync("year", 2025, "错误年份", url, default);
        await partner.OnPostSignatureAsync("year", 2026, "对方的照片", url, default);
        await writer.OnPostSignatureAsync("year", 2026, "站外地址", "https://example.net/1.png", default);
        Assert.Empty(h.Db.YearMemories);
        await writer.OnPostSignatureAsync("year", 2026, "我的照片", url, default);
        await partner.OnPostSignatureAsync("year", 2026, "我只写文字", null, default);
        Assert.Equal(2, await h.Db.YearMemories.CountAsync());
        await writer.OnPostCaptionAsync("album", null, 1, 1, url, "我记得", default);
        await partner.OnPostCaptionAsync("album", null, 1, 1, url, "我也记得", default);
        await writer.OnPostCaptionAsync("album", null, 1, 1, url, null, default);
        Assert.Equal(b, Assert.Single(h.Db.PhotoCaptions).AuthorId);
        Assert.IsType<PageResult>(await partner.OnGetAsync("year", 2026, default));
        Assert.Equal(url, partner.Front.Signatures.Single(s => !s.Mine).Photo);
        Assert.Empty(partner.Front.Choices);
        story.Status = MomentStatus.Draft;
        await h.Db.SaveChangesAsync();
        await partner.OnPostCaptionAsync("album", null, 1, 1, url, "已失效的提交", default);
        Assert.Equal("我也记得", Assert.Single(h.Db.PhotoCaptions).Caption);
        await partner.OnGetAsync("year", 2026, default);
        Assert.All(partner.Front.Signatures, s => Assert.Null(s.Photo));
        await partner.OnGetAsync("album", 2026, default);
        Assert.Empty(partner.Notes);
        (await h.Db.CoupleRelationships.SingleAsync()).IsActive = false;
        await h.Db.SaveChangesAsync();
        await partner.OnGetAsync("year", 2026, default);
        Assert.True(Assert.Single(partner.Front.Signatures).Mine);
    }

    [Fact]
    public async Task AlbumGroupsRepeatedPhotosAcrossAllDatesOrWithinEachMonth() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        const string url = "/uploads/trip.jpg";
        foreach (var day in new[] { 1, 2, 33 }) {
            h.Db.Moments.Add(new Moment {
                AuthorId = a, Title = "回看旅行", Slug = "journey-" + day, CoverUrl = url,
                MomentDate = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddDays(day)
            });
        }
        await h.Db.SaveChangesAsync();
        var page = Page(h.Db, b);
        Assert.IsType<PageResult>(await page.OnGetAsync(null, 2026, default));
        Assert.Equal(3, Assert.Single(page.Photos).Stories.Count);
        Assert.Equal("/memories/timeline?year=2026", page.AlbumUrl(true));
        Assert.IsType<PageResult>(await page.OnGetAsync("timeline", 2026, default));
        Assert.Equal("album", page.ActiveTab.Key);
        Assert.Equal("/memories?year=2026", page.AlbumUrl(false));
        Assert.Collection(page.Photos,
            feb => Assert.Single(feb.Stories),
            jan => Assert.Equal(2, jan.Stories.Count));
        var saved = await page.OnPostCaptionAsync("timeline", 2026, 1, 2, url, "一起去过这里", default);
        Assert.Equal("/memories/timeline?p=1&year=2026#photo-2", Assert.IsType<RedirectResult>(saved).Url);
        await page.OnGetAsync("album", 2026, default);
        Assert.Equal("一起去过这里", Assert.Single(page.Notes[url]).Text);
    }

    [Fact]
    public async Task PausingNasHidesYearPhotoAndCaptionAndBlocksStaleWrites() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var binding = new SynologyBinding { UserId = a, Server = _options.Server!.AbsoluteUri, ProtectedSession = "local-fake" };
        var story = new Moment {
            AuthorId = a, Title = "同一张照片", Slug = "one",
            MomentDate = new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero)
        };
        var image = new SynologyReference { Binding = binding, Moment = story };
        var pending = new SynologyReference { Binding = binding };
        h.Db.SynologyReferences.AddRange(image, pending);
        await h.Db.SaveChangesAsync();
        var writer = Page(h.Db, a);
        var partner = Page(h.Db, b);
        var url = SynologyPictures.Url(image.Id);
        await writer.OnPostSignatureAsync("year", 2026, "不能选择临时照片", SynologyPictures.Url(pending.Id), default);
        Assert.Empty(h.Db.YearMemories);
        await writer.OnPostSignatureAsync("year", 2026, "那一天", url, default);
        await partner.OnPostCaptionAsync("timeline", 2026, 1, 1, url, "我最喜欢的一张", default);
        await partner.OnGetAsync("album", 2026, default);
        Assert.Equal("我最喜欢的一张", Assert.Single(partner.Notes[url]).Text);
        binding.ProtectedSession = "";
        await h.Db.SaveChangesAsync();
        await partner.OnGetAsync("album", 2026, default);
        Assert.Empty(partner.Notes);
        Assert.Single(partner.Entries);
        Assert.Empty(partner.Photos);
        await partner.OnGetAsync("year", 2026, default);
        Assert.Null(partner.Front.Signatures.Single(s => !s.Mine).Photo);
        await writer.OnPostSignatureAsync("year", 2026, "已停用", url, default);
        Assert.Equal("那一天", Assert.Single(h.Db.YearMemories).Words);
    }
}
