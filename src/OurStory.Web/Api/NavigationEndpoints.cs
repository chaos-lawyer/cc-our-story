// Licensed under the MIT License.
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Antiforgery;
using OurStory.Core;
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Api;

public static class NavigationEndpoints {
    private const string Route = "/api/navigation";
    // 已打开的页面会定时拉取，不能把后台同步视作一次主动来访。
    internal static bool IsRefresh(HttpRequest request) => HttpMethods.IsGet(request.Method) && request.Path == Route;

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record Change(string Area, string[] Keys, [property: JsonNumberHandling(JsonNumberHandling.Strict)] int? Version);

    public static void MapNavigationEndpoints(this WebApplication app) {
        app.MapMethods(Route, ["GET", "POST"], HandleAsync).RequireAuthorization();
    }

    private static async Task<IResult> HandleAsync(HttpContext context, NavigationPreferences preferences,
        IAntiforgery antiforgery, CancellationToken ct) {
        context.Response.Headers.CacheControl = "private, no-store";
        if (!context.User.IsOwner() || context.User.Role() is not (UserRole.Boy or UserRole.Girl) ||
            context.User.UserId() is not int userId || userId <= 0)
            return Results.Unauthorized();
        context.Response.Headers["X-Viewer-Id"] = userId.ToString(CultureInfo.InvariantCulture);
        if (HttpMethods.IsGet(context.Request.Method)) return Results.Json(await preferences.ReadAsync(userId, ct));
        if (!context.Request.HasJsonContentType()) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        // 令牌绑定签发时的登录身份。共用浏览器换号后，旧页面不能把偏好写入另一个账号。
        if (!await antiforgery.IsRequestValidAsync(context))
            return Results.Json(new { error = "页面已过期，请刷新后再保存。" }, statusCode: StatusCodes.Status403Forbidden);

        Change? change;
        try {
            change = await context.Request.ReadFromJsonAsync<Change>(ct);
        } catch (JsonException) {
            return Results.BadRequest();
        }
        if (change?.Version is not int version || !NavigationPreferences.IsValid(change.Area, change.Keys, version))
            return Results.BadRequest();
        var (saved, snapshot) = await preferences.SaveAsync(userId, change.Area, change.Keys, version, ct);
        return Results.Json(snapshot, statusCode: saved ? StatusCodes.Status200OK : StatusCodes.Status409Conflict);
    }
}
