// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Services.Moments;
using System.Security.Cryptography;
using System.Text.Json;

namespace OurStory.Web.Synology;

public sealed record PhotoLocation(Guid ReferenceId, double Latitude, double Longitude);

public sealed partial class SynologyLibrary {
    /// <summary>仅供服务端对已获准展示的引用分组，不能用于授权或作为照片地址。</summary>
    public string? PhotoIdentity(SynologyBinding binding, SynologyReference reference) {
        if (reference.BindingId != binding.Id || reference.MomentId == null || reference.EditorDraftId != null ||
            !SameServer(binding)) return null;
        try {
            var photo = Decode(binding, reference);
            if (photo is not { Id: > 0 }) return null;
            // 同一账号的个人图库和自建相册可引用同一张照片。邀请相册按分享上下文隔离。
            var key = JsonSerializer.SerializeToUtf8Bytes(new { binding.Id, Item = photo.Id, photo.SharedContext });
            return Convert.ToHexString(SHA256.HashData(key));
        } catch (Exception ex) when (ex is CryptographicException or JsonException) {
            return null;
        }
    }

    /// <summary>只在原作者主动导入本篇日记的位置时调用。不遍历相册，不在浏览时补取。</summary>
    public async Task<IReadOnlyList<PhotoLocation>> PublishedLocationsAsync(int userId, int momentId, CancellationToken ct) {
        var published = db.Moments.AsNoTracking().Where(m => m.Id == momentId && m.AuthorId == userId &&
            m.Status == MomentStatus.Published && m.Author != null && m.Author.IsActive &&
            (m.Author.Role == UserRole.Boy || m.Author.Role == UserRole.Girl));
        var moment = await published.Select(m => new { m.ContentHtml, m.CoverUrl, m.UpdatedAt }).SingleOrDefaultAsync(ct);
        if (moment == null) return [];

        HashSet<Guid> ids;
        try {
            ids = SynologyPictures.References(moment.ContentHtml, moment.CoverUrl);
        } catch (PhotoSelectionException ex) {
            throw new SynologyException(ex.Message);
        }
        if (ids.Count == 0) return [];

        var binding = await CurrentAsync(userId, ct);
        var session = Session(binding);
        if (string.IsNullOrEmpty(session.UserId) || (binding.NasUserId != null && binding.NasUserId != session.UserId)) {
            throw new SynologyException("无法核实群晖账号，请先重新登录原账号。", expired: true);
        }

        // 取正文和封面与本篇已保存引用的交集，防止直接粘贴其他日记或私人副本中的照片地址。
        var allowed = db.SynologyReferences.AsNoTracking().Where(r => ids.Contains(r.Id) && r.MomentId == momentId &&
            r.EditorDraftId == null && r.BindingId == binding.Id && r.Binding.UserId == userId &&
            r.Binding.ProtectedSession == binding.ProtectedSession && published.Any(m => m.UpdatedAt == moment.UpdatedAt));
        var references = await allowed.ToListAsync(ct);
        var locations = new List<PhotoLocation>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try {
            foreach (var reference in references) {
                var photo = Decode(binding, reference);
                if (photo is not { Id: > 0 } || !string.IsNullOrEmpty(photo.SharedContext)) continue;
                var gps = await client.LocationAsync(session, photo, timeout.Token);
                // 等待 DSM 时可能已有撤回、解绑或修改。立即停止后续请求，也不返回已读的位置。
                if (!await allowed.AnyAsync(r => r.Id == reference.Id, timeout.Token)) {
                    throw new SynologyException("日记或群晖绑定已经改变，请刷新后重试。");
                }
                if (gps is { } point) locations.Add(new(reference.Id, point.Latitude, point.Longitude));
            }
        } catch (OperationCanceledException) when (!ct.IsCancellationRequested) {
            throw new SynologyException("读取照片位置超时，请稍后重试。", offline: true);
        } catch (Exception ex) when (ex is CryptographicException or JsonException) {
            throw new SynologyException("无法解密群晖照片引用，请检查站点数据保护密钥。");
        }
        return locations;
    }
}
