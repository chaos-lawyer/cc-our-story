// Licensed under the MIT License.
using OurStory.Services.Moments;
using OurStory.Web.Infrastructure;
using System.Net;
using System.Security.Cryptography;

namespace OurStory.Web.Synology;

public static class SynologyEndpoints {
    public static void AddSynology(this IServiceCollection services, SynologyOptions options) {
        services.AddSingleton(options);
        services.AddSingleton<SynologyReadGate>();
        services.AddSingleton<SynologyUploadReceipts>();
        services.AddScoped<SynologyLibrary>();
        services.AddHttpClient<SynologyPhotosClient>(http => {
            http.BaseAddress = options.Server;
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler {
            AllowAutoRedirect = false,
            UseCookies = false
        }).RemoveAllLoggers();
        services.AddScoped<ISynologyPhotosClient>(sp => sp.GetRequiredService<SynologyPhotosClient>());
        services.AddScoped<ISynologyUploadClient>(sp => sp.GetRequiredService<SynologyPhotosClient>());
    }

    internal static bool IsSecure(HttpRequest request) => request.IsHttps ||
        (request.HttpContext.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip) &&
            (request.Host.Host == "localhost" || request.Host.Host == "127.0.0.1" || request.Host.Host == "[::1]"));

    public static void UseSynology(this WebApplication app) {
        // Markdown 允许原始 HTML。阻止正文里的脚本借另一方的登录状态读取私人相册。
        app.Use(async (context, next) => {
            var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
            context.Items["ScriptNonce"] = nonce;
            var headers = context.Response.Headers;
            headers.ContentSecurityPolicy = $"script-src 'self' 'nonce-{nonce}'; object-src 'none'; base-uri 'self'; frame-ancestors 'none'; form-action 'self'";
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "same-origin";
            if (context.Request.Path.StartsWithSegments("/admin/synology") ||
                context.Request.Path.StartsWithSegments("/private/photos") ||
                context.Request.Path.StartsWithSegments("/private/videos")) {
                headers.CacheControl = "private, no-store";
                headers["Cross-Origin-Resource-Policy"] = "same-origin";
            }

            await next(context);
        });

        if (!app.Services.GetRequiredService<SynologyOptions>().Enabled) return;

        app.MapMethods("/private/videos/{id:guid}/{variant?}", ["GET", "HEAD"], async Task<IResult> (
            Guid id, string? variant, HttpContext context, SynologyLibrary library, CancellationToken ct) => {
            if (!IsSecure(context.Request) || !context.User.IsOwner() ||
                context.User.UserId() is not { } viewer || variant is not (null or "poster"))
                return Results.NotFound();
            try {
                return await library.ReadVideoAsync(viewer, id, variant == "poster", ct);
            } catch (Exception ex) when (ex is SynologyException or CryptographicException or System.Text.Json.JsonException) {
                return Results.NotFound();
            }
        });

        app.MapGet("/private/videos/picker/{collection:int}", async Task<IResult> (
            int collection, string? token, HttpContext context, SynologyLibrary library, CancellationToken ct) => {
            if (!IsSecure(context.Request) || !context.User.IsOwner() ||
                context.User.UserId() is not { } viewer || string.IsNullOrWhiteSpace(token))
                return Results.NotFound();
            try {
                return await library.ChoicePosterAsync(viewer, collection, token, ct) is { } image ? image : Results.NotFound();
            } catch (Exception ex) when (ex is SynologyException or CryptographicException) {
                return Results.NotFound();
            }
        });

        app.MapGet(SynologyPictures.Prefix + "{id:guid}/{variant?}", async Task<IResult> (
            Guid id, string? variant, HttpContext context, SynologyLibrary library, CancellationToken ct) => {
            SynologySize? size = variant switch {
                // 旧正文或直接粘贴的照片地址也只显示预览，原图由查看器显式请求。
                null or "preview" => SynologySize.Preview,
                "cover" => SynologySize.Thumb,
                "original" => SynologySize.Original,
                _ => null
            };
            if (!IsSecure(context.Request) || !context.User.IsOwner() ||
                context.User.UserId() is not { } viewerId || size is null) {
                return Results.NotFound();
            }

            try {
                // 原图继续使用 img 流式载入。受权页面可从资源计时读到简短分类，无需再次下载。
                var image = await library.ReadAsync(viewerId, id, size.Value, ct,
                    kind => context.Response.Headers["Server-Timing"] = "photo-" + kind);
                return image is null ? Results.NotFound() : image;
            } catch (Exception ex) when (ex is SynologyException or CryptographicException) {
                return Results.NotFound();
            }
        });
    }
}
