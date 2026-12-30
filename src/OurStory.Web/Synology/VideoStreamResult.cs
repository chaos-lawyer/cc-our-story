// Licensed under the MIT License.
using System.Buffers;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;

namespace OurStory.Web.Synology;

/// <summary>仅输出原片的指定字节。响应头在站内重新生成，不转发文件名、DSM 地址或凭据。</summary>
internal sealed class VideoStreamResult(ISynologyVideoClient client, SynologySession session, PersonalVideo video,
    Func<CancellationToken, Task<bool>> active) : IResult {
    private const int PrefixSize = 12;

    public async Task ExecuteAsync(HttpContext context) {
        var response = context.Response;
        var request = context.Request;
        var range = request.Headers.Range.ToString();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        var ct = stop.Token;
        stop.CancelAfter(TimeSpan.FromSeconds(30));
        try {
            if (!await active(ct)) {
                response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            if (!GetRange(range, video.Bytes, out var first, out var last)) {
                response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
                response.Headers.ContentRange = $"bytes */{video.Bytes}";
                return;
            }
            void SetHeaders() {
                response.ContentType = video.Mime;
                response.Headers.AcceptRanges = "bytes";
                response.ContentLength = last - first + 1;
                if (range.Length > 0) {
                    response.StatusCode = StatusCodes.Status206PartialContent;
                    response.Headers.ContentRange = $"bytes {first}-{last}/{video.Bytes}";
                }
            }
            if (HttpMethods.IsHead(request.Method)) {
                SetHeaders();
                return;
            }

            // Safari 可能先读 0-1。向上游多取到文件头末尾用于识别格式，只向浏览器返回所需部分。
            var end = Math.Max(PrefixSize - 1, last);
            using var original = await client.VideoStreamAsync(session, video,
                range.Length == 0 ? null : new RangeHeaderValue(first, end), ct);
            var content = original.Content;
            var headers = content.Headers;
            var partial = original.StatusCode == HttpStatusCode.PartialContent;
            var expected = partial ? end - first + 1 : video.Bytes;
            if ((!partial && original.StatusCode != HttpStatusCode.OK) || headers.ContentEncoding.Count > 0 ||
                (headers.ContentLength is long size && size != expected) ||
                (partial && (headers.ContentRange is not { Unit: "bytes" } part ||
                    part.From != first || part.To != end || part.Length != video.Bytes)) ||
                headers.ContentType?.MediaType is { } type && !type.StartsWith("video/", StringComparison.OrdinalIgnoreCase) &&
                    type is not ("application/octet-stream" or "application/force-download" or "binary/octet-stream"))
                throw new InvalidDataException();

            var stream = await content.ReadAsStreamAsync(ct);
            var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try {
                // 个别 DSM 对 POST 忽略 Range 并返回 200。顺序跳过前段，始终只保留一个数据块。
                var position = partial ? first : 0L;
                var probe = Stopwatch.StartNew();
                var started = false;
                while (position <= last) {
                    var count = (int)Math.Min(buffer.Length, end - position + 1);
                    var n = await stream.ReadAtLeastAsync(buffer.AsMemory(0, count), position == 0 ? PrefixSize : 1, true, ct);
                    if (position == 0 && !MatchesFormat(buffer.AsSpan(0, n))) throw new InvalidDataException();
                    var skip = (int)Math.Clamp(first - position, 0, n);
                    var take = (int)Math.Min(n, last - position + 1) - skip;
                    // NAS 慢响应或播放途中暂停绑定、撤回引用，停止后续传输。
                    if ((!started && take > 0) || probe.Elapsed >= TimeSpan.FromSeconds(2)) {
                        if (!await active(ct)) throw new InvalidDataException();
                        probe.Restart();
                    }
                    if (take > 0) {
                        if (!started) SetHeaders();
                        started = true;
                        await response.Body.WriteAsync(buffer.AsMemory(skip, take), ct);
                    }
                    position += n;
                    stop.CancelAfter(TimeSpan.FromSeconds(30));
                }
            } finally {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        } catch (Exception ex) when (ex is SynologyException or HttpRequestException or IOException or InvalidDataException or OperationCanceledException) {
            if (response.HasStarted || context.RequestAborted.IsCancellationRequested) context.Abort();
            else {
                response.StatusCode = StatusCodes.Status404NotFound;
                response.ContentLength = 0;
            }
        }
    }

    private bool MatchesFormat(ReadOnlySpan<byte> prefix) =>
        video.Mime == "video/webm" ? prefix is [0x1A, 0x45, 0xDF, 0xA3, ..] :
        prefix[4..8].SequenceEqual("ftyp"u8) || (video.Mime == "video/quicktime" &&
            (prefix[4..8].SequenceEqual("moov"u8) || prefix[4..8].SequenceEqual("mdat"u8)));

    private static bool GetRange(string text, long length, out long start, out long end) {
        start = 0;
        end = length - 1;
        if (text.Length == 0) return true;
        if (text.Length > 128 || !RangeHeaderValue.TryParse(text, out var header) ||
            !header.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase) || header.Ranges.Count != 1) return false;
        var range = header.Ranges.First();
        if (range.From is { } from) {
            start = from;
            end = Math.Min(range.To ?? end, end);
        } else {
            start = Math.Max(0, length - range.To!.Value);
        }
        return start <= end;
    }
}
