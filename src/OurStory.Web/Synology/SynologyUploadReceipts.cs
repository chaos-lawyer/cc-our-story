// Licensed under the MIT License.
using Microsoft.AspNetCore.DataProtection;
using OurStory.Core.Configuration;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

namespace OurStory.Web.Synology;

/// <summary>按绑定保存最近的上传回执。仅用于阻止重复写入，绝不据此授权选图或加入相册。</summary>
public sealed class SynologyUploadReceipts(ConfigurationStore store, IDataProtectionProvider protection) {
    private readonly ConcurrentDictionary<int, SemaphoreSlim> _locks = new();
    private readonly string _directory = Path.Combine(store.DataDirectory, "synology-receipts");
    private sealed record Receipt(string Hash, SynologyPhoto? Photo, DateTimeOffset At, bool Partial);

    // 账号变更与该用户的上传互斥，防止排队中的请求在暂停后仍用旧会话上传。
    internal async Task<IDisposable> EnterAsync(int userId, CancellationToken ct) {
        var gate = _locks.GetOrAdd(userId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        return new Lease(gate);
    }

    private sealed class Lease(SemaphoreSlim gate) : IDisposable {
        public void Dispose() => gate.Release();
    }

    private string FilePath(Guid id) => Path.Combine(_directory, $"{id:N}.bin");

    internal void Delete(Guid id) {
        try {
            File.Delete(FilePath(id));
            File.Delete(FilePath(id) + ".tmp");
        } catch (DirectoryNotFoundException) {
            // 未上传过原件的账号没有回执目录。
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            throw new SynologyException("无法清除上传回执，请检查站点数据目录的写入权限。");
        }
    }

    internal async Task<(SynologyUploadResult Result, bool Duplicate)> UploadAsync(
        ISynologyUploadClient client, Guid id, SynologySession session, string fileName, byte[] bytes,
        long? albumId, DateOnly uploadDate, CancellationToken ct) {
        var protector = protection.CreateProtector("OurStory.Synology.Uploads.v1", id.ToString("N"));
        var path = FilePath(id);
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        List<Receipt> receipts;
        try {
            Directory.CreateDirectory(_directory);
            receipts = File.Exists(path)
                ? JsonSerializer.Deserialize<List<Receipt>>(protector.Unprotect(await File.ReadAllBytesAsync(path, ct))) ?? []
                : [];
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException) {
            throw new SynologyException("暂时无法检查上传记录，请先检查站点数据目录和加密密钥。");
        }

        var previous = receipts.Find(r => r.Hash == hash);
        if (previous is not null) {
            // 仅当群晖明确返回旧文件已不存在，或无编号的索引等待期已过，才可再次手动上传。
            var exists = previous.Photo is { } photo
                ? await client.UploadedItemExistsAsync(session, photo, ct)
                : previous.At.AddMinutes(30) > DateTimeOffset.UtcNow;
            if (exists) {
                var message = previous.Photo is null
                    ? "这张照片刚刚上传过，可能仍在索引中。请在个人空间核对。"
                    : "这张照片已上传过，本次已跳过。请从个人照片中选择。";
                if (previous.Partial || albumId.HasValue) {
                    message += "本次未更改相册，请在群晖中核对。";
                }
                return (new(null, message), true);
            }
            receipts.Remove(previous);
        }

        var result = await client.UploadAsync(session, fileName, bytes, albumId, uploadDate, ct);
        receipts.Insert(0, new(hash, result.Photo, DateTimeOffset.UtcNow, result.Warning is not null));
        var temp = path + ".tmp";
        try {
            // 已确认写入群晖。即使浏览器这时关闭也要记下回执。
            var data = protector.Protect(JsonSerializer.SerializeToUtf8Bytes(receipts.Take(1024)));
            await File.WriteAllBytesAsync(temp, data, CancellationToken.None);
            File.Move(temp, path, overwrite: true);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException) {
            result = result with { Warning = (result.Warning ?? "照片已上传。") + "本站未能保存防重复记录，请勿重复上传。" };
        }
        return (result, false);
    }
}
