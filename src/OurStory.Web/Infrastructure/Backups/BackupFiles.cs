// Licensed under the MIT License.
using Microsoft.Data.Sqlite;
using OurStory.Core.Configuration;
using OurStory.Core.Helpers;
using System.Security.Cryptography;
using System.Text.Json;

namespace OurStory.Web.Infrastructure.Backups;

public sealed record BackupSummary(string Name, DateTimeOffset CreatedAt, int FileCount, long Bytes, string ManifestHash,
    long? DiaryCount = null, int? UploadCount = null);
internal sealed record BackupEntry(string Path, long Bytes, string Hash);
internal sealed record BackupManifest(int Version, string Database, List<BackupEntry> Files);

internal static class BackupFiles {
    internal const string Manifest = "manifest.json";
    internal const string Receipt = "complete.json";
    internal const string Objects = "upload-objects";
    internal const string Daily = "daily";
    internal const string Upgrade = "upgrade";
    internal const string Manual = "manual";
    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    internal static void MakeDirectory(string path) {
        if (OperatingSystem.IsWindows()) {
            Directory.CreateDirectory(path);
        } else {
            Directory.CreateDirectory(path, Private | UnixFileMode.UserExecute);
        }
        RejectLink(new DirectoryInfo(path));
    }

    internal static void Restrict(string path) {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, Private);
    }

    internal static void RejectLink(FileSystemInfo info) {
        if (info.LinkTarget is not null) {
            throw new InvalidDataException("备份路径不能包含符号链接。");
        }
    }

    // 对部署路径逐层检查，避免通过上级目录的软链接写入 uploads 或静态网站。
    internal static string DirectoryPath(string path, int depth = 0) {
        if (depth > 16) throw new InvalidDataException("备份路径的符号链接层级过多。");
        if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException("备份目录必须使用绝对路径。");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var root = Path.GetPathRoot(full)!;
        var current = root;
        foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries)) {
            current = Path.Combine(current, part);
            var info = new DirectoryInfo(current);
            if (info.LinkTarget is not null) {
                var target = info.ResolveLinkTarget(true)?.FullName ?? throw new InvalidDataException("备份路径无法解析。");
                current = DirectoryPath(target, depth + 1);
            }
        }
        return current;
    }

    internal static bool Within(string path, string parent) =>
        path.Equals(parent, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    internal static void CheckRelative(string relative) {
        if (string.IsNullOrEmpty(relative) || relative.Contains('\\') || relative.Contains(':')
            || relative.Any(char.IsControl) || relative.Split('/').Any(piece => piece is "" or "." or "..")) {
            throw new InvalidDataException("备份清单中的路径无效。");
        }
    }

    internal static bool IsUpload(string path) => path.StartsWith("uploads/", StringComparison.Ordinal);
    internal static bool IsHash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);

    internal static async Task<string> HashAsync(string path, CancellationToken ct) {
        RejectLink(new FileInfo(path));
        await using var input = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(input, ct));
    }

    internal static async Task CopyAsync(string source, string destination, CancellationToken ct) {
        RejectLink(new FileInfo(source));
        MakeDirectory(Path.GetDirectoryName(destination)!);
        await using var input = File.OpenRead(source);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        Restrict(destination);
        await input.CopyToAsync(output, ct);
        output.Flush(flushToDisk: true);
    }

    internal static SqliteConnection Connect(string path, bool writable = false) {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource = path, Pooling = false,
            Mode = writable ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadOnly
        }.ToString());
        connection.Open();
        return connection;
    }

    internal static void VerifyDatabase(string path, bool thorough) {
        using var database = Connect(path);
        using var query = database.CreateCommand();
        if (thorough) query.CommandText = "PRAGMA integrity_check";
        else query.CommandText = "PRAGMA quick_check";
        if (query.ExecuteScalar() as string != "ok") throw new InvalidDataException("SQLite 完整性检查失败。");
        query.CommandText = "SELECT count(*) FROM sqlite_schema WHERE type='table' AND name NOT LIKE 'sqlite_%'";
        if ((long)query.ExecuteScalar()! == 0) throw new InvalidDataException("数据库为空。");
    }

    internal static BackupSummary Summary(string directory) {
        RejectLink(new DirectoryInfo(directory));
        var receipt = Path.Combine(directory, Receipt);
        RejectLink(new FileInfo(receipt));
        var entry = JsonFile.Read<BackupSummary>(receipt);
        if (entry is null || entry.Name != Path.GetFileName(directory) || !IsSnapshot(entry.Name)
            || !File.Exists(Path.Combine(directory, Manifest)) || !Directory.Exists(Path.Combine(directory, "data"))
            || entry.FileCount < 2 || entry.Bytes <= 0 || !IsHash(entry.ManifestHash)) {
            throw new InvalidDataException("备份完成标记无效。");
        }
        return entry;
    }

    internal static bool IsSnapshot(string name) {
        var parts = name.Split('-');
        return parts.Length == 3 && parts[0] is Daily or Manual or Upgrade
            && parts[1].Length == 17 && parts[1].All(char.IsAsciiDigit) && Guid.TryParseExact(parts[2], "N", out _);
    }

    internal static async Task<BackupManifest> ReadAsync(string directory, BackupSummary summary, CancellationToken ct) {
        var path = Path.Combine(directory, Manifest);
        if (await HashAsync(path, ct) != summary.ManifestHash) throw new InvalidDataException("备份清单校验失败。");
        await using var stream = File.OpenRead(path);
        var manifest = await JsonSerializer.DeserializeAsync<BackupManifest>(stream, cancellationToken: ct);
        if (manifest is not { Version: 1, Files: not null } || manifest.Files.Count != summary.FileCount
            || manifest.Files.Sum(f => f.Bytes) != summary.Bytes) {
            throw new InvalidDataException("备份清单不完整。");
        }

        CheckRelative(manifest.Database);
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in manifest.Files) {
            CheckRelative(entry.Path);
            if (!paths.Add(entry.Path) || entry.Bytes < 0 || !IsHash(entry.Hash)
                || (entry.Path != manifest.Database && entry.Path != ConfigurationStore.FileName && !IsUpload(entry.Path)
                    && !entry.Path.StartsWith("keys/", StringComparison.Ordinal)
                    && !entry.Path.StartsWith("avatars/", StringComparison.Ordinal)
                    && !entry.Path.StartsWith("synology-receipts/", StringComparison.Ordinal))) {
                throw new InvalidDataException("备份文件记录无效。");
            }
        }
        if (!paths.Contains(manifest.Database) || !paths.Contains(ConfigurationStore.FileName)) {
            throw new InvalidDataException("备份缺少数据库或站点配置。");
        }
        return manifest;
    }
}
