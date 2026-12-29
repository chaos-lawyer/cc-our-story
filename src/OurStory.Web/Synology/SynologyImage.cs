// Licensed under the MIT License.
using Microsoft.AspNetCore.Mvc;

namespace OurStory.Web.Synology;

/// <summary>小图直接返回。查看原图时只预读文件头，校验格式后再按浏览器的读取速度转发。</summary>
public sealed class SynologyImage(byte[] data, string contentType) : IResult, IActionResult, IDisposable {
    internal int CacheBytes => Original is null ? data.Length : 0;
    public string ContentType { get; } = contentType;
    internal HttpResponseMessage? Original { get; init; }
    private SemaphoreSlim? _slot;
    internal void HoldOriginalSlot(SemaphoreSlim slot) => _slot = slot;

    public Task ExecuteResultAsync(ActionContext context) => ExecuteAsync(context.HttpContext);

    public async Task ExecuteAsync(HttpContext context) {
        using var image = this;
        var response = context.Response;
        response.ContentType = ContentType;
        response.ContentLength = Original is null ? data.Length : Original.Content.Headers.ContentLength;
        var ct = context.RequestAborted;
        await response.Body.WriteAsync(data, ct);
        if (Original is null) {
            return;
        }

        // HttpContent 缓存已打开的流，当前位置紧接着之前读出的文件头。切图或关闭时取消 NAS 读取。
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        try {
            var stream = await Original.Content.ReadAsStreamAsync(timeout.Token);
            await stream.CopyToAsync(response.Body, 64 * 1024, timeout.Token);
        } catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException) {
            // 响应已经开始，不能再拼接错误页或其他图片。让查看器保留当前预览。
            context.Abort();
        }
    }

    public void Dispose() {
        Original?.Dispose();
        _ = Interlocked.Exchange(ref _slot, null)?.Release();
    }
}
