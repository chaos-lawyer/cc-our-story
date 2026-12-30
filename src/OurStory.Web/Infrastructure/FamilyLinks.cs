// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Time;
using OurStory.Data;
using System.Text.Encodings.Web;

namespace OurStory.Web.Infrastructure;

// 仅以下两个端点例外，不按路径前缀放行。访客永远不读取原图、用户信息或站点模板。
internal sealed class FamilyLink;

internal static class FamilyLinks {
    public static void MapFamilyLinks(this WebApplication app) {
        app.MapGet("/family/view/{key:guid}", async (Guid key, OurStoryDbContext db, CancellationToken ct) => {
            var now = SiteClock.UtcNow;
            var album = await db.FamilyAlbums.AsNoTracking().Where(a => a.ShareKey == key && a.ApprovedBy != null &&
                    a.ApprovedBy != a.CreatorId && a.Expires > now)
                .Select(a => new { a.Title, Photos = a.Photos.OrderBy(p => p.Id).Select(p => p.Id).ToArray() })
                .SingleOrDefaultAsync(ct);
            if (album == null) return Results.NotFound();
            var title = HtmlEncoder.Default.Encode(album.Title);
            var images = string.Concat(album.Photos.Select((id, i) =>
                $"<img src=\"/family/view/{key}/{id}\" loading=\"lazy\" alt=\"第 {i + 1} 张照片\">"));
            return Results.Content($"""
                <!doctype html><html lang="zh-CN"><head><meta charset="utf-8">
                <meta name="viewport" content="width=device-width,initial-scale=1">
                <title>{title}</title><link rel="stylesheet" href="/assets/variables.css">
                <link rel="stylesheet" href="/assets/nest.css"></head>
                <body><main class="nest"><h1>{title}</h1>{images}</main></body></html>
                """, "text/html; charset=utf-8");
        }).WithMetadata(new FamilyLink());

        app.MapGet("/family/view/{key:guid}/{id:int}", async (Guid key, int id, OurStoryDbContext db, CancellationToken ct) => {
            var now = SiteClock.UtcNow;
            var data = await db.FamilyAlbums.AsNoTracking().Where(a => a.ShareKey == key && a.ApprovedBy != null &&
                    a.ApprovedBy != a.CreatorId && a.Expires > now).SelectMany(a => a.Photos)
                .Where(p => p.Id == id).Select(p => p.Content).SingleOrDefaultAsync(ct);
            return data == null ? Results.NotFound() : Results.File(data, "image/webp");
        }).WithMetadata(new FamilyLink());
    }
}
