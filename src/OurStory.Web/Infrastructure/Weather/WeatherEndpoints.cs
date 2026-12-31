// Licensed under the MIT License.
using Microsoft.AspNetCore.Antiforgery;
using OurStory.Core;
using OurStory.Core.Time;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OurStory.Web.Infrastructure;

public static class WeatherEndpoints {
    public static void AddStoryWeather(this IServiceCollection services, IConfiguration config) {
        services.AddScoped<WeatherPreferences>();
        // 该接口的 URI 包含坐标和专属域名。独立 HTTP 传输，不记录请求管线、不传递追踪头。
        services.AddSingleton<WeatherCredentialStore>();
        services.AddSingleton(sp => new QWeatherService(config, new SocketsHttpHandler {
            AllowAutoRedirect = false, UseCookies = false, ActivityHeadersPropagator = null,
            AutomaticDecompression = System.Net.DecompressionMethods.GZip,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        }, TimeProvider.System, sp.GetRequiredService<WeatherCredentialStore>()));
    }

    public static void MapStoryWeather(this WebApplication app) {
        app.MapPost("/api/weather", ReadAsync).RequireAuthorization();
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record Query(string Purpose, int Viewer, DateOnly? Day, string? City,
        decimal? Longitude, decimal? Latitude, string? Region);

    private static async Task<IResult> ReadAsync(HttpContext context, WeatherPreferences preferences,
        IAntiforgery protection, SiteClock clock, QWeatherService weather, CancellationToken ct) {
        context.Response.Headers.CacheControl = "private, no-store";
        if (context.User.Role() is not (UserRole.Boy or UserRole.Girl) || context.User.UserId() is not int user || user <= 0)
            return Results.Unauthorized();
        if (!context.Request.HasJsonContentType() || context.Request.ContentLength > 1024) return Results.BadRequest();
        if (!await protection.IsRequestValidAsync(context)) return Results.Json(new { error = "请刷新后重试。" }, statusCode: 403);
        Query? query;
        try { query = await context.Request.ReadFromJsonAsync<Query>(ct); }
        catch (JsonException) { return Results.BadRequest(); }
        if (query == null || user != query.Viewer) return Results.Json(new { error = "请刷新后重试。" }, statusCode: 403);
        var today = clock.Today;
        var midnight = clock.ToUtc(today.AddDays(1).ToDateTime(TimeOnly.MinValue));
        if (query.Purpose == "date") return Results.Json(new { today, midnight });
        var choices = await preferences.ReadAsync(user, ct);
        if (!weather.Configured || !(await preferences.ServiceAsync(user, ct)).Enabled) return Results.NoContent();
        var temporary = query.Region != null || query.Longitude.HasValue || query.Latitude.HasValue;
        string? city = choices.City;
        var point = choices.Point;
        if (query.Purpose == "home") {
            if (!choices.Effects || choices.ReduceMotion || temporary || query.City != null || point == null)
                return Results.NoContent();
        } else if (query.Purpose == "diary") {
            if (today != query.Day || !choices.Suggest) return Results.NoContent();
            if (temporary) {
                if (query.City != null) return Results.BadRequest();
                city = "当前位置附近";
                point = WeatherPoint.From(query.Longitude, query.Latitude, query.Region);
            } else if (query.City != null) {
                if (!WeatherPlaces.Cities.TryGetValue(query.City, out var centre)) return Results.BadRequest();
                city = query.City;
                point = centre;
            }
        } else return Results.BadRequest();
        if (point == null) return Results.BadRequest();

        // 某一页取消等待不应中断同一账号其他页面正在复用的查询。
        var reading = await weather.LookupAsync(user, point.Value, today, oneTime: temporary).WaitAsync(ct);
        if (reading == null || today != clock.Today) return Results.NoContent();
        var expires = reading.Obtained + QWeatherService.Lifetime;
        var validFor = (int)((expires < midnight ? expires : midnight) - DateTimeOffset.UtcNow).TotalSeconds;
        if (validFor <= 0) return Results.NoContent();
        if (query.Purpose == "home") return Results.Json(new {
            viewer = user, validFor, reading.Sky.Effect, reading.Sky.Strength, reading.Attributions
        });
        return Results.Json(new {
            viewer = user, today, city, validFor, reading.Sky.Label, reading.Sky.Description,
            reading.Celsius, reading.Attributions, time = clock.ToLocal(reading.Obtained).ToString("HH:mm", CultureInfo.InvariantCulture)
        });
    }
}
