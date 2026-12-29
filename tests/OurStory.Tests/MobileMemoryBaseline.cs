// Licensed under the MIT License.
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using OurStory.Core;
using OurStory.Core.Configuration;
using OurStory.Core.Entities;
using OurStory.Data;
using OurStory.Services.Moments;
using OurStory.Web.Infrastructure;
using OurStory.Web.Synology;
using System.Diagnostics;
using System.Text.Json;
using Xunit;
using Xunit.Abstractions;

namespace OurStory.Tests;

// 只测站内 SQLite、解密和按来源去重。存储原图与浏览器网络性能由测试站单独测量。
public sealed class MobileMemoryBaseline(ITestOutputHelper output) {
    private const string Server = "http://127.0.0.1:19999/";

    [Fact]
    public async Task GroupingAndPagingMatchSyntheticReferences() {
        var load = Environment.GetEnvironmentVariable("CC_MOBILE_LOAD");
        int[] sizes = load switch { "all" => [0, 100, 1000], "0" => [0], "100" => [100], "1000" => [1000], _ => [8] };
        foreach (var size in sizes) {
            var site = Environment.GetEnvironmentVariable("CC_MOBILE_EMPTY_SITE");
            if (load is "100" or "1000" && !string.IsNullOrWhiteSpace(site)) {
                await OnEmptySiteAsync(size, site);
            } else {
                await using var harness = SqliteHarness.Create();
                _ = await harness.SeedCoupleAsync();
                await MeasureAsync(size, harness.Db, new EphemeralDataProtectionProvider());
            }
        }
    }

    private async Task OnEmptySiteAsync(int size, string site) {
        var directory = new DirectoryInfo(site);
        if (directory.Name != $"bench-{size}" || !directory.Exists || directory.LinkTarget != null) {
            throw new InvalidOperationException("只允许使用名为 bench-100 或 bench-1000 的临时测试目录。");
        }
        var file = new FileInfo(Path.Combine(site, "ourstory.db"));
        var keys = new DirectoryInfo(Path.Combine(site, "keys"));
        if (file.LinkTarget != null || !file.Exists || !keys.Exists || keys.LinkTarget != null) {
            throw new InvalidOperationException("请先启动独立空站。");
        }
        var connection = new SqliteConnectionStringBuilder { DataSource = file.FullName, Mode = SqliteOpenMode.ReadWrite };
        var options = new DbContextOptionsBuilder<OurStoryDbContext>().UseSqlite(connection.ToString());
        await using var db = new OurStoryDbContext(options.Options);
        var provider = DataProtectionProvider.Create(keys, builder => builder.SetApplicationName("CC.OurStory"));
        await MeasureAsync(size, db, provider);
    }

