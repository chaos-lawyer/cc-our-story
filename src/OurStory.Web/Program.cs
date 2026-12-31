// Copyright (c) 2026 Keeleycenc.
// Licensed under the MIT License.
// See LICENSE file in the project root for full license information.

using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using OurStory.Web.Infrastructure.Backups;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.WebEncoders;
using OurStory.Core.Configuration;
using OurStory.Data;
using OurStory.Services;
using OurStory.Services.Storage;
using OurStory.Web.Api;
using OurStory.Web.Infrastructure;
using OurStory.Web.Infrastructure.Games;
using OurStory.Web.Synology;
using System.Text.Encodings.Web;
using System.Text.Unicode;

// 维护命令与 Web 应用共用配置和依赖注入，执行完成后直接退出，不启动端口监听。
if (args.FirstOrDefault() == "--verify-backup") return await BackupCommands.RunAsync(args);
var maintenance = MaintenanceCommand.Parse(args);

var builder = WebApplication.CreateBuilder(MaintenanceCommand.StripFrom(args));

// 站点配置统一读取数据目录下的 ourstory.json。
var store = ConfigurationStore.Create(builder.Environment.ContentRootPath);
var loaded = store.Load();

// 日志级别使用代码中的默认配置
builder.Logging.AddFilter(
    "Microsoft.AspNetCore",
    builder.Environment.IsDevelopment() ? LogLevel.Information : LogLevel.Warning);
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning);

// --lan：开发时允许同一局域网内的设备访问站点。
var lanUrl = LanBinding.IsRequested(args)
    ? LanBinding.Resolve(args, builder.Configuration["urls"] ?? Environment.GetEnvironmentVariable("ASPNETCORE_URLS"))
    : null;

if (lanUrl is not null) {
    _ = builder.WebHost.UseUrls(lanUrl);
}

builder.Services.AddOurStory(store, loaded.Configuration, store.DataDirectory);
builder.Services.AddSingleton(new PrivateFonts(store.DataDirectory));

builder.Services.AddSingleton(_ => new PrivatePhotoCache(PrivatePhotoCache.Capacity(builder.Configuration)));
builder.Services.AddSiteAccess(builder.Configuration);
builder.Services.AddScoped<EditorDrafts>();
builder.Services.AddScoped<NavigationPreferences>();
builder.Services.AddScoped<SkinLibrary>();
builder.Services.AddScoped<StickerLibrary>();
builder.Services.AddStoryWeather(builder.Configuration);
builder.Services.AddScoped<Mailbox>();
builder.Services.AddScoped<TogetherService>();
builder.Services.AddScoped<GamePhotos>();
builder.Services.AddScoped<GameRoom>();
builder.Services.AddScoped<CoupleChecklist>();
builder.Services.AddScoped<CouplePacts>();
builder.Services.AddScoped<PactCare>();
builder.Services.AddScoped<PactAffinity>();
builder.Services.AddScoped<PactReviews>();
builder.Services.AddScoped<PactNotices>();
builder.Services.AddScoped<VisitorPreview>();
builder.Services.AddHostedService<LetterScheduler>();
builder.Services.AddHostedService<FamilyReviewCleanup>();
builder.Services.AddSingleton<NotificationLinks>();
builder.Services.AddSingleton<OurStory.Services.Notifications.INotificationLinks>(sp => sp.GetRequiredService<NotificationLinks>());
builder.Services.AddScoped<MemoryBook>();
builder.Services.AddScoped<CoupleDays>();
builder.Services.AddScoped<MemoryLocations>();
builder.Services.AddScoped<StoryShelf>();

// 持久化数据保护密钥，确保容器重启后登录状态与解锁记录保持有效。
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(store.DataDirectory, "keys")))
    .SetApplicationName("CC.OurStory");

// 数据保护服务先初始化密钥环，再允许首次日常备份扫描 keys 目录。
builder.Services.AddSiteBackups(builder.Configuration["OURSTORY_BACKUP_DIR"]);
builder.Services.AddSynology(new SynologyOptions(builder.Configuration["OURSTORY_SYNOLOGY_URL"]));

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options => {
        options.Cookie.Name = "ourstory.auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.LoginPath = "/login";
        options.LogoutPath = "/logout";
        options.AccessDeniedPath = "/login";
        options.ExpireTimeSpan = TimeSpan.FromDays(30);
        options.SlidingExpiration = true;
        options.Events.OnCheckSlidingExpiration = context => {
            if (NavigationEndpoints.IsRefresh(context.Request) || GameRoom.IsRefresh(context.Request) ||
                context.Request.Path == "/api/appearance" || context.Request.Path == "/api/weather") context.ShouldRenew = false;
            return Task.CompletedTask;
        };
        options.Events.OnValidatePrincipal = SiteAccess.ValidateAsync;
        options.Events.OnRedirectToLogin = context => {
            var request = context.Request;
            if (request.Path.StartsWithSegments("/api") || request.Headers["X-Requested-With"] == "XMLHttpRequest") {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            } else {
                context.Response.Redirect("/login" + QueryString.Create("returnUrl", SiteAccess.ReturnPath(request)));
            }
            return Task.CompletedTask;
        };
    });

builder.Services.AddAuthorization();

