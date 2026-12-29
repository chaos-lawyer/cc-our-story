// Licensed under the MIT License.
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Configuration;
using OurStory.Core.Entities;
using OurStory.Data;
using OurStory.Services.Moments;
using OurStory.Web.Infrastructure;
using OurStory.Web.Pages.Memories;
using OurStory.Web.Synology;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Xunit;

namespace OurStory.Tests;

/// <summary>真实 SQLite、日记发布服务、群晖引用和数据保护，只有 DSM 是模拟的。</summary>
public sealed class MemoryLocationsTests : IDisposable {
    private readonly Nas _nas = new();
    private readonly EphemeralDataProtectionProvider _keys = new();
    private readonly SynologyReadGate _gate = new();
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("ourstory-map-");
    private readonly HttpClient _http;
    private readonly SynologyOptions _options = new("https://nas.example/");

    public MemoryLocationsTests() => _http = new HttpClient(_nas) { BaseAddress = _options.Server };

    public void Dispose() {
        _gate.Dispose();
        _http.Dispose();
        _directory.Delete(recursive: true);
    }

    private (MemoryLocations Map, MemoryBook Book, SynologyLibrary Library) Services(OurStoryDbContext db,
        bool enabled = true) {
        var options = enabled ? _options : new SynologyOptions(null);
        var client = new SynologyPhotosClient(_http);
        var clock = TestDoubles.Clock();
        var library = new SynologyLibrary(db, client, client, _keys, options, clock, _gate,
            new SynologyUploadReceipts(new ConfigurationStore(_directory.FullName), _keys));
        var book = new MemoryBook(db, clock, library, options);
        return (new MemoryLocations(db, clock, book, library, options, _keys), book, library);
    }

    private static MomentService Moments(OurStoryDbContext db) => new(db, new SettingsStub(), TestDoubles.Markdown(),
        TestDoubles.NoPoints(), TestDoubles.Notifications(), TestDoubles.Atmosphere(), TestDoubles.Clock());

    private async Task<(int Owner, int Partner, MapChoice Choice, MomentEditModel Entry)> SeedAsync(SqliteHarness h) {
        var (owner, partner) = await h.SeedCoupleAsync();
        var (map, _, library) = Services(h.Db);
        await library.ConnectAsync(owner, "author", "fixture", null, default);
        var photos = await library.PhotosAsync(owner, null, 0, default);
        var urls = await library.SelectAsync(owner, photos.Items.Select(p => p.Token).ToArray(), default);
        var entry = new MomentEditModel {
            Title = "登山", Location = "山顶", MomentDate = new DateTime(2024, 5, 16), EditorId = owner,
            CoverUrl = urls[0], Content = $"![远山]({urls[0]})\n\n![落日]({urls[1]})"
        };
        await Moments(h.Db).CreateAsync(entry, owner);
        h.Db.ChangeTracker.Clear();
        var choice = Assert.Single(await map.ChoicesAsync(owner, default));
        Assert.True(choice.CanImport);
        Assert.Equal(2, choice.Total);
        Assert.Equal(0, choice.Imported);
        Assert.Equal(0, _nas.Reads);
        return (owner, partner, choice, entry);
    }

