// Licensed under the MIT License.
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using OurStory.Core;
using OurStory.Core.Configuration;
using OurStory.Core.Entities;
using OurStory.Data;
using OurStory.Web.Infrastructure;
using OurStory.Web.Infrastructure.Backups;
using Xunit;

namespace OurStory.Tests;

/// <summary>只在临时目录使用真实的 SQLite、迁移、在线备份和离线还原入口。</summary>
public sealed class SeasonalAssetBackupTests : IDisposable {
    private readonly string _root = Directory.CreateTempSubdirectory("ourstory-season-drill-").FullName;
    private readonly ConfigurationStore _store;
    private readonly ActiveConfiguration _configuration;
    private string Backups => Path.Combine(_root, "backups");
    private string Restore => Path.Combine(_root, "restored");
    private string Database => Path.Combine(_store.DataDirectory, _configuration.Site.DatabaseFileName);

    public SeasonalAssetBackupTests() {
        _store = new ConfigurationStore(Directory.CreateDirectory(Path.Combine(_root, "data")).FullName);
        _configuration = new ActiveConfiguration(_store, _store.Load(_ => null).Configuration);
    }

    private SiteBackups Service() => new(_store, _configuration, Backups, Path.Combine(_root, "wwwroot"),
        TimeProvider.System, NullLogger<SiteBackups>.Instance);