builder.Services.AddRazorPages(options => {
    // 后台区域统一要求登录；登录页位于前台区域，不受该规则影响。
    _ = options.Conventions.AuthorizeAreaFolder("Admin", "/");
    _ = options.Conventions.AuthorizeFolder("/Memories");
    _ = options.Conventions.AuthorizePage("/Calendar");
    _ = options.Conventions.AddPageRoute("/Calendar", "memories/calendar");
    _ = options.Conventions.AuthorizeFolder("/Checklist");
    _ = options.Conventions.AuthorizeFolder("/Pacts");
    _ = options.Conventions.AuthorizeFolder("/Plans");
    _ = options.Conventions.AuthorizeFolder("/Collections");
});

builder.Services.Configure<RouteOptions>(options => options.LowercaseUrls = true);

// 允许 Razor 直接输出 Unicode 字符，避免中文被转换为字符实体。
builder.Services.Configure<WebEncoderOptions>(options =>
    options.TextEncoderSettings = new TextEncoderSettings(UnicodeRanges.All));

builder.Services.AddSingleton<AssetVersionProvider>();
builder.Services.AddSingleton<DailyVisitLedger>();
builder.Services.AddSingleton<MediaUrls>();
builder.Services.AddSingleton<ArticleMedia>();
builder.Services.AddScoped<AccountAvatars>();
builder.Services.AddScoped<HeartbeatTokenService>();
builder.Services.AddScoped<VisitorIdentityAccessor>();
builder.Services.AddScoped<MomentUnlockStore>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddHostedService<NotificationWorker>();
builder.Services.AddHostedService<NotificationScheduler>();
builder.Services.AddHostedService<CycleReminderScheduler>();
builder.Services.AddHostedService<AnniversaryRewardScheduler>();
builder.Services.AddHostedService<LlmAtmosphereWorker>();
builder.Services.AddHostedService<LlmAtmosphereSweeper>();
builder.Services.AddHostedService<CycleInsightWorker>();

var app = builder.Build();

app.LogConfigurationSource(loaded);
if (maintenance?.Action != MaintenanceAction.Help) await app.BackupBeforeMigrationAsync();

if (maintenance is not null) {
    return await app.ExecuteAsync(maintenance);
}

app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment()) {
    _ = app.UseExceptionHandler("/error/500");
    _ = app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/error/{0}");

// 显式注册 .webmanifest MIME 类型，避免静态文件中间件返回 404。
var contentTypes = new FileExtensionContentTypeProvider();
contentTypes.Mappings[".webmanifest"] = "application/manifest+json";

app.UseStaticFiles(new StaticFileOptions { ContentTypeProvider = contentTypes });

app.UseSynology();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.Use(SiteAccess.GateAsync);

// 附件存放在数据目录中，使应用发布覆盖不会影响用户数据。
var uploadsRoot = app.Services.GetRequiredService<StoragePaths>().UploadsRoot;
app.UseStaticFiles(new StaticFileOptions {
    FileProvider = new PhysicalFileProvider(uploadsRoot),
    RequestPath = "/uploads",
    ServeUnknownFileTypes = false
});

app.UseAuthorization();
app.UseDailyVisitReward();
app.MapRazorPages();
app.MapFamilyLinks();
app.MapHeartbeatEndpoints();
app.MapNavigationEndpoints();
SkinState.Map(app);
app.MapStickerEndpoints();
app.MapStoryWeather();
app.MapMediaEndpoints();
// 字体只用于两人的页面，即使开放访客浏览也不公开提供字库。
app.MapGet("/private/fonts/{name}.woff2", (string name, HttpContext context, PrivateFonts fonts) => {
    if (!context.User.IsOwner()) return Results.NotFound();
    var stream = fonts.Open(name);
    if (stream is null) return Results.NotFound();
    context.Response.Headers.CacheControl = "private, max-age=604800";
    return Results.Stream(stream, "font/woff2");
});
app.MapGet("/avatars/{role}/{id:guid}.webp", async (
    string role, Guid id, HttpContext context, AccountAvatars avatars, CancellationToken ct) => {
    context.Response.Headers.CacheControl = "private, no-store";
    context.Response.Headers.XContentTypeOptions = "nosniff";
    var image = await avatars.ReadAsync(role, id, ct);
    return image is null ? Results.NotFound() : Results.File(image, "image/webp");
});
app.MapPushEndpoints();
app.MapGet("/api/session/viewer", (HttpContext context) =>
    context.User.UserId() is { } viewer ? Results.Json(new { userId = viewer }) : Results.NotFound());
app.MapAtmosphereEndpoints();
app.MapCycleInsightEndpoints();

app.MapGet("/livez", () => Results.Text("ok"));

// 就绪探针供容器与反向代理判断站点状态，仅检查数据库连接，
// 不查询业务数据或渲染页面。
app.MapGet("/healthz", async (OurStoryDbContext db, CancellationToken cancellationToken) =>
    await db.Database.CanConnectAsync(cancellationToken)
        ? Results.Text("ok")
        : Results.StatusCode(StatusCodes.Status503ServiceUnavailable));

await app.InitializeDatabaseAsync();
app.EnsurePushKeys();

if (lanUrl is not null) {
    var port = LanBinding.PortOf(lanUrl);
    foreach (var address in LanBinding.LocalAddresses(port)) {
        app.Logger.LogInformation("移动设备请访问 {Address}", address);
    }
}

await app.RunAsync();
return 0;
