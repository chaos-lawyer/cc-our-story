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
        if (principal.UserId() is { } id &&
            int.TryParse(principal!.FindFirst(SessionClaim)?.Value, CultureInfo.InvariantCulture, out var version)) {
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
        response.Redirect("/login" + QueryString.Create("returnUrl", request.PathBase.Add(path).ToString()));
    }
}
