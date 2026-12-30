// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Services.Moments;
using System.Security.Cryptography;

namespace OurStory.Web.Synology;

public sealed record PhotoCheck(string Url, bool Available);
public sealed record PhotoReport(string Status, string Message, int CheckedCount, int UnavailableCount,
    bool HasMore, int? NextOffset, IReadOnlyList<PhotoCheck> Items);

public sealed partial class SynologyLibrary {
    // 仅原作者主动触发。只读本篇已关联的缩略图，不遍历图库，也不向站外披露相册或文件编号。
    public async Task<PhotoReport?> CheckAsync(int userId, int momentId, int offset, CancellationToken ct) {
        const int limit = 30;
        if (offset < 0 || offset > int.MaxValue - limit) {
            throw new SynologyException("分页参数无效。");
        }
        var moment = await db.Moments.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == momentId && x.AuthorId == userId && x.Status != OurStory.Core.MomentStatus.Trashed, ct);
        if (moment is null) {
            return null;
        }

        var checks = new List<PhotoCheck>();
        PhotoReport Report(string status, string message, bool more = false) =>
            new(status, message, checks.Count, checks.Count(item => !item.Available),
                more, more ? offset + limit : null, checks);
        // 从正文和封面出发，已彻底解绑而丢失数据库引用的照片也能定位到编辑器。
        Guid[] ids;
        try {
            ids = SynologyPictures.References(moment.ContentHtml, moment.CoverUrl)
                .Order().Skip(offset).Take(limit + 1).ToArray();
        } catch (PhotoSelectionException ex) {
            return Report("unavailable", ex.Message);
        }
        if (ids.Length == 0) {
            return Report("ok", "这篇日记没有群晖照片。");
        }
        var binding = await db.SynologyBindings.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == userId, ct);
        if (binding is null) {
            checks.AddRange(ids.Take(limit).Select(id => new PhotoCheck(SynologyPictures.Url(id), false)));
            return Report("unbound", "请先绑定自己的群晖账号，再重新选择照片。");
        }
        if (!SameServer(binding)) {
            return Report("serverChanged", "群晖地址已更换，请检查服务器配置。");
        }
        if (binding.ProtectedSession.Length == 0) {
            return Report("paused", "群晖访问已暂停，请在账号页登录原账号恢复。");
        }
        var references = await db.SynologyReferences.AsNoTracking()
            .Where(x => x.BindingId == binding.Id && x.MomentId == momentId && ids.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        foreach (var id in ids.Take(limit)) {
            var url = SynologyPictures.Url(id);
            if (!references.TryGetValue(id, out var reference)) {
                checks.Add(new(url, false));
                continue;
            }
            try {
                using var image = await gate.ReadAsync(client, binding.Id, Session(binding), Decode(binding, reference),
                    SynologySize.Thumb, timeout.Token);
                checks.Add(new(url, true));
            } catch (OperationCanceledException) when (!ct.IsCancellationRequested) {
                return Report("offline", "群晖响应较慢，检查未完成，请稍后再试。");
            } catch (SynologyException ex) when (ex.Expired) {
                return Report("reconnect", "群晖登录已失效，请在账号页重新登录原账号。");
            } catch (SynologyException ex) when (ex.Offline) {
                return Report("offline", "暂时无法连接群晖，请检查网络和 DSM 服务后再试。");
            } catch (CryptographicException) {
                checks.Add(new(url, false));
                return Report("unreadable", "无法解密照片引用，请检查站点备份中的数据保护密钥。");
            } catch (SynologyException) {
                checks.Add(new(url, false));
            }
        }
        return checks.Any(item => !item.Available)
            ? Report("unavailable", "部分照片无法显示，请检查原图、相册共享权限和索引状态，必要时重新选图。", ids.Length > limit)
            : Report("ok", "本批照片的缩略图均可访问。", ids.Length > limit);
    }
}
