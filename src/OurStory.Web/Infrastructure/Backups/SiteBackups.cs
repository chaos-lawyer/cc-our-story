// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Configuration;
using OurStory.Core.Helpers;
using OurStory.Core.Time;
using OurStory.Data;
using System.Globalization;
using System.Text.Json;
using static OurStory.Web.Infrastructure.Backups.BackupFiles;

namespace OurStory.Web.Infrastructure.Backups;

public sealed class SiteBackups : IDisposable {
    private readonly ConfigurationStore _store;
    private readonly string _root;
    private readonly string _database;
    private readonly string _databaseName;
    private readonly TimeProvider _time;
    private readonly ILogger<SiteBackups> _logger;
    private readonly SiteClock _clock;
    private readonly SemaphoreSlim _requests = new(0, 1);
    private int _busy;
    private volatile string? _warning;

    public SiteBackups(ConfigurationStore store, ActiveConfiguration configuration, string? directory,
        string webRoot, TimeProvider time, ILogger<SiteBackups> logger) {
        _store = store;
        _time = time;
        _logger = logger;
        _clock = new SiteClock(configuration);
        var data = DirectoryPath(store.DataDirectory);
        _root = DirectoryPath(string.IsNullOrWhiteSpace(directory) ? Path.Combine(data, "backups") : directory);
        _databaseName = configuration.Site.DatabaseFileName.Replace(Path.DirectorySeparatorChar, '/');
        CheckRelative(_databaseName);
        _database = Path.Combine(data, _databaseName);

        if (Within(data, _root) || Within(_root, DirectoryPath(webRoot)) || Within(_database, _root)
            || new[] { "uploads", "avatars", "keys", "synology-receipts", "thumbs", "logs", "cache" }
                .Any(folder => Within(_root, DirectoryPath(Path.Combine(data, folder))))) {
            throw new InvalidOperationException("请使用独立且不对外开放的备份目录。");
        }
    }

    public void Dispose() => _requests.Dispose();

    public bool Busy => Volatile.Read(ref _busy) != 0;
    public string? Warning => _warning;

    public bool RequestManual() {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return false;
        _requests.Release();
        return true;
    }

    public IReadOnlyList<BackupSummary> History() => ReadHistory(strict: false);

    private BackupSummary[] ReadHistory(bool strict) {
        if (!Directory.Exists(_root)) return [];
        var rows = new List<BackupSummary>();
        foreach (var path in Directory.EnumerateDirectories(_root).Where(p => IsSnapshot(Path.GetFileName(p)))) {
            try {
                rows.Add(Summary(path));
            } catch (Exception ex) when (!strict && ex is IOException or JsonException or UnauthorizedAccessException or InvalidDataException) {
                _warning = "部分备份的完成记录无法读取，请离线校验。";
            }
        }
        return rows.OrderByDescending(row => row.CreatedAt).ToArray();
    }

