// Licensed under the MIT License.
using OurStory.Core.Time;

namespace OurStory.Web.Infrastructure;

public sealed record SkinState(int Viewer, string Day, string Zone, long NextDay, string? Id, string Level,
    string? Pattern, string? Reaction, string? Style, bool ReduceMotion = false, bool PinsOnTop = false) {
    public static SkinState Create(int viewer, SiteClock clock, DateOnly day, SkinChoice? skin, string level) {
        var next = clock.ToUtc(day.AddDays(1).ToDateTime(TimeOnly.MinValue)).ToUnixTimeMilliseconds();
        var colors = new List<string>();
        if (skin != null) {
            foreach (var (key,value) in skin.Design.Light) colors.Add($"--sl-{key}:{value}");
            foreach (var (key,value) in skin.Design.Dark) colors.Add($"--sd-{key}:{value}");
            if (level != "color" && skin.Design.MirrorPinsOnSwap)
                colors.Add("--ss-swapped-pin:scaleX(-1)");
            foreach (var slot in new[] { "hero","calendar","corner","avatarBoy","avatarGirl" }) {
                if (level == "color" || (level == "pins" && !slot.StartsWith("avatar",StringComparison.Ordinal))) continue;
                string url = skin.Url(slot);
                if (url.Length > 0) colors.Add($"--ss-{slot}:url('{url}')");
            }
        }
        return new(viewer, day.ToString("yyyy-MM-dd"), clock.TimeZone.Id, next, skin?.Id, level,
            level == "full" ? skin?.Design.Pattern : null, level == "full" ? skin?.Design.Reaction : null,
            colors.Count > 0 ? string.Join(';',colors) : null,
            PinsOnTop: level != "color" && skin?.Design.PinsOnTop == true);
    }

    public static void Map(WebApplication app) {
        app.MapGet("/private/skins/{id:guid}/{file}", async (Guid id,string file,HttpContext ctx,SkinLibrary library,CancellationToken ct) => {
            ctx.Response.Headers.CacheControl = "private, no-store";
            ctx.Response.Headers.XContentTypeOptions = "nosniff";
            return ctx.User.UserId() is int viewer && await library.Image(viewer,id,file,ct) is {} image
                ? Results.File(image,"image/webp") : Results.NotFound();
        }).RequireAuthorization();
        app.MapGet("/api/appearance", async (HttpContext ctx, SkinLibrary library, WeatherPreferences weather, CancellationToken ct) => {
            ctx.Response.Headers.CacheControl = "private, no-store";
            if (ctx.User.UserId() is not int viewer) return Results.NotFound();
            var state = await library.State(viewer, ct, ctx.Request.Query["trySkin"].FirstOrDefault(),
                ctx.Request.Query["level"].FirstOrDefault());
            return Results.Json(state with { ReduceMotion = (await weather.ReadAsync(viewer,ct)).ReduceMotion });
        }).RequireAuthorization();
    }
}
