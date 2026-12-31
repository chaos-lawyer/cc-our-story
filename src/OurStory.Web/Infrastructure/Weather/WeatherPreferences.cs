// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Data;
using System.Text.Json;

namespace OurStory.Web.Infrastructure;

public sealed record WeatherChoices(string? City = null, bool Suggest = false, bool Effects = false,
    bool ReduceMotion = false, int Version = 0, WeatherPoint? Custom = null, string? CustomSystem = null) {
    [System.Text.Json.Serialization.JsonIgnore]
    public WeatherPoint? Point => City is null ? null : Custom ??
        (WeatherPlaces.Cities.TryGetValue(City, out var point) ? point : null);
}

public sealed record WeatherSwitch(bool Enabled = false, int Version = 0);

/// <summary>服务开关与各人偏好分别保存。定位只在单次查询中使用。</summary>
public sealed class WeatherPreferences(OurStoryDbContext db) {
    private const string Service = "weather.service";
    private static string Key(int id) => id > 0 ? FormattableString.Invariant($"weather.{id}") :
        throw new ArgumentOutOfRangeException(nameof(id));
    private (int User, WeatherChoices Choices, WeatherSwitch Service)? _snapshot;

    private static T Decode<T>(string? json, T fallback) {
        if (json != null) {
            try { return JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web) ?? fallback; }
            catch (JsonException) { }
        }
        return fallback;
    }

    public async Task<WeatherChoices> ReadAsync(int id, CancellationToken ct = default) {
        if (_snapshot is { } cached && cached.User == id) return cached.Choices;
        var key = Key(id);
        var data = await db.Settings.AsNoTracking().Where(s => s.Key == key || s.Key == Service)
            .ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        var choices = Decode(data.GetValueOrDefault(key), new WeatherChoices());
        _snapshot = (id, choices, Decode(data.GetValueOrDefault(Service), new WeatherSwitch()));
        return choices;
    }

    public async Task<WeatherSwitch> ServiceAsync(int id, CancellationToken ct = default) {
        await ReadAsync(id, ct);
        return _snapshot!.Value.Service;
    }

    public async Task<bool> SaveAsync(int id, WeatherChoices choices, CancellationToken ct = default) {
        if (choices.City is { } city && (city.Length is 0 or > 24 || city.Any(char.IsControl) || choices.Point == null)
            || choices.City == null && (choices.Effects || choices.Custom.HasValue)
            || choices.Custom is { } point && (WeatherPlaces.Cities.ContainsKey(choices.City!) ||
                choices.CustomSystem is not ("world" or "gcj02") ||
                WeatherPoint.From(point.Longitude, point.Latitude, choices.CustomSystem) != point))
            throw new ArgumentException("请选择常用城市，或核对自定义城市名称和中心点。");
        return await SaveAsync(Key(id), choices.Version, choices with { Version = choices.Version + 1 }, ct);
    }

    public Task<bool> SetServiceAsync(bool enabled, int version, CancellationToken ct = default) =>
        SaveAsync(Service, version, new WeatherSwitch(enabled, version + 1), ct);

    private async Task<bool> SaveAsync<T>(string key, int version, T value, CancellationToken ct) {
        if (version is < 0 or int.MaxValue) return false;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var row = await db.Settings.AsNoTracking().SingleOrDefaultAsync(s => s.Key == key, ct);
        var current = key == Service ? Decode(row?.Value, new WeatherSwitch()).Version : Decode(row?.Value, new WeatherChoices()).Version;
        if (version != current) return false;
        var json = JsonSerializer.Serialize(value, JsonSerializerOptions.Web);
        var now = DateTimeOffset.UtcNow;
        if (row == null) {
            db.Settings.Add(new() { Key = key, Value = json, UpdatedAt = now });
            await db.SaveChangesAsync(ct);
        } else {
            await db.Settings.Where(s => s.Key == key).ExecuteUpdateAsync(s => s
                .SetProperty(entry => entry.Value, json).SetProperty(entry => entry.UpdatedAt, now), ct);
        }
        await tx.CommitAsync(ct);
        _snapshot = null;
        return true;
    }
}
