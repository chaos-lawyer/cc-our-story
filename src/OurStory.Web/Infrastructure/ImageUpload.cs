// Licensed under the MIT License.
namespace OurStory.Web.Infrastructure;

internal static class ImageUpload {
    public static async Task<byte[]> ReadAsync(IFormFile? file, int limit, CancellationToken ct) {
        if (file is null || file.Length == 0) {
            throw new InvalidDataException("请选择一张图片。");
        }
        if (file.Length > limit) {
            throw new InvalidDataException($"图片不能超过 {limit / (1024 * 1024)} MB。");
        }

        var bytes = new byte[(int)file.Length];
        await using var stream = file.OpenReadStream();
        await stream.ReadExactlyAsync(bytes, ct);
        return bytes;
    }
}
