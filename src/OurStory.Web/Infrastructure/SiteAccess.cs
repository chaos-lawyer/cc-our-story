// Licensed under the MIT License.
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using OurStory.Data;
using OurStory.Services.Settings;
using System.Globalization;
using System.Net;
using System.Threading.RateLimiting;

namespace OurStory.Web.Infrastructure;

public static class SiteAccess {
    public const string PrivacyKey = "site.private";
    public const string SessionClaim = "ourstory.session";
    public static async Task<bool> IsPrivateAsync(ISettingsService settings, CancellationToken ct) =>
        await settings.GetRawAsync(PrivacyKey, ct) != "false";

    public static async Task ValidateAsync(CookieValidatePrincipalContext context) {
        var principal = context.Principal;
        if (principal.UserId() is { } id && principal.SessionVersion() is { } version) {
            var db = context.HttpContext.RequestServices.GetRequiredService<OurStoryDbContext>();
            var role = principal.Role();
            if (await db.Users.AnyAsync(u => u.Id == id && u.IsActive && u.Role == role &&
                    u.SessionVersion == version, context.HttpContext.RequestAborted)) {
                return;
            }
        }
        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(context.Scheme.Name);
    }

    public static void AddSiteAccess(this IServiceCollection services, IConfiguration configuration) {
        var proxies = (configuration["OURSTORY_TRUSTED_PROXIES"] ?? "")
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(ip => IPAddress.TryParse(ip, out var address) ? address :
                throw new InvalidOperationException("OURSTORY_TRUSTED_PROXIES 需要填写以逗号分隔的代理 IP 地址。")).ToArray();
        services.Configure<ForwardedHeadersOptions>(options => {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            foreach (var address in proxies) {
                options.KnownProxies.Add(address);
            }
        });
        services.AddRateLimiter(options => {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (ctx, ct) => {
                if (ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var delay)) {
                    ctx.HttpContext.Response.Headers.RetryAfter = Math.Ceiling(delay.TotalSeconds).ToString(CultureInfo.InvariantCulture);
                }
                ctx.HttpContext.Response.ContentType = "text/plain; charset=utf-8";
                ctx.HttpContext.Response.Headers.CacheControl = "no-store";
                await ctx.HttpContext.Response.WriteAsync("尝试次数过多，请稍后再试。", ct);
            };
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx => {
                var request = ctx.Request;
                var handler = request.Query["handler"].FirstOrDefault();
                var kind = request.Path.StartsWithSegments("/login") ? "login"
                    : request.Path.StartsWithSegments("/admin/account") &&
                        (string.Equals(handler, "UserName", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(handler, "Password", StringComparison.OrdinalIgnoreCase)) ? "account"
                    : string.Equals(handler, "Bind", StringComparison.OrdinalIgnoreCase) ? "bind"
                    : string.Equals(handler, "Unlock", StringComparison.OrdinalIgnoreCase) ? "unlock" : null;
                if (!HttpMethods.IsPost(request.Method) || kind == null) {
                    return RateLimitPartition.GetNoLimiter("");
                }
                return RateLimitPartition.GetFixedWindowLimiter($"{kind}:{ctx.Connection.RemoteIpAddress}", _ =>
                    new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) });
            });
        });
    }

    public static async Task GateAsync(HttpContext context, RequestDelegate next) {
        var request = context.Request;
        var path = request.Path;
        if (path == "/livez" || path == "/healthz") {
            await next(context);
            return;
        }
        var response = context.Response;
        response.Headers.CacheControl = "private, no-store";
        response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        if (context.GetEndpoint()?.Metadata.GetMetadata<FamilyLink>() != null) {
            response.Headers["Referrer-Policy"] = "no-referrer";
            await next(context);
            return;
        }
        if (context.User.IsOwner() || path == "/login" || path == "/login/" ||
            !await IsPrivateAsync(context.RequestServices.GetRequiredService<ISettingsService>(), context.RequestAborted)) {
            await next(context);
            return;
        }
        if (!HttpMethods.IsGet(request.Method) || path.StartsWithSegments("/private") ||
            path.StartsWithSegments("/uploads") || path.StartsWithSegments("/media") ||
            path.StartsWithSegments("/api") || path.StartsWithSegments("/avatars") ||
            path.StartsWithSegments("/error") || path.StartsWithSegments("/admin/synology")) {
            response.StatusCode = StatusCodes.Status404NotFound;
            response.ContentLength = 0;
            return;
        }
        response.Redirect("/login" + QueryString.Create("returnUrl", ReturnPath(request)));
    }

    // 只恢复浏览位置。口令、令牌、编辑副本标识及任意跳转参数均不转发。
    internal static string ReturnPath(HttpRequest request) {
        var path = request.Path.Value?.TrimEnd('/').ToLowerInvariant();
        if (path is "/login" or "/logout" || request.Path.StartsWithSegments("/api") ||
            request.Path.StartsWithSegments("/private") || request.Path.StartsWithSegments("/admin/synology")) return "/";
        var safe = QueryString.Empty;
        void Keep(string key, int min, int max) {
            var value = request.Query[key];
            if (value.Count == 1 && int.TryParse(value[0], NumberStyles.None, CultureInfo.InvariantCulture, out var n)
                && n >= min && n <= max) safe = safe.Add(key, n.ToString(CultureInfo.InvariantCulture));
        }

        if (path is "/calendar" or "/memories" or "/memories/timeline" or "/memories/map" or "/memories/calendar" or "/memories/year") {
            Keep("year", 2, 9998);
            if (path is "/calendar" or "/memories/calendar") {
                Keep("month", 1, 12);
                if (DateOnly.TryParseExact(request.Query["period"] + "-01", "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var period) && period.Year is >= 2 and <= 9998) {
                    safe = QueryString.Create("period", period.ToString("yyyy-MM", CultureInfo.InvariantCulture));
                }
                Keep("day", 1, 31);
                if (request.Query["view"] == "next") {
                    safe = safe.Add("view", "next");
                    Keep("offset", 0, 1200);
                }
            }
            if (path is "/memories" or "/memories/timeline") Keep("p", 1, 1000000);
        }
        if (path == "/checklist") Keep("focus", 1, int.MaxValue);
        if (path is "/plans/detail" or "/plans/new" or "/wedding") {
            Keep("project", 1, int.MaxValue);
            Keep("day", 0, int.MaxValue);
            Keep("comment", 1, int.MaxValue);
            if (path == "/plans/new") Keep("item", 1, int.MaxValue);
            if (path == "/plans/new" && PlanBook.Find(request.Query["kind"]) is { } kind)
                safe = safe.Add("kind", kind.Key);
        }
        if (path is "/pacts/detail" or "/pacts/care" or "/pacts/write") {
            Keep("id", 1, int.MaxValue);
            if (path == "/pacts/detail") Keep("read", 1, int.MaxValue);
            if (path == "/pacts/write") Keep("affinity", 1, int.MaxValue);
        }
        if (path == "/pacts/review") Keep("year", 1, 9999);
        if (path == "/admin/moments" && request.Query["filter"] == "drafts") safe = safe.Add("filter", "drafts");
        if (path is "/moments" or "/shop" or "/shop/warehouse" or "/affinity" or "/cycles" or "/admin/moments"
            or "/admin/anniversaries" or "/admin/comments" or "/admin/media" or "/admin/shop") {
            Keep(PageNumbers.Key, 1, 1000000);
            if (path is "/shop" or "/shop/warehouse") Keep("focus", 1, int.MaxValue);
            if (path == "/shop") {
                var seller = request.Query["seller"].ToString();
                if (seller is "boy" or "girl") safe = safe.Add("seller", seller);
            }
            if (path == "/cycles") {
                Keep("year", 2, 9998);
                Keep("month", 1, 12);
            }
            if (path == "/moments") {
                Keep("year", 2, 9998);
                var author = request.Query["author"].ToString();
                if (author is "boy" or "girl") safe = safe.Add("author", author);
            }
        }
        return request.PathBase.Add(request.Path).ToString() + safe;
    }
}
