// Licensed under the MIT License.
using OurStory.Services.Moments;
using System.Security.Cryptography;
using System.Text;

namespace OurStory.Web.Infrastructure.Games;

public sealed record GamePhotoRef(int MomentId, string Identity);
public sealed record GamePhoto(string Url, string DiaryUrl, string Title);

/// <summary>牌局只保留日记编号和站内引用的摘要。每次展示都重新检查原日记和相册授权。</summary>
public sealed class GamePhotos(MemoryBook book, MediaUrls media) {
    private static string Identity(string url) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)));

    public async Task<GamePhotoRef[]> PickAsync(int me, CancellationToken ct) {
        var entries = await book.EntriesAsync(me, null, null, ct);
        // 按共同相册的来源去重。同一张照片可以有多篇日记，只使用选中那篇的授权。
        return entries.SelectMany(e => e.Images.Select(image => (e.Id, Image: image)))
            .Where(x => !SynologyPictures.IsPhoto(x.Image.Url) || x.Image.Identity != x.Image.Url)
            .DistinctBy(x => x.Image.Identity, StringComparer.Ordinal)
            .Shuffle().Take(6)
            .Select(x => new GamePhotoRef(x.Id, Identity(x.Image.Url))).ToArray();
    }

    public async Task<Dictionary<int, GamePhoto>> ResolveAsync(int me, GamePhotoRef[] photos, CancellationToken ct) {
        if (photos.Length == 0) return [];
        var entries = await book.SelectedAsync(me, photos.Select(p => p.MomentId).Distinct().ToArray(), ct);
        var visible = entries.SelectMany(e => e.Images.Select(image => (Entry: e, image.Url)))
            .ToDictionary(x => new GamePhotoRef(x.Entry.Id, Identity(x.Url)));
        var result = new Dictionary<int, GamePhoto>();
        for (int i = 0; i < photos.Length; i++) {
            if (visible.TryGetValue(photos[i], out var match)) {
                result.Add(i, new GamePhoto(media.Cover(match.Url), match.Entry.Url, match.Entry.Title));
            }
        }
        return result;
    }
}