    private static SqliteConnection Open(string path, SqliteOpenMode mode = SqliteOpenMode.ReadWriteCreate) {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, Mode = mode }.ToString());
        connection.Open();
        return connection;
    }

    private static OurStoryDbContext Context(SqliteConnection db) =>
        new(new DbContextOptionsBuilder<OurStoryDbContext>().UseSqlite(db).Options);

    private async Task<SqliteConnection> RestoreAsync(BackupSummary snapshot) {
        await BackupCommands.VerifyAsync(Path.Combine(Backups, snapshot.Name), Restore);
        return Open(Path.Combine(Restore, _configuration.Site.DatabaseFileName), SqliteOpenMode.ReadOnly);
    }

    [Fact]
    public async Task UpgradePreservesOpenedAndScheduledLettersAndBacksUpOriginalSchema() {
        using var connection = Open(Database);
        await using var db = Context(connection);
        await db.Database.MigrateAsync("20261230081901_TravelReturnDate");
        var opened = Guid.NewGuid();
        var sealedReply = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO LoveNotes (Id, SenderId, RecipientId, Body, OpenOn, AutoSend, SentAt, Seen, ReplyLater, ReplyTo, Version)
            VALUES ({opened}, 1, 2, '原信', '2026-12-30', 0, 1798620000000, 1, 1, NULL, 4),
                   ({sealedReply}, 2, 1, '稍后寄出', '2027-01-02', 1, NULL, 0, 0, {opened}, 2);
            """);
        using var backups = Service();
        await backups.BeforeMigrationAsync();
        var snapshot = Assert.Single(backups.History());
        Assert.StartsWith("upgrade-", snapshot.Name, StringComparison.Ordinal);
        await db.Database.MigrateAsync();
        Assert.Contains("20261230225544_SeasonalAssets", await db.Database.GetAppliedMigrationsAsync());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        const string tables = """
            SELECT count(*) FROM sqlite_schema WHERE type='table'
            AND name IN ('skin_editions','skin_images','sticker_entries','sticker_assets')
            """;
        const string columns = """
            SELECT count(*) FROM pragma_table_info('LoveNotes')
            WHERE name IN ('StickerAssetId','StickerAlt') AND type='TEXT' AND "notnull"=0
            """;
        using var check = connection.CreateCommand();
        check.CommandText = tables;
        Assert.Equal(4L, check.ExecuteScalar());
        check.CommandText = columns;
        Assert.Equal(2L, check.ExecuteScalar());
        check.CommandText = "SELECT count(*) FROM pragma_index_info('IX_LoveNotes_StickerAssetId') WHERE name='StickerAssetId'";
        Assert.Equal(1L, check.ExecuteScalar());
        check.CommandText = "PRAGMA foreign_key_check";
        Assert.Null(check.ExecuteScalar());

        var original = await db.LoveNotes.AsNoTracking().OrderBy(n => n.OpenOn).ToListAsync();
        Assert.Equal(2, original.Count);
        Assert.All(original, note => { Assert.Null(note.StickerAssetId); Assert.Null(note.StickerAlt); });
        var sent = original[0];
        Assert.Equal((opened, 1, 2, "原信", 4), (sent.Id, sent.SenderId, sent.RecipientId, sent.Body, sent.Version));
        Assert.True(sent.Seen && sent.ReplyLater);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1798620000000), sent.SentAt);
        var pending = original[1];
        Assert.Equal((sealedReply, 2, 1, "稍后寄出", 2), (pending.Id, pending.SenderId, pending.RecipientId, pending.Body, pending.Version));
        Assert.True(pending.AutoSend && !pending.Seen);
        Assert.Null(pending.SentAt);
        Assert.Equal(opened, pending.ReplyTo);
        Assert.Equal(new DateOnly(2027, 1, 2), pending.OpenOn);

        using var restored = await RestoreAsync(snapshot);
        using var before = restored.CreateCommand();
        before.CommandText = tables;
        Assert.Equal(0L, before.ExecuteScalar());
        before.CommandText = columns;
        Assert.Equal(0L, before.ExecuteScalar());
        before.CommandText = "SELECT Body FROM LoveNotes WHERE SentAt IS NULL AND AutoSend=1";
        Assert.Equal("稍后寄出", before.ExecuteScalar());
        before.CommandText = "SELECT Body FROM LoveNotes WHERE Seen=1";
        Assert.Equal("原信", before.ExecuteScalar());
    }

    [Fact]
    public async Task OnlineBackupRestoresPrivateSkinAndHistoricalStickerBytesWithTheirPermissions() {
        using var connection = Open(Database);
        await using var db = Context(connection);
        await db.Database.MigrateAsync();
        using var setup = connection.CreateCommand();
        setup.CommandText = "PRAGMA journal_mode=WAL";
        Assert.Equal("wal", setup.ExecuteScalar());
        setup.CommandText = "PRAGMA wal_autocheckpoint=0";
        setup.ExecuteNonQuery();
        var pair = new CoupleRelationship { IsActive = true };
        var a = new User { UserName = "a", Role = UserRole.Boy, PasswordHash = "test", CoupleRelationship = pair };
        var b = new User { UserName = "b", Role = UserRole.Girl, PasswordHash = "test", CoupleRelationship = pair };
        db.AddRange(a, b);
        await db.SaveChangesAsync();

        // 二进制哨兵覆盖零字节和跨页读写。信引用的是旧版，面板已经换成另一张静态图。
        byte[] poster = [0, 1, 2, 255];
        byte[] replacement = [255, 0, 1, 128];
        byte[] animation = Enumerable.Range(0, 17003).Select(i => (byte)(i % 251)).ToArray();
        byte[] skin = [0, 170, 85, 255, 204];
        var old = new StickerAsset { Id = Guid.NewGuid(), RelationshipId = pair.Id, Digest = new('a', 64), Poster = poster, Animation = animation };
        var entry = new StickerEntry {
            Id = Guid.NewGuid(), RelationshipId = pair.Id, Label = "圆形", Variant = "boy", Alt = "实心圆", Published = true, Version = 2,
            Asset = new() { Id = Guid.NewGuid(), RelationshipId = pair.Id, Digest = new('b', 64), Poster = replacement }
        };
        var note = new LoveNote {
            Id = Guid.NewGuid(), SenderId = a.Id, RecipientId = b.Id, StickerAssetId = old.Id, StickerAlt = "空心圆",
            Seen = true, SentAt = DateTimeOffset.UtcNow, OpenOn = new(2026, 12, 31), Version = 1
        };
        var edition = new SkinEdition {
            OwnerId = a.Id, RelationshipId = pair.Id, Key = "square", Version = 1, Shared = false,
            Manifest = """{"format":"ccskin","schema":1,"key":"square","version":1,"name":"方形","light":{"accent":"#000000","wash":"#FFFFFF"},"dark":{"accent":"#FFFFFF","wash":"#000000"},"art":{"hero":"square.webp"}}""",
            Size = skin.Length, Digest = new('c', 64), Images = [new() { Name = "square.webp", WebP = skin }]
        };
        db.AddRange(note, old, entry, edition);
        await db.SaveChangesAsync();
        Assert.True(new FileInfo(Database + "-wal").Length > 0);

        using var backups = Service();
        await using (var transaction = await db.Database.BeginTransactionAsync()) {
            await db.Database.ExecuteSqlRawAsync("UPDATE sticker_assets SET Poster=X'00', Animation=NULL; UPDATE skin_images SET WebP=X'00'");
            await RunManualBackupAsync(backups);
            await transaction.RollbackAsync();
        }
        // 空站点启动时后台也可能补跑每日备份。只验证这次主动请求的快照。
        var snapshot = Assert.Single(backups.History(), item => item.Name.StartsWith("manual-", StringComparison.Ordinal));
        Assert.Equal(0, snapshot.UploadCount);
        using var copy = await RestoreAsync(snapshot);
        using var check = copy.CreateCommand();
        check.CommandText = "PRAGMA integrity_check";
        Assert.Equal("ok", check.ExecuteScalar());
        check.CommandText = "PRAGMA foreign_key_check";
        Assert.Null(check.ExecuteScalar());
        await using var restored = Context(copy);
        var saved = await restored.LoveNotes.SingleAsync();
        Assert.Equal(old.Id, saved.StickerAssetId);
        Assert.Equal("空心圆", saved.StickerAlt);
        var library = new StickerLibrary(restored, new ConfigurationBuilder().Build());
        Assert.Equal(poster, await library.ImageAsync(b.Id, "note", note.Id, false, default));
        Assert.Equal(animation, await library.ImageAsync(b.Id, "note", note.Id, true, default));
        Assert.Equal(replacement, await library.ImageAsync(a.Id, "pick", entry.Id, false, default));
        Assert.Null(await library.ImageAsync(b.Id, "pick", entry.Id, false, default));
        var skins = new SkinLibrary(restored, TestDoubles.Clock());
        Assert.Equal(edition.Manifest, (await restored.Set<SkinEdition>().SingleAsync()).Manifest);
        Assert.Equal(skin, await skins.Image(a.Id, edition.Id, "square.webp", default));
        Assert.Null(await skins.Image(b.Id, edition.Id, "square.webp", default));
    }

    private static async Task RunManualBackupAsync(SiteBackups backups) {
        var services = new ServiceCollection();
        services.AddSiteBackups(null);
        services.AddSingleton(backups);
        await using var provider = services.BuildServiceProvider();
        var worker = provider.GetRequiredService<IHostedService>();
        Assert.True(backups.RequestManual());
        await worker.StartAsync(default);
        try {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (backups.Busy) await Task.Delay(20, timeout.Token);
            Assert.Null(backups.Warning);
        } finally {
            await worker.StopAsync(default);
        }
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
