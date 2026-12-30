// Licensed under the MIT License.
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Entities;
using OurStory.Data;

namespace OurStory.Web.Infrastructure;

public sealed record NavigationSection(string[] Keys, int Version);
public sealed record NavigationSnapshot(NavigationSection Home, NavigationSection Desktop);

/// <summary>每个账号的首页、桌面各用一条设置。只有从未设置的分区才使用默认值。</summary>
public sealed class NavigationPreferences(OurStoryDbContext db) {
    private static string Key(int userId, string area) => FormattableString.Invariant($"navigation.{userId}.{area}");

    public async Task<NavigationSnapshot> ReadAsync(int userId, CancellationToken ct = default) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);
        var home = Key(userId, "home");
        var desktop = Key(userId, "desktop");
        var values = await db.Settings.AsNoTracking().Where(s => s.Key == home || s.Key == desktop)
            .ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        return new(Decode("home", values.GetValueOrDefault(home)), Decode("desktop", values.GetValueOrDefault(desktop)));
    }

    private static NavigationSection Decode(string area, string? json) {
        if (json != null) {
            try {
                var saved = JsonSerializer.Deserialize<NavigationSection>(json, JsonSerializerOptions.Web);
                if (saved is { Version: > 0, Keys: not null }) {
                    // 入口下线或限额调整后保留其余入口的顺序和版本，避免旧设备再次导入。
                    return new(saved.Keys.Where(k => !string.IsNullOrEmpty(k) && SiteNavigation.CanChoose(area, k))
                        .Distinct(StringComparer.Ordinal).Take(Limit(area)).ToArray(), saved.Version);
                }
            } catch (JsonException) {
                // 只回退损坏的分区，不能拖累页面渲染或覆盖另一分区。
            }
        }
        return new(area == "home" ? SiteNavigation.DefaultHome : SiteNavigation.DefaultDesktop, 0);
    }

    private static int Limit(string area) => area == "home" ? SiteNavigation.HomeLimit : SiteNavigation.DesktopLimit;

    public static bool IsValid(string? area, string[]? keys, int version) =>
        area is "home" or "desktop" && version is >= 0 and < int.MaxValue && keys != null &&
        keys.Length <= Limit(area) && keys.All(k => !string.IsNullOrWhiteSpace(k) && SiteNavigation.CanChoose(area, k)) &&
        keys.Distinct(StringComparer.Ordinal).Count() == keys.Length;

    public async Task<(bool Saved, NavigationSnapshot Snapshot)> SaveAsync(
        int userId, string area, string[] keys, int version, CancellationToken ct = default) {
        if (!IsValid(area, keys, version)) throw new ArgumentException("请检查导航入口、数量和版本。");
        // SQLite 默认立即写事务。在同一事务中读取版本并写入，首次创建和主动清空也参与冲突检查。
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var snapshot = await ReadAsync(userId, ct);
        var current = area == "home" ? snapshot.Home : snapshot.Desktop;
        if (current.Version != version) return (false, snapshot);

        var next = new NavigationSection([.. keys], version + 1);
        var key = Key(userId, area);
        var value = JsonSerializer.Serialize(next, JsonSerializerOptions.Web);
        var now = DateTimeOffset.UtcNow;
        var updated = await db.Settings.Where(s => s.Key == key).ExecuteUpdateAsync(
            setters => setters.SetProperty(s => s.Value, value).SetProperty(s => s.UpdatedAt, now), ct);
        if (updated == 0) {
            db.Settings.Add(new SettingEntry { Key = key, Value = value, UpdatedAt = now });
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
        return (true, area == "home" ? snapshot with { Home = next } : snapshot with { Desktop = next });
    }
}
