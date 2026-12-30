// Licensed under the MIT License.
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using OurStory.Core.Configuration;
using OurStory.Data;
using OurStory.Web.Infrastructure.Backups;
using Xunit;

namespace OurStory.Tests;

public sealed class BackupTests : IDisposable {
    private readonly string _base = Directory.CreateTempSubdirectory("ourstory-backup-tests-").FullName;
    private readonly ConfigurationStore _store;
    private readonly ActiveConfiguration _configuration;
    private readonly Clock _clock = new();
    private string Root => Path.Combine(_base, "backups");
    private string Data => _store.DataDirectory;
    private string Db => Path.Combine(Data, _configuration.Site.DatabaseFileName);
    private string Web => Path.Combine(_base, "wwwroot");
    private string Restore => Path.Combine(_base, "drill");

    public BackupTests() {
        _store = new ConfigurationStore(Path.Combine(_base, "data"), Path.Combine(_base, "config", "custom.json"));
        Directory.CreateDirectory(Data);
        _configuration = new ActiveConfiguration(_store, _store.Load().Configuration);
    }

    private sealed class Clock : TimeProvider {
        public DateTimeOffset Now { get; set; } = new(2026, 6, 10, 4, 30, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private SiteBackups Create(string? directory = null) => new(_store, _configuration, directory ?? Root, Web,
        _clock, NullLogger<SiteBackups>.Instance);

    private static SqliteConnection Open(string path) {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    private void Add(string relative, string text) {
        var path = Path.Combine(Data, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static async Task RunWorkerAsync(SiteBackups backups, int expected, DateTimeOffset? latest = null) {
        var services = new ServiceCollection();
        services.AddSiteBackups(null);
        services.AddSingleton(backups);
        await using var provider = services.BuildServiceProvider();
        var worker = provider.GetRequiredService<IHostedService>();
        await worker.StartAsync(default);
        try {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (backups.Busy || backups.History().Count < expected
                || (latest.HasValue && backups.History()[0].CreatedAt != latest.Value)) {
                await Task.Delay(20, timeout.Token);
            }
        } finally {
            await worker.StopAsync(default);
        }
    }

    [Fact]
    public async Task UpgradeSnapshotCapturesPreviousSchemaAndCommittedWalBeforeMigration() {
        using var service = Create();
        await service.BeforeMigrationAsync();
        Assert.False(File.Exists(Db));
        Assert.Empty(service.History());

        using var connection = Open(Db);
        var options = new DbContextOptionsBuilder<OurStoryDbContext>().UseSqlite(connection).Options;
        await using var db = new OurStoryDbContext(options);
        await db.Database.MigrateAsync("20260902090000_AddCycleNotificationSetting");
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; CREATE TABLE test (value TEXT); INSERT INTO test VALUES ('committed')";
        command.ExecuteNonQuery();
        Assert.True(new FileInfo(Db + "-wal").Length > 0);
        command.CommandText = "BEGIN IMMEDIATE; INSERT INTO test VALUES ('uncommitted')";
        command.ExecuteNonQuery();
        await service.BeforeMigrationAsync();
        command.CommandText = "ROLLBACK";
        command.ExecuteNonQuery();

        var snapshot = Assert.Single(service.History());
        Assert.StartsWith("upgrade-", snapshot.Name, StringComparison.Ordinal);
        await db.Database.MigrateAsync();
        await service.BeforeMigrationAsync();
        Assert.Single(service.History());
        await BackupCommands.VerifyAsync(Path.Combine(Root, snapshot.Name), Restore);
        using var restored = Open(Path.Combine(Restore, "ourstory.db"));
        using var check = restored.CreateCommand();
        check.CommandText = "SELECT group_concat(value) FROM test";
        Assert.Equal("committed", check.ExecuteScalar());
        check.CommandText = "SELECT COUNT(*) FROM __EFMigrationsHistory WHERE MigrationId LIKE '%AddSynologyPhotos'";
        Assert.Equal(0L, check.ExecuteScalar());
    }

    [Fact]
    public async Task DailyAndManualRestoreOnlyDurableFilesAndReuseUploadContent() {
        Add("keys/key.xml", "key");
        Add("synology-receipts/id.bin", "receipt");
        Add("avatars/boy/1.webp", "avatar");
        Add("uploads/a.jpg", "shared");
        Add("uploads/b.jpg", "shared");
        Add("thumbs/a.webp", "temporary");
        Add("logs/current.log", "temporary");
        Add("backups/old.txt", "not a source");
        using var connection = Open(Db);
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE entries (v TEXT)";
        command.ExecuteNonQuery();
        using var service = Create();
        await RunWorkerAsync(service, 1);
        Assert.True(service.RequestManual());
        Assert.False(service.RequestManual());
        await RunWorkerAsync(service, 2);
        var snapshots = service.History();
        Assert.Equal(2, snapshots.Count);
        Assert.Single(snapshots, s => s.Name.StartsWith("manual-", StringComparison.Ordinal));
        var daily = Assert.Single(snapshots, s => s.Name.StartsWith("daily-", StringComparison.Ordinal));
        var blob = Assert.Single(Directory.GetFiles(Path.Combine(Root, "upload-objects")));
        var snapshot = Path.Combine(Root, daily.Name);
        await BackupCommands.VerifyAsync(snapshot);
        await BackupCommands.VerifyAsync(snapshot, Restore);
        Assert.Equal("key", File.ReadAllText(Path.Combine(Restore, "keys/key.xml")));
        Assert.Equal("avatar", File.ReadAllText(Path.Combine(Restore, "avatars/boy/1.webp")));
        Assert.Equal("shared", File.ReadAllText(Path.Combine(Restore, "uploads/a.jpg")));
        Assert.Equal("shared", File.ReadAllText(Path.Combine(Restore, "uploads/b.jpg")));
        Assert.Equal(File.ReadAllText(_store.FilePath), File.ReadAllText(Path.Combine(Restore, "ourstory.json")));
        Assert.Equal("receipt", File.ReadAllText(Path.Combine(Restore, "synology-receipts/id.bin")));
        Assert.Equal(7, Directory.GetFiles(Restore, "*", SearchOption.AllDirectories).Length);
        if (!OperatingSystem.IsWindows()) {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(blob));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(snapshot));
        }
        await Assert.ThrowsAsync<IOException>(() => BackupCommands.VerifyAsync(snapshot, Restore));
        File.WriteAllText(blob, "broken");
        await Assert.ThrowsAsync<InvalidDataException>(() => BackupCommands.VerifyAsync(snapshot, Restore + "-bad"));
        Assert.False(Directory.Exists(Restore + "-bad"));
        Assert.Equal("shared", File.ReadAllText(Path.Combine(Data, "uploads/a.jpg")));
    }

    [Fact]
    public async Task RejectsPublicDestinationsAndAbortsUpgradeOnFailure() {
        Assert.Throws<InvalidOperationException>(() => Create(Path.Combine(Web, "nested")));
        Assert.Throws<InvalidOperationException>(() => Create(Path.Combine(Data, "uploads", "private")));
        Assert.Throws<InvalidDataException>(() => Create("relative/path"));
        Assert.Throws<InvalidOperationException>(() => Create(Path.GetPathRoot(Data)));
        if (!OperatingSystem.IsWindows()) {
            var uploads = Directory.CreateDirectory(Path.Combine(Data, "uploads"));
            var link = Directory.CreateSymbolicLink(Path.Combine(_base, "alias"), uploads.FullName);
            Assert.Throws<InvalidOperationException>(() => Create(Path.Combine(link.FullName, "nested")));
        }
        using var connection = Open(Db);
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE old (value TEXT)";
        command.ExecuteNonQuery();
        using var service = Create();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.BeforeMigrationAsync(cancelled.Token));

        File.Delete(_store.FilePath);
        await Assert.ThrowsAsync<FileNotFoundException>(() => service.BeforeMigrationAsync());
        Assert.Empty(service.History());
        Assert.Empty(Directory.GetDirectories(Root));
        command.CommandText = "SELECT count(*) FROM sqlite_schema WHERE name='__EFMigrationsHistory'";
        Assert.Equal(0L, command.ExecuteScalar());
    }

    [Fact]
    public async Task CorruptManifestFailsClosedAndDoesNotPreventNewBackups() {
        using var service = Create();
        using var connection = Open(Db);
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE old (value TEXT)";
        command.ExecuteNonQuery();
        Add("uploads/old.jpg", "old");
        await RunWorkerAsync(service, 1);
        var snapshot = Path.Combine(Root, Assert.Single(service.History()).Name);
        var blob = Assert.Single(Directory.GetFiles(Path.Combine(Root, "upload-objects")));
        File.WriteAllText(Path.Combine(snapshot, "manifest.json"), "{}");
        await Assert.ThrowsAsync<InvalidDataException>(() => BackupCommands.VerifyAsync(snapshot));
        File.Delete(Path.Combine(Data, "uploads/old.jpg"));
        _clock.Now = _clock.Now.AddDays(32);
        await RunWorkerAsync(service, 2);
        Assert.NotNull(service.Warning);
        Assert.True(File.Exists(blob));
        File.Delete(Path.Combine(snapshot, "complete.json"));
        Assert.Single(service.History());
    }

    [Fact]
    public async Task RetentionPreservesFiveUpgradesAndSharedBlobs() {
        using var connection = Open(Db);
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE old (value TEXT)";
        command.ExecuteNonQuery();
        using var service = Create();
        Add("uploads/a.jpg", "expired");
        await RunWorkerAsync(service, 1);
        Add("uploads/a.jpg", "kept");
        for (var i = 0; i < 6; i++) {
            _clock.Now = _clock.Now.AddDays(1);
            await service.BeforeMigrationAsync();
        }
        Assert.Equal(6, service.History().Count);
        _clock.Now = _clock.Now.AddDays(31);
        await RunWorkerAsync(service, 6, _clock.Now);
        Assert.Equal(5, service.History().Count(s => s.Name.StartsWith("upgrade-", StringComparison.Ordinal)));
        Assert.Equal(_clock.Now, Assert.Single(service.History(), s => s.Name.StartsWith("daily-", StringComparison.Ordinal)).CreatedAt);
        Assert.Equal("kept", File.ReadAllText(Assert.Single(Directory.GetFiles(Path.Combine(Root, "upload-objects")))));
    }

    [Fact]
    public async Task PrivateDraftMigrationKeepsLinkedPhotosAndOfflineSnapshotRetainsPreDraftSchema() {
        using var connection = Open(Db);
        var options = new DbContextOptionsBuilder<OurStoryDbContext>().UseSqlite(connection).Options;
        await using var db = new OurStoryDbContext(options);
        await db.Database.MigrateAsync("20261229022311_AddSynologyPhotos");
        using var seed = connection.CreateCommand();
        seed.CommandText = """
            INSERT INTO users (Id, CreatedAt, IsActive, PasswordHash, Role, UserName) VALUES (1, 0, 1, 'hash', 1, 'owner');
            INSERT INTO moments (Id, Title, Slug, Content, ContentHtml, MomentDate, Status, AllowComment, ViewCount, AuthorId, CreatedAt, UpdatedAt)
                VALUES (1, 'old', 'old', '', '', 0, 1, 0, 0, 1, 0, 0);
            INSERT INTO synology_bindings (Id, UserId, Server, Account, ProtectedSession)
                VALUES ('ABCD0000-0000-0000-0000-000000000001', 1, 'https://nas.invalid', 'owner', 'session');
            INSERT INTO synology_references (Id, BindingId, ProtectedPhoto, MomentId, CreatedAt)
                VALUES ('ABCD0000-0000-0000-0000-000000000002', 'ABCD0000-0000-0000-0000-000000000001', 'photo', 1, 0);
            """;
        seed.ExecuteNonQuery();
        using var backups = Create();
        await backups.BeforeMigrationAsync();
        await db.Database.MigrateAsync("20261229040454_PrivateEditorDrafts");
        await db.Database.MigrateAsync();
        var binding = await db.SynologyBindings.AsNoTracking().SingleAsync();
        Assert.Equal("session", binding.ProtectedSession);
        Assert.Null(binding.DefaultUploadAlbumId);
        var photo = await db.SynologyReferences.AsNoTracking().SingleAsync();
        Assert.Equal("photo", photo.ProtectedPhoto);
        Assert.Equal(1, photo.MomentId);
        Assert.Null(photo.EditorDraftId);
        Assert.Null(photo.ProtectedLocation);
        Assert.Equal(0, (await db.Users.AsNoTracking().SingleAsync()).SessionVersion);
        seed.CommandText = "PRAGMA foreign_key_check";
        Assert.Null(seed.ExecuteScalar());

        var snapshot = Assert.Single(backups.History());
        await BackupCommands.VerifyAsync(Path.Combine(Root, snapshot.Name), Restore);
        using var restored = Open(Path.Combine(Restore, "ourstory.db"));
        using var check = restored.CreateCommand();
        check.CommandText = "SELECT ProtectedPhoto FROM synology_references WHERE MomentId=1";
        Assert.Equal("photo", check.ExecuteScalar());
        check.CommandText = "SELECT count(*) FROM pragma_table_info('synology_references') WHERE name='EditorDraftId'";
        Assert.Equal(0L, check.ExecuteScalar());
    }

    public void Dispose() => Directory.Delete(_base, recursive: true);
}