    private async Task MeasureAsync(int size, OurStoryDbContext seedDb, IDataProtectionProvider provider) {
        var perStory = size >= 1000 ? 10 : 8;
        var users = await seedDb.Users.OrderBy(u => u.Id).Select(u => u.Id).ToArrayAsync();
        if (users.Length != 2 || await seedDb.Moments.AnyAsync() || await seedDb.SynologyBindings.AnyAsync()
            || await seedDb.EditorDrafts.AnyAsync() || await seedDb.SynologyReferences.AnyAsync()) {
            throw new InvalidOperationException("此数据库已有内容或不是双账号空站，拒绝写入。");
        }
        var bindings = users.Select(u => new SynologyBinding { UserId = u, Server = Server, Account = "sample-" + u }).ToArray();
        IDataProtector Key(SynologyBinding binding, string purpose) =>
            provider.CreateProtector("OurStory.Synology.v1", binding.Server, binding.Id.ToString("N"), purpose);
        foreach (var binding in bindings) {
            binding.ProtectedSession = Key(binding, "session").Protect(JsonSerializer.Serialize(new SynologySession("test-only")));
        }
        var time = new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero);
        var expected = new Dictionary<(int Author, int Photo), List<string>>();
        for (var i = 0; i < size; i++) {
            var owner = bindings[i % 2];
            var story = new Moment {
                AuthorId = owner.UserId, Slug = "story-" + i, Title = "一起散步的日子 " + i,
                MomentDate = time.AddDays(-i), Status = MomentStatus.Published, IsTrip = i % 4 == 0,
                Summary = "今天走到湖边，恰好赶上夕阳。"
            };
            var urls = new List<string>();
            for (var j = 0; j < perStory; j++) {
                // 首图在同一绑定的多篇日记里复用。不同账号的同编号图保持独立。
                var id = j == 0 ? 1 : (i / 2 * perStory) + j + 1;
                var reference = new SynologyReference { Binding = owner, Moment = story, CreatedAt = time.AddMinutes(j) };
                reference.ProtectedPhoto = Key(owner, reference.Id.ToString("N")).Protect(
                    JsonSerializer.Serialize(new SynologyPhoto(id, "demo.jpg", "sample", ThumbnailId: id)));
                if (i < 4 && j == 1) {
                    reference.ProtectedLocation = provider.CreateProtector("OurStory.Map.v1", reference.Id.ToString("N"))
                        .Protect(JsonSerializer.Serialize(new { Latitude = 10.0 + i, Longitude = 30.0 + i }));
                }
                seedDb.SynologyReferences.Add(reference);
                if (!expected.TryGetValue((owner.UserId, id), out var related)) {
                    expected[(owner.UserId, id)] = related = [];
                }
                related.Add(story.Slug);
                urls.Add(SynologyPictures.Url(reference.Id));
            }
            story.CoverUrl = urls[0];
            story.Content = "虚构数据，仅供测试。\n\n" + string.Join("\n\n", urls.Select(url => $"![散步]({url})"));
            story.ContentHtml = TestDoubles.Markdown().ToHtml(story.Content);
        }
        await seedDb.SaveChangesAsync();
        seedDb.ChangeTracker.Clear();
        var queries = 0;
        var options = new DbContextOptionsBuilder<OurStoryDbContext>()
            .UseSqlite(seedDb.Database.GetDbConnection())
            .LogTo(_ => queries++, [RelationalEventId.CommandExecuted]);
        await using var db = new OurStoryDbContext(options.Options);
        var config = new ConfigurationStore(".");
        var settings = new SynologyOptions(Server);
        var clock = TestDoubles.Clock();
        using var gate = new SynologyReadGate();
        using var http = new HttpClient(new NoNas());
        var client = new SynologyPhotosClient(http);
        var library = new SynologyLibrary(db, client, client, provider, settings, clock, gate, new SynologyUploadReceipts(config, provider));
        var book = new MemoryBook(db, clock, library, settings);
        var expectedOrder = expected.Values.Select(list => string.Join(",", list)).ToArray();
        using var process = Process.GetCurrentProcess();
        // 部分系统不提供 PeakWorkingSet64，同时记录 10ms 采样峰值，避免将不支持的 0 当成真实读数。
        var sampleLock = new System.Threading.Lock();
        long sampled = process.WorkingSet64;
        void CollectPeak(object? _) {
            lock (sampleLock) {
                process.Refresh();
                sampled = Math.Max(sampled, process.WorkingSet64);
            }
        }
        await using var sampler = new Timer(CollectPeak, null, 0, 10);
        for (var run = 0; run < (size == 8 ? 1 : 3); run++) {
            queries = 0;
            var allocated = GC.GetTotalAllocatedBytes(true);
            var stopwatch = Stopwatch.StartNew();
            var entries = await book.EntriesAsync(users[0], null, null, default);
            var photos = MemoryBook.Album(entries);
            stopwatch.Stop();
            var bytes = GC.GetTotalAllocatedBytes(true) - allocated;
            CollectPeak(null);
            long peak;
            lock (sampleLock) peak = Math.Max(sampled, process.PeakWorkingSet64);
            output.WriteLine($"stories={size} refs={size * perStory} unique={photos.Count} run={run + 1} " +
                $"sql={queries} elapsed_ms={stopwatch.Elapsed.TotalMilliseconds:F1} allocated_mib={bytes / 1048576.0:F1} " +
                $"process_peak_mib={peak / 1048576.0:F1}");
            Assert.Equal(size, entries.Count);
            Assert.Equal(expected.Count, photos.Count);
            Assert.Equal(expectedOrder, photos.Chunk(36).SelectMany(group => group)
                .Select(photo => string.Join(",", photo.Stories.Select(story => story.Slug))).ToArray());
        }
    }

    private sealed class NoNas : HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("回忆页不能扫描真实图库。");
    }
}