    [Fact]
    public async Task OnlyAuthorWithCurrentVersionAndConsentCanImportApproximateEncryptedPlaces() {
        await using var h = SqliteHarness.Create();
        var (owner, partner, entry, _) = await SeedAsync(h);
        var (map, book, _) = Services(h.Db);
        var page = new ManageModel(map) {
            PageContext = new PageContext {
                HttpContext = new DefaultHttpContext {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, owner.ToString())], "test"))
                }
            }
        };
        Assert.IsType<BadRequestResult>(await page.OnPostImportAsync(entry.Id, entry.Version, false, default));
        Assert.Empty(await map.ChoicesAsync(partner, default));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => map.ImportAsync(partner, entry.Id, entry.Version, default));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => map.ImportAsync(owner, entry.Id, entry.Version - 1, default));
        Assert.Equal(0, _nas.Reads);
        Assert.Equal(2, await map.ImportAsync(owner, entry.Id, entry.Version, default));
        foreach (var user in new[] { owner, partner }) {
            var place = Assert.Single(await map.PlacesAsync(user, 2024, default));
            Assert.Equal(2, place.PhotoCount);
            Assert.Equal(entry.Id, place.MomentId);
            Assert.Equal(new DateOnly(2024, 5, 16), place.Date);
            Assert.Equal(-23.45, place.Latitude);
            Assert.Equal(112.88, place.Longitude);
            Assert.Equal("山顶", place.Label);
            Assert.Empty(await map.PlacesAsync(user, 2023, default));
        }
        var references = await book.Pictures(partner).ToListAsync();
        Assert.Equal(2, references.Count);
        Assert.NotEqual(references[0].ProtectedLocation, references[1].ProtectedLocation);
        foreach (var reference in references) {
            var ciphertext = Assert.IsType<string>(reference.ProtectedLocation);
            Assert.DoesNotContain("23.45", ciphertext);
            var json = _keys.CreateProtector("OurStory.Map.v1", reference.Id.ToString("N")).Unprotect(ciphertext);
            var point = JsonSerializer.Deserialize<JsonElement>(json);
            Assert.Equal(-23.45, point.GetProperty("Latitude").GetDouble());
            Assert.Equal(112.88, point.GetProperty("Longitude").GetDouble());
        }
        Assert.Empty(await book.Pictures(0).ToListAsync());
        Assert.Empty(await map.PlacesAsync(0, null, default));
        var relationship = await h.Db.CoupleRelationships.SingleAsync();
        relationship.IsActive = false;
        await h.Db.SaveChangesAsync();
        Assert.Empty(await book.Pictures(partner).ToListAsync());
        Assert.Empty(await map.PlacesAsync(partner, null, default));
        Assert.Single(await map.PlacesAsync(owner, null, default));
        Assert.Equal(2, _nas.Reads);
    }

    [Fact]
    public async Task PicturesRejectPendingForeignAndDisabledOwnerReferencesAndUnreadablePlaces() {
        await using var h = SqliteHarness.Create();
        var (owner, partner, entry, _) = await SeedAsync(h);
        var (map, book, library) = Services(h.Db);
        await map.ImportAsync(owner, entry.Id, entry.Version, default);
        var attached = await h.Db.SynologyReferences.ToListAsync();
        // 即使两个点的明文相同，移到其他引用也不能通过解密。
        attached[0].ProtectedLocation = attached[1].ProtectedLocation;
        attached[1].ProtectedLocation = "broken";
        await h.Db.SaveChangesAsync();
        Assert.Empty(await map.PlacesAsync(partner, null, default));

        var pending = await library.PhotosAsync(owner, null, 0, default);
        await library.SelectAsync(owner, [pending.Items[0].Token], default);
        var foreign = new SynologyBinding {
            UserId = partner, Server = _options.Server!.AbsoluteUri, ProtectedSession = "other"
        };
        h.Db.SynologyReferences.Add(new SynologyReference { Binding = foreign, MomentId = entry.Id });
        await h.Db.SaveChangesAsync();
        Assert.Equal(4, await h.Db.SynologyReferences.CountAsync());
        Assert.Equal(2, await book.Pictures(owner).CountAsync());
        Assert.Equal(2, await book.Pictures(partner).CountAsync());
        Assert.Empty(await Services(h.Db, enabled: false).Book.Pictures(partner).ToListAsync());

        (await h.Db.Users.SingleAsync(u => u.Id == owner)).IsActive = false;
        await h.Db.SaveChangesAsync();
        Assert.Empty(await book.Pictures(owner).ToListAsync());
        Assert.Empty(await book.Pictures(partner).ToListAsync());
        Assert.Equal(2, _nas.Reads);
    }

    [Fact]
    public async Task OwnerCanRevokeWithoutRemovingPhotosThenExplicitlyImportAgain() {
        await using var h = SqliteHarness.Create();
        var (owner, partner, entry, _) = await SeedAsync(h);
        var (map, book, _) = Services(h.Db);
        Assert.Equal(2, await map.ImportAsync(owner, entry.Id, entry.Version, default));
        Assert.Equal(0, await map.RevokeAsync(partner, entry.Id, default));
        Assert.Equal(2, await map.RevokeAsync(owner, entry.Id, default));
        Assert.Equal(0, await map.RevokeAsync(owner, entry.Id, default));
        Assert.False(await h.Db.SynologyReferences.AnyAsync(r => r.ProtectedLocation != null));
        Assert.Equal(2, await book.Pictures(partner).CountAsync());
        Assert.Empty(await map.PlacesAsync(owner, null, default));
        Assert.Empty(await map.PlacesAsync(partner, null, default));
        Assert.Equal(2, _nas.Reads);

        Assert.Equal(2, await map.ImportAsync(owner, entry.Id, entry.Version, default));
        Assert.Single(await map.PlacesAsync(partner, null, default));
        _nas.NoGps = true;
        Assert.Equal(0, await map.ImportAsync(owner, entry.Id, entry.Version, default));
        Assert.Empty(await map.PlacesAsync(partner, null, default));
    }

    [Fact]
    public async Task DisabledBindingHidesLocationsAndReconnectingCannotUndoRevocation() {
        await using var h = SqliteHarness.Create();
        var (owner, partner, entry, _) = await SeedAsync(h);
        var (map, book, library) = Services(h.Db);
        await map.ImportAsync(owner, entry.Id, entry.Version, default);
        await library.UnbindAsync(owner, default);
        Assert.Empty(await book.Pictures(owner).ToListAsync());
        Assert.Empty(await map.PlacesAsync(partner, null, default));
        Assert.False(Assert.Single(await map.ChoicesAsync(owner, default)).CanImport);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => map.ImportAsync(owner, entry.Id, entry.Version, default));
        var disabled = Services(h.Db, enabled: false).Map;
        Assert.Equal(2, Assert.Single(await disabled.ChoicesAsync(owner, default)).Imported);
        Assert.Equal(2, await disabled.RevokeAsync(owner, entry.Id, default));
        await library.ConnectAsync(owner, "author", "fixture", null, default);
        Assert.Equal(2, await book.Pictures(partner).CountAsync());
        Assert.Empty(await map.PlacesAsync(partner, null, default));
        Assert.Equal(0, Assert.Single(await map.ChoicesAsync(owner, default)).Imported);
        Assert.Equal(2, _nas.Reads);
    }

    [Fact]
    public async Task MovingBackToDraftPermanentlyClearsMapConsentOnEveryPhoto() {
        await using var h = SqliteHarness.Create();
        var (owner, partner, entry, edit) = await SeedAsync(h);
        var (map, book, _) = Services(h.Db);
        await map.ImportAsync(owner, entry.Id, entry.Version, default);
        var moments = Moments(h.Db);
        edit.Status = MomentStatus.Draft;
        Assert.True(await moments.UpdateAsync(entry.Id, edit));
        Assert.Empty(await map.ChoicesAsync(owner, default));
        Assert.Empty(await book.Pictures(partner).ToListAsync());
        Assert.Empty(await book.Pictures(owner).ToListAsync());
        Assert.Empty(await map.PlacesAsync(partner, null, default));
        Assert.False(await h.Db.SynologyReferences.AnyAsync(r => r.ProtectedLocation != null));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => map.ImportAsync(owner, entry.Id, entry.Version, default));

        edit.Status = MomentStatus.Published;
        Assert.True(await moments.UpdateAsync(entry.Id, edit));
        Assert.Equal(2, await book.Pictures(partner).CountAsync());
        Assert.Empty(await map.PlacesAsync(owner, null, default));
        Assert.Empty(await map.PlacesAsync(partner, null, default));
        Assert.Equal(0, Assert.Single(await map.ChoicesAsync(owner, default)).Imported);
        Assert.Equal(2, _nas.Reads);
    }

    [Fact]
    public async Task RevocationDuringAReplacementImportCannotBeUndoneByThePendingRequest() {
        await using var h = SqliteHarness.Create();
        var (owner, partner, entry, _) = await SeedAsync(h);
        var map = Services(h.Db).Map;
        await map.ImportAsync(owner, entry.Id, entry.Version, default);
        h.Db.ChangeTracker.Clear();
        await using var other = h.CreateContext();
        _nas.OnRead = async () => {
            _nas.OnRead = null;
            Assert.Equal(2, await Services(other).Map.RevokeAsync(owner, entry.Id, default));
        };
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => map.ImportAsync(owner, entry.Id, entry.Version, default));
        Assert.Empty(await map.PlacesAsync(partner, null, default));
        Assert.False(await h.Db.SynologyReferences.AnyAsync(r => r.ProtectedLocation != null));
    }

    private sealed class Nas : HttpMessageHandler {
        public int Reads { get; private set; }
        public bool NoGps { get; set; }
        public Func<Task>? OnRead { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) {
            var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(ct));
            object data;
            if (form["method"] == "get" && form["api"] == "SYNO.Foto.Browse.Item") {
                Reads++;
                if (OnRead != null) await OnRead();
                var id = Assert.Single(JsonSerializer.Deserialize<int[]>(form["id"].ToString())!);
                var gps = NoGps ? null : new { latitude = -23.447891, longitude = 112.879811 };
                data = new { list = new[] { new { id, owner_user_id = 42, additional = new { gps } } } };
            } else {
                data = (form["api"].ToString(), form["method"].ToString()) switch {
                    ("SYNO.API.Auth", "login") => new { sid = "secret" },
                    ("SYNO.API.Auth", "logout") => new { },
                    ("SYNO.Foto.UserInfo", "me") => new { id = 42 },
                    ("SYNO.Foto.Browse.Item", "list") => new { list = new[] { new { id = 101 }, new { id = 102 } } },
                    _ => throw new InvalidOperationException("意外的群晖请求")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { success = true, data })) };
        }
    }
}