    // EF 的迁移清单只在只读连接上查询，现有数据库未成功备份时不能继续初始化。
    public async Task BeforeMigrationAsync(CancellationToken ct = default) {
        try {
            _ = File.GetAttributes(_database);
        } catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) {
            return;
        }
        using var source = Connect(_database);
        using var query = source.CreateCommand();
        query.CommandText = "SELECT 1 FROM sqlite_schema WHERE type='table' AND name NOT LIKE 'sqlite_%' LIMIT 1";
        if (query.ExecuteScalar() is null) return;
        var options = new DbContextOptionsBuilder<OurStoryDbContext>().UseSqlite(source).Options;
        await using var db = new OurStoryDbContext(options);
        if ((await db.Database.GetPendingMigrationsAsync(ct)).Any()) {
            await CreateAsync(Upgrade, ct);
        }
    }

    internal async Task RunAsync(CancellationToken ct) {
        while (!ct.IsCancellationRequested) {
            var delay = TimeSpan.FromMinutes(30);
            try {
                var now = _clock.ToLocal(_time.GetUtcNow());
                var due = now.Date.AddHours(3);
                if (due > now) due = due.AddDays(-1);
                var last = History().FirstOrDefault(s => s.Name.StartsWith(Daily + "-", StringComparison.Ordinal));
                if ((last is null || _clock.ToLocal(last.CreatedAt) < due)
                    && Interlocked.CompareExchange(ref _busy, 1, 0) == 0) {
                    await CreateAsync(Daily, ct);
                }
                delay = _clock.ToUtc(due.AddDays(1)) - _time.GetUtcNow();
                if (delay <= TimeSpan.Zero) delay = TimeSpan.FromMinutes(1);
            } catch (Exception ex) when (ex is not OperationCanceledException) {
                Failure(ex);
            }

            if (await _requests.WaitAsync(delay, ct)) {
                try {
                    await CreateAsync(Manual, ct);
                } catch (Exception ex) when (ex is not OperationCanceledException) {
                    Failure(ex);
                }
            }
        }
    }

    private void Failure(Exception ex) {
        _warning = "备份失败，请检查存储空间、目录权限和服务日志。";
        _logger.LogError(ex, "创建站点备份失败。");
    }

    private async Task CreateAsync(string kind, CancellationToken ct) {
        var now = _time.GetUtcNow();
        var stamp = now.UtcDateTime.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
        var name = $"{kind}-{stamp}-{Guid.NewGuid():N}";
        var staging = Path.Combine(_root, "." + name + ".partial");
        try {
            MakeDirectory(_root);
            var lockPath = Path.Combine(_root, ".ourstory.lock");
            RejectLink(new FileInfo(lockPath));
            using var lease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            MakeDirectory(staging);

            var entries = await CaptureAsync(staging, ct);
            var manifest = Path.Combine(staging, Manifest);
            await using (var writer = File.Create(manifest)) {
                await JsonSerializer.SerializeAsync(writer, new BackupManifest(1, _databaseName, entries), cancellationToken: ct);
                writer.Flush(flushToDisk: true);
            }
            // 只统计已经复制完成的快照，旧版本升级前的库可能还没有日记表。
            long? diaryCount = null;
            using (var snapshot = Connect(Path.Combine(staging, "data", _databaseName)))
            using (var cmd = snapshot.CreateCommand()) {
                cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='moments'";
                if (cmd.ExecuteScalar() != null) {
                    cmd.CommandText = "SELECT COUNT(*) FROM moments";
                    diaryCount = (long?)cmd.ExecuteScalar();
                }
            }
            var summary = new BackupSummary(name, now, entries.Count, entries.Sum(entry => entry.Bytes),
                await HashAsync(manifest, ct), diaryCount, entries.Count(e => IsUpload(e.Path)));
            JsonFile.Write(Path.Combine(staging, Receipt), summary);
            ct.ThrowIfCancellationRequested();
            Directory.Move(staging, Path.Combine(_root, name));
            _warning = null;
            _logger.LogInformation("站点备份完成 {Name}，共 {Count} 个文件。", name, entries.Count);

            try {
                await PruneAsync(now, ct);
            } catch (Exception ex) when (ex is not OperationCanceledException) {
                _warning = "本次备份已完成，清理过期备份失败，请检查服务日志。";
                _logger.LogWarning(ex, "清理过期站点备份失败。");
            }
        } finally {
            Volatile.Write(ref _busy, 0);
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    private async Task<List<BackupEntry>> CaptureAsync(string staging, CancellationToken ct) {
        var data = Path.Combine(staging, "data");
        var database = Path.Combine(data, _databaseName);
        MakeDirectory(Path.GetDirectoryName(database)!);
        var files = Inventory();
        ct.ThrowIfCancellationRequested();
        using (var source = Connect(_database))
        using (var target = Connect(database, writable: true)) {
            source.BackupDatabase(target);
            using var command = target.CreateCommand();
            command.CommandText = "PRAGMA journal_mode=DELETE";
            _ = command.ExecuteScalar();
        }
        Restrict(database);
        VerifyDatabase(database, thorough: false);
        var entries = new List<BackupEntry> {
            new(_databaseName, new FileInfo(database).Length, await HashAsync(database, ct))
        };

        foreach (var file in files) {
            ct.ThrowIfCancellationRequested();
            var hash = await HashAsync(file.Source, ct);
            if (IsUpload(file.Relative)) {
                // 旧附件按内容寻址。只复用经校验的备份文件，绝不链接线上原件。
                var objects = Path.Combine(_root, Objects);
                MakeDirectory(objects);
                var blob = Path.Combine(objects, hash);
                if (!File.Exists(blob) || await HashAsync(blob, ct) != hash) {
                    var temporary = Path.Combine(staging, hash);
                    await CopyAsync(file.Source, temporary, ct);
                    await CheckCopyAsync(temporary, hash, ct);
                    File.Move(temporary, blob, overwrite: true);
                }
            } else {
                var path = Path.Combine(data, file.Relative);
                await CopyAsync(file.Source, path, ct);
                await CheckCopyAsync(path, hash, ct);
            }
            entries.Add(new(file.Relative, file.Size, hash));
        }
        if (!files.SequenceEqual(Inventory())) throw new IOException("备份期间附件或配置发生变化，请重试。");
        ValidateConfiguration(data, _databaseName);
        return entries;
    }

    internal static void ValidateConfiguration(string data, string database) {
        var config = JsonFile.Read<OurStoryConfiguration>(Path.Combine(data, ConfigurationStore.FileName));
        if (config?.Site?.DatabaseFileName?.Replace(Path.DirectorySeparatorChar, '/') != database) {
            throw new InvalidDataException("配置文件与当前数据库不一致。");
        }
    }

    private static async Task CheckCopyAsync(string path, string hash, CancellationToken ct) {
        if (await HashAsync(path, ct) != hash) throw new IOException("备份文件校验失败。");
    }

    private sealed record LocalFile(string Relative, string Source, long Size, long Modified);

    private LocalFile[] Inventory() {
        var result = new List<LocalFile>();
        void Add(string relative, FileInfo file) {
            RejectLink(file);
            CheckRelative(relative);
            result.Add(new(relative, file.FullName, file.Length, file.LastWriteTimeUtc.Ticks));
        }

        void Scan(DirectoryInfo directory, string prefix) {
            RejectLink(directory);
            foreach (var entry in directory.EnumerateFileSystemInfos()) {
                if (entry.Name == "@eaDir") continue;
                RejectLink(entry);
                if (entry is FileInfo file) Add(prefix + entry.Name, file);
                else if (entry is DirectoryInfo child) Scan(child, prefix + entry.Name + "/");
            }
        }

        Add(ConfigurationStore.FileName, new FileInfo(_store.FilePath));
        foreach (var name in new[] { "keys", "avatars", "uploads", "synology-receipts" }) {
            var folder = new DirectoryInfo(Path.Combine(_store.DataDirectory, name));
            try {
                _ = File.GetAttributes(folder.FullName);
            } catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) {
                continue;
            }
            Scan(folder, name + "/");
        }
        return result.OrderBy(file => file.Relative, StringComparer.Ordinal).ToArray();
    }

    private async Task PruneAsync(DateTimeOffset now, CancellationToken ct) {
        var upgrades = 0;
        var expired = new List<string>();
        var referenced = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in ReadHistory(strict: true)) {
            var path = Path.Combine(_root, row.Name);
            var manifest = await ReadAsync(path, row, ct);
            var remove = row.Name.StartsWith(Upgrade + "-", StringComparison.Ordinal)
                ? ++upgrades > 5 : row.CreatedAt < now.AddDays(-30);
            if (remove) expired.Add(path);
            else foreach (var entry in manifest.Files.Where(f => IsUpload(f.Path))) referenced.Add(entry.Hash);
        }

        // 有任何一份清单读不出来，就在删除之前退出，保护它可能引用的共享附件。
        foreach (var path in expired) Directory.Delete(path, recursive: true);
        var objects = new DirectoryInfo(Path.Combine(_root, Objects));
        if (!objects.Exists) return;
        RejectLink(objects);
        foreach (var file in objects.EnumerateFiles()) {
            if (IsHash(file.Name) && !referenced.Contains(file.Name)) file.Delete();
        }
    }
}
