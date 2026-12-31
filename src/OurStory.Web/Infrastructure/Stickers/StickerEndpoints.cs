// Licensed under the MIT License.
namespace OurStory.Web.Infrastructure;

public static class StickerEndpoints {
    public static void MapStickerEndpoints(this WebApplication app) {
        app.MapGet("/private/stickers/{scope}/{id:guid}/{frame}",
            async (HttpContext http, [Microsoft.AspNetCore.Mvc.FromServices] StickerLibrary library, string scope, Guid id, string frame, CancellationToken ct) => {
                http.Response.Headers.CacheControl = "private, no-store";
                http.Response.Headers.XContentTypeOptions = "nosniff";
                if (frame is not ("poster" or "motion") || http.User.UserId() is not int me || !http.User.IsOwner())
                    return Results.NotFound();
                var image = await library.ImageAsync(me, scope, id, frame == "motion", ct);
                return image == null ? Results.NotFound() : Results.File(image, "image/webp");
            });
    }
}
