// Licensed under the MIT License.
using OurStory.Web.Infrastructure;

namespace OurStory.Web.Synology;

/// <summary>仅合并同一绑定、同一会话、同一照片来源正在进行的小图请求。原图各自流式转发。</summary>
public sealed class SynologyReadGate(PrivatePhotoCache? cache = null) : IDisposable {
    private readonly SemaphoreSlim _previews = new(6, 6);
    private readonly SemaphoreSlim _originals = new(2, 2);
    private readonly Dictionary<Request, Pending> _pending = [];

    public void Dispose() {
        _originals.Dispose();
        _previews.Dispose();
    }

    private sealed record Request(Guid BindingId, string Sid, SynologyPhoto Photo, SynologySize Size, bool Picker);
    private sealed class Pending {
        public CancellationTokenSource Stop { get; } = new();
        public TaskCompletionSource<SynologyImage> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Viewers { get; set; }
    }

    public async Task<SynologyImage> ReadAsync(ISynologyPhotosClient client, Guid bindingId, SynologySession session,
        SynologyPhoto photo, SynologySize size, CancellationToken ct, bool picker = false) {
        ct.ThrowIfCancellationRequested();
        if (size == SynologySize.Original) {
            await _originals.WaitAsync(ct);
            try {
                var result = await client.ImageAsync(session, photo, size, ct);
                result.HoldOriginalSlot(_originals);
                return result;
            } catch {
                _originals.Release();
                throw;
            }
        }

        var key = new Request(bindingId, session.Sid, photo, size, picker);
        Pending pending;
        bool start;
        lock (_pending) {
            start = !_pending.TryGetValue(key, out var existing) || existing.Completion.Task.IsCompleted;
            pending = start ? new Pending() : existing!;
            if (start) {
                _pending[key] = pending;
            }
            pending.Viewers++;
        }
        if (start) {
            _ = LoadAsync(client, session, key, pending);
        }
        try {
            return await pending.Completion.Task.WaitAsync(ct);
        } finally {
            lock (_pending) {
                if (--pending.Viewers == 0 && !pending.Completion.Task.IsCompleted) {
                    _pending.Remove(key);
                    pending.Stop.Cancel();
                }
            }
        }
    }

    private async Task LoadAsync(ISynologyPhotosClient client, SynologySession session, Request key, Pending pending) {
        var ct = pending.Stop.Token;
        try {
            await _previews.WaitAsync(ct);
            try {
                var image = cache is null
                    ? await client.ImageAsync(session, key.Photo, key.Size, ct)
                    : await cache.ReadAsync(client, session, key.Photo, key.Size, ct, key.Picker);
                pending.Completion.TrySetResult(image);
            } finally {
                _previews.Release();
            }
        } catch (OperationCanceledException) when (ct.IsCancellationRequested) {
            pending.Completion.TrySetCanceled(ct);
        } catch (Exception error) {
            pending.Completion.TrySetException(error);
        } finally {
            lock (_pending) {
                if (_pending.GetValueOrDefault(key) == pending) {
                    _pending.Remove(key);
                }
                pending.Stop.Dispose();
            }
        }
    }
}
