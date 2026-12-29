// Licensed under the MIT License.
using System.Globalization;
using System.Text.Json;

namespace OurStory.Web.Synology;

public sealed partial class SynologyPhotosClient {
    // 只读本人照片的 GPS，不读取邀请相册，不请求原图、完整 EXIF 或第三方地名服务。
    // DSM 字段依据 https://github.com/cmeans/mcp-synology/blob/main/docs/specs/photos-module-spec.md#3-get_photo
    public async Task<(double Latitude, double Longitude)?> LocationAsync(
        SynologySession session, SynologyPhoto photo, CancellationToken ct) {
        if (photo.Id <= 0 || !string.IsNullOrEmpty(photo.SharedContext) || string.IsNullOrEmpty(session.UserId)) {
            return null;
        }

        var item = await ItemAsync(session, photo, ct, includeGps: true);
        // 无分享口令的受邀相册也可能以 album_id 访问，不能据此推断照片归属。
        if (!OwnedBy(session, item)) return null;

        var additional = Property(item, "additional");
        if (photo.ThumbnailId is > 0 && Number(Property(additional, "thumbnail"), "unit_id") != photo.ThumbnailId) {
            return null;
        }

        var gps = Property(additional, "gps");
        return Coordinate(gps, "latitude", 90, out var latitude) && Coordinate(gps, "longitude", 180, out var longitude)
            ? (latitude, longitude) : null;
    }

    private static bool Coordinate(JsonElement gps, string name, int limit, out double value) =>
        double.TryParse(Property(gps, name).ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value) && Math.Abs(value) <= limit;
}
