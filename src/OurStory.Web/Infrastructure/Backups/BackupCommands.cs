// Licensed under the MIT License.
using OurStory.Core.Configuration;
using static OurStory.Web.Infrastructure.Backups.BackupFiles;

namespace OurStory.Web.Infrastructure.Backups;

public static class BackupCommands {
    public static IServiceCollection AddSiteBackups(this IServiceCollection services, string? directory) {
        services.AddSingleton(provider => {
            var host = provider.GetRequiredService<IWebHostEnvironment>();
            return new SiteBackups(provider.GetRequiredService<ConfigurationStore>(),
                provider.GetRequiredService<ActiveConfiguration>(), directory,
                host.WebRootPath ?? Path.Combine(host.ContentRootPath, "wwwroot"),
                TimeProvider.System, provider.GetRequiredService<ILogger<SiteBackups>>());
        });
        services.AddHostedService<BackupWorker>();
        return services;
    }

    public static Task BackupBeforeMigrationAsync(this WebApplication app) =>
        app.Services.GetRequiredService<SiteBackups>().BeforeMigrationAsync(app.Lifetime.ApplicationStopping);

    // 这个入口位于 WebApplication 创建之前，不加载线上配置、不触发数据库迁移。
    public static async Task<int> RunAsync(string[] args) {
        if (args.Length is < 2 or > 3 || string.IsNullOrWhiteSpace(args[1])) {
            Console.Error.WriteLine("用法：--verify-backup <快照目录> [尚不存在的演练目录]");
            return 2;
        }
        try {
            await VerifyAsync(args[1], args.Length == 3 ? args[2] : null);
            Console.WriteLine("全部文件、站点配置与 SQLite 完整性检查通过。");
            return 0;
        } catch (Exception ex) {
            Console.Error.WriteLine($"演练失败，请检查备份文件和演练目录。{ex.GetType().Name}");
            return 1;
        }
    }

    public static async Task VerifyAsync(string snapshot, string? destination = null, CancellationToken ct = default) {
        var directory = DirectoryPath(Path.GetFullPath(snapshot));
        var root = Path.GetDirectoryName(directory) ?? throw new InvalidDataException("未指定快照目录。");
        var summary = Summary(directory);
        var manifest = await ReadAsync(directory, summary, ct);

        var output = destination is null ? null : DirectoryPath(Path.GetFullPath(destination));
        if (output is not null && (Path.Exists(output) || Within(output, root)
            || output.Split(Path.DirectorySeparatorChar).Any(part =>
                part.Equals("uploads", StringComparison.OrdinalIgnoreCase) || part.Equals("wwwroot", StringComparison.OrdinalIgnoreCase)))) {
            throw new IOException("演练目录必须是备份目录以外未使用的非公开目录。");
        }

        var parent = output is null ? Path.GetTempPath() : Path.GetDirectoryName(output)!;
        var working = Path.Combine(parent, ".ourstory-check-" + Guid.NewGuid().ToString("N"));
        MakeDirectory(working);
        try {
            foreach (var file in manifest.Files) {
                var source = IsUpload(file.Path) ? Path.Combine(root, Objects, file.Hash) : Path.Combine(directory, "data", file.Path);
                if (!Within(DirectoryPath(Path.GetDirectoryName(source)!), root)) {
                    throw new InvalidDataException("备份文件越界。");
                }
                var copy = Path.Combine(working, file.Path);
                await CopyAsync(source, copy, ct);
                if (new FileInfo(copy).Length != file.Bytes || await HashAsync(copy, ct) != file.Hash) {
                    throw new InvalidDataException("备份文件内容与清单不符。");
                }
            }

            SiteBackups.ValidateConfiguration(working, manifest.Database);
            VerifyDatabase(Path.Combine(working, manifest.Database), thorough: true);
            if (output is not null) Directory.Move(working, output);
        } finally {
            if (Directory.Exists(working)) Directory.Delete(working, recursive: true);
        }
    }

    private sealed class BackupWorker(SiteBackups backups) : BackgroundService {
        protected override Task ExecuteAsync(CancellationToken stoppingToken) => backups.RunAsync(stoppingToken);
    }
}
