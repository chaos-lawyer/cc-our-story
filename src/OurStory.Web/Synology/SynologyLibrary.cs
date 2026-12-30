// Licensed under the MIT License.
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Core.Time;
using OurStory.Data;
using OurStory.Services.Moments;
using OurStory.Web.Infrastructure;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OurStory.Web.Synology;

public sealed record PhotoUploadResponse(PhotoChoice? Item, string Message, bool Partial, bool Duplicate = false);
public sealed record UploadAlbumPage(IReadOnlyList<SynologyAlbum> Items, bool HasMore, int? NextOffset,
    long? DefaultAlbumId, string Scope);
public sealed record BindingStatus(string? Account, string? Warning = null, bool Paused = false,
    int PhotoCount = 0, int MomentCount = 0, string? ForgetToken = null, int VideoCount = 0);
public sealed record PickerState(int User, string? Account, string? Scope, string? Warning);
public sealed record PhotoChoice(string Id, string Name, string Token, string ThumbUrl);

/// <summary>只把短期选图凭据交给编辑器。日记里的随机引用与 NAS 账号、相册和文件名无关。</summary>
public sealed partial class SynologyLibrary(
    OurStoryDbContext db,
    ISynologyPhotosClient client,
    ISynologyUploadClient uploads,
    IDataProtectionProvider protection,
    SynologyOptions options,
    SiteClock clock,
    SynologyReadGate gate,
    SynologyUploadReceipts receipts) {
    private const int PageSize = 48;

    public Task<bool> IsActiveAsync(int userId, CancellationToken ct) =>
        db.Users.AnyAsync(x => x.Id == userId && x.IsActive && (x.Role == UserRole.Boy || x.Role == UserRole.Girl), ct);

    // 这里只读站内绑定，不探测 NAS 或签发删除凭据。重新登录后旧的上传确认不再有效。
    public async Task<PickerState> PickerStateAsync(int userId, CancellationToken ct) {
        var binding = await db.SynologyBindings.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == userId, ct);
        if (binding is null) return new(userId, null, null, "尚未绑定群晖账号，请先绑定后再选图。");
        if (!SameServer(binding)) return new(userId, binding.Account, null, "群晖地址已变更，请先检查原绑定。");
        if (string.IsNullOrEmpty(binding.ProtectedSession)) return new(userId, binding.Account, null, "群晖访问已暂停，请用原账号重新登录。");
        return new(userId, binding.Account, SessionKey(binding), null);
    }

    public async Task<BindingStatus> StatusAsync(int userId, CancellationToken ct, bool probe = true) {
        var binding = await db.SynologyBindings.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == userId, ct);
        if (binding is null) {
            return new(null);
        }

        var paused = binding.ProtectedSession.Length == 0;
        string? warning = null;
        if (!SameServer(binding)) {
            warning = "群晖地址已更换，请恢复原服务器地址后再登录。更换服务器须先彻底删除原绑定。";
        } else if (paused) {
            warning = "访问已暂停，使用同一账号重新登录可恢复照片。";
        } else if (probe) {
            try {
                _ = await client.AlbumsAsync(Session(binding), false, 0, 1, ct);
            } catch (SynologyException ex) {
                warning = ex.Message;
            }
        }
        var (photos, moments, videos) = await ImpactAsync(binding, ct);
        var token = ForgetProtector(binding).Protect($"{photos}/{moments}/{videos}", TimeSpan.FromMinutes(15));
        return new(binding.Account, warning, paused, photos, moments, token, videos);
    }

    private async Task<(int Photos, int Moments, int Videos)> ImpactAsync(SynologyBinding binding, CancellationToken ct) {
        var refs = db.SynologyReferences.Where(x => x.BindingId == binding.Id);
        var photos = await refs.CountAsync(ct);
        var moments = await refs.Where(x => x.MomentId.HasValue).Select(x => x.MomentId).Distinct().CountAsync(ct);
        return (photos, moments, await db.SynologyVideos.CountAsync(v => v.BindingId == binding.Id, ct));
    }

    public async Task ConnectAsync(int userId, string account, string password, string? otp, CancellationToken ct) {
        using var lease = await receipts.EnterAsync(userId, ct);
        var binding = await db.SynologyBindings.SingleOrDefaultAsync(x => x.UserId == userId, ct);
        if (binding is not null && (!SameServer(binding) || !account.Equals(binding.Account, StringComparison.OrdinalIgnoreCase))) {
            throw new SynologyException("请使用原群晖服务器和账号登录。若需更换，须先彻底删除原绑定。");
        }

        var session = await client.LoginAsync(account, password, otp, ct);
        SynologySession? oldSession = null;
        try {
            if (string.IsNullOrWhiteSpace(session.UserId)) {
                throw new SynologyException("无法核实群晖用户标识，请检查 Photos 权限。");
            }
            if (binding is null) {
                binding = new SynologyBinding { UserId = userId, Server = options.Server!.AbsoluteUri, Account = account };
                db.SynologyBindings.Add(binding);
            } else {
                oldSession = TrySession(binding);
                if ((binding.NasUserId ?? oldSession?.UserId) != session.UserId) {
                    throw new SynologyException("群晖用户标识发生变化，不能沿用原来的照片引用。");
                }
            }

            binding.NasUserId = session.UserId;
            binding.ProtectedSession = Protector(binding, "session").Protect(JsonSerializer.Serialize(session));
            await db.SaveChangesAsync(ct);
        } catch {
            await CloseAsync(session);
            throw;
        }

        if (oldSession is not null && oldSession.Sid != session.Sid) {
            await CloseAsync(oldSession);
        }
    }

    public async Task UnbindAsync(int userId, CancellationToken ct) {
        using var lease = await receipts.EnterAsync(userId, ct);
        var binding = await db.SynologyBindings.SingleOrDefaultAsync(x => x.UserId == userId, ct);
        if (binding is null || binding.ProtectedSession.Length == 0) {
            return;
        }

        // 只注销登录。保留绑定编号和经过核实的 NAS 用户标识，恢复时逐项比对。
        var session = TrySession(binding);
        binding.NasUserId ??= session?.UserId;
        binding.ProtectedSession = string.Empty;
        await db.SaveChangesAsync(ct);
        if (SameServer(binding) && session is not null) {
            await CloseAsync(session);
        }
    }

    private ITimeLimitedDataProtector ForgetProtector(SynologyBinding binding) =>
        Protector(binding, "forget." + SessionKey(binding)).ToTimeLimitedDataProtector();

    // 再次登录、暂停或引用数量变化后，旧页面不能代替用户确认当前绑定的删除。
    public async Task ForgetAsync(int userId, string? token, CancellationToken ct) {
        using var lease = await receipts.EnterAsync(userId, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var binding = await db.SynologyBindings.SingleOrDefaultAsync(x => x.UserId == userId, ct);
        if (binding is null) {
            return;
        }
        var (photos, moments, videos) = await ImpactAsync(binding, ct);
        string? confirmed = null;
        try {
            if (!string.IsNullOrWhiteSpace(token) && token.Length < 2048) {
                confirmed = ForgetProtector(binding).Unprotect(token);
            }
        } catch (CryptographicException) {
            // 对过期、伪造和其他账号的确认一律要求重新查看影响范围。
        }
        if (confirmed != $"{photos}/{moments}/{videos}") {
            throw new SynologyException("删除确认已失效或引用数量已变化，请刷新页面并重新确认。");
        }
        db.SynologyBindings.Remove(binding);
        await db.SaveChangesAsync(ct);
        receipts.Delete(binding.Id);
        await transaction.CommitAsync(ct);
        if (SameServer(binding) && TrySession(binding) is { } session) {
            await CloseAsync(session);
        }
    }

    public async Task<SynologyPage<SynologyAlbum>> AlbumsAsync(int userId, bool shared, int offset, CancellationToken ct) {
        var binding = await CurrentAsync(userId, ct);
        return await client.AlbumsAsync(Session(binding), shared, offset, PageSize, ct);
    }

    public async Task<SynologyPage<PhotoChoice>> PhotosAsync(int userId, long? albumId, int offset, CancellationToken ct, DateOnly? date = null) {
        var binding = await CurrentAsync(userId, ct);
        var page = await client.PhotosAsync(Session(binding), albumId, offset, PageSize, ct, date);
        return new(page.Items.Select(photo => ToChoice(binding, photo)).ToArray(), page.HasMore, page.NextOffset);
    }

    private PhotoChoice ToChoice(SynologyBinding binding, SynologyPhoto photo) {
        var picker = Picker(binding);
        var token = picker.Protect(JsonSerializer.Serialize(photo), TimeSpan.FromHours(2));
        return new(PhotoIdentity(binding.Id, photo), photo.Name,
            token, "/admin/synology?handler=Thumb&token=" + token);
    }

    public async Task<UploadAlbumPage> UploadAlbumsAsync(int userId, int offset, CancellationToken ct, bool diary = false) {
        var binding = await CurrentAsync(userId, ct);
        var session = Session(binding);
        var page = await uploads.UploadAlbumsAsync(session, offset, PageSize, ct);
        var items = page.Items;
        var preferred = diary ? binding.DefaultUploadAlbumId : null;
        // 默认相册可能在后面的分页。只按编号额外查一次，不改变群晖的翻页偏移。
        if (offset == 0 && preferred is long id && !items.Any(x => x.Id == id)) {
            try {
                if (await uploads.UploadAlbumAsync(session, id, ct) is { } album) {
                    items = [album, .. items];
                }
            } catch (SynologyException error) when (!error.Expired) {
                // 相册已删除或暂时无法验证。保留默认编号，让用户明确改选后再上传。
            }
        }
        return new(items, page.HasMore, page.NextOffset, preferred, SessionKey(binding));
    }

    public async Task SetDefaultAlbumAsync(int userId, long? albumId, string? scope, CancellationToken ct) {
        using var lease = await receipts.EnterAsync(userId, ct);
        var binding = await CurrentAsync(userId, ct, tracking: true);
        if (scope != SessionKey(binding)) {
            throw new SynologyException("绑定发生变化，请重新确认上传目标。", true);
        }
        if (albumId is long id && (id <= 0 || await uploads.UploadAlbumAsync(Session(binding), id, ct) is null)) {
            throw new SynologyException("只能选择自己未共享的手动相册，请刷新相册后重选。");
        }
        binding.DefaultUploadAlbumId = albumId;
        await db.SaveChangesAsync(ct);
    }

    public async Task<PhotoUploadResponse> UploadAsync(int userId, byte[] bytes, long? albumId, CancellationToken ct, string? expectedScope = null) {
        using var lease = await receipts.EnterAsync(userId, ct);
        var binding = await CurrentAsync(userId, ct);
        if (expectedScope != null && expectedScope != SessionKey(binding)) {
            throw new SynologyException("绑定发生变化，请重新确认上传目标。", true);
        }
        if (albumId is <= 0) {
            throw new SynologyException("请选择自己的私人相册。");
        }

        var extension = AvatarImages.OriginalExtension(bytes);
        var now = clock.LocalNow;
        var fileName = FormattableString.Invariant($"OurStory-{now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.{extension}");
        var (result, duplicate) = await receipts.UploadAsync(uploads, binding.Id, Session(binding), fileName,
            bytes, albumId, DateOnly.FromDateTime(now), ct);
        var message = result.Warning ?? (result.Photo is null
            ? "原图已上传到我的群晖，索引完成后可在个人空间选取。"
            : albumId.HasValue ? "原图已上传并加入所选相册。" : "原图已上传到我的群晖。");
        return new(result.Photo is null ? null : ToChoice(binding, result.Photo), message, !duplicate && result.Warning is not null, duplicate);
    }

    public Task<SynologyImage> PreviewAsync(int userId, string token, CancellationToken ct) =>
        PickerImageAsync(userId, token, SynologySize.Preview, ct);

    public Task<SynologyImage> ThumbAsync(int userId, string token, CancellationToken ct) =>
        PickerImageAsync(userId, token, SynologySize.Thumb, ct);

    private async Task<SynologyImage> PickerImageAsync(int userId, string token, SynologySize size, CancellationToken ct) {
        var binding = await CurrentAsync(userId, ct);
        var result = await gate.ReadAsync(client, binding.Id, Session(binding), Choice(binding, token), size, ct, picker: true);
        if (!await db.SynologyBindings.AnyAsync(x => x.Id == binding.Id && x.ProtectedSession == binding.ProtectedSession, ct)) {
            result.Dispose();
            throw new SynologyException("绑定状态已变化，请刷新后重新选择。", true);
        }
        return result;
    }

    public async Task<string[]> SelectAsync(int userId, string[] tokens, CancellationToken ct) {
        if (tokens.Length is < 1 or > 30 || tokens.Any(string.IsNullOrWhiteSpace)) {
            throw new SynologyException("每次请选择 1 至 30 张照片。");
        }

        var binding = await CurrentAsync(userId, ct);
        var photos = tokens.Select(token => Choice(binding, token)).ToArray();
        var cutoff = DateTimeOffset.UtcNow - SynologyPictures.PendingLifetime;
        var abandoned = await db.SynologyReferences
            .Where(x => x.BindingId == binding.Id && x.MomentId == null && x.EditorDraftId == null && x.CreatedAt < cutoff).ToListAsync(ct);
        db.SynologyReferences.RemoveRange(abandoned);

        var urls = new List<string>(photos.Length);
        foreach (var photo in photos) {
            var reference = new SynologyReference { BindingId = binding.Id };
            reference.ProtectedPhoto = Protector(binding, reference.Id.ToString("N")).Protect(JsonSerializer.Serialize(photo));
            db.SynologyReferences.Add(reference);
            urls.Add(SynologyPictures.Url(reference.Id));
        }

        await db.SaveChangesAsync(ct);
        return [.. urls];
    }

    // 每个规格都从当前的日记状态和配对关系判断授权。读图使用选图者的 DSM 会话。
    public async Task<SynologyImage?> ReadAsync(int viewerId, Guid id, SynologySize size, CancellationToken ct, Action<string>? issue = null) {
        var cutoff = DateTimeOffset.UtcNow - SynologyPictures.PendingLifetime;
        var allowed = db.SynologyReferences.AsNoTracking()
            .Where(x => x.Id == id && (x.MomentId == null || x.Moment!.Status != MomentStatus.Trashed) &&
                (x.MomentId != null || x.EditorDraftId != null || x.CreatedAt >= cutoff))
            .Where(x => (x.Binding.UserId == viewerId && db.Users.Any(u => u.Id == viewerId && u.IsActive && u.Role != UserRole.Guest)) ||
                (x.Moment != null && x.Moment.Status == MomentStatus.Published &&
                 x.Moment.AuthorId == x.Binding.UserId && x.Moment.Author!.IsActive &&
                 x.Moment.Author.CoupleRelationshipId != null && x.Moment.Author.CoupleRelationship!.IsActive &&
                 db.Users.Any(u => u.Id == viewerId && u.IsActive && u.Role != UserRole.Guest && u.Role != x.Moment.Author.Role &&
                     u.CoupleRelationshipId == x.Moment.Author.CoupleRelationshipId)));
        var reference = await allowed.Include(x => x.Binding).SingleOrDefaultAsync(ct);
        if (reference is null || !SameServer(reference.Binding)) {
            return null;
        }

        if (string.IsNullOrEmpty(reference.Binding.ProtectedSession)) {
            issue?.Invoke("paused");
            return null;
        }
        var session = Session(reference.Binding);
        var photo = Decode(reference.Binding, reference);
        // 查看器已持有正确的预览图。原图不可用时由它保留预览并提示，避免再取一次相同的大预览。
        SynologyImage image;
        try {
            image = await gate.ReadAsync(client, reference.BindingId, session, photo, size, ct);
        } catch (SynologyException error) {
            var extension = Path.GetExtension(photo.Name).ToUpperInvariant();
            if (error.Denied) issue?.Invoke("denied");
            else if (error.Expired) issue?.Invoke("expired");
            else if (!error.Offline && size == SynologySize.Original && extension is ".HEIC" or ".HEIF") issue?.Invoke("heic");
            throw;
        }
        try {
            // 请求可能等待并发名额或慢速 NAS。收到文件头后再次检查，避免等待期间撤回的照片被送出。
            if (await allowed.AnyAsync(x => x.Binding.ProtectedSession == reference.Binding.ProtectedSession, ct)) {
                return image;
            }
        } catch {
            image.Dispose();
            throw;
        }
        image.Dispose();
        return null;
    }

    private SynologyPhoto Decode(SynologyBinding binding, SynologyReference reference) =>
        JsonSerializer.Deserialize<SynologyPhoto>(Protector(binding, reference.Id.ToString("N")).Unprotect(reference.ProtectedPhoto))!;

    private bool SameServer(SynologyBinding binding) => binding.Server == options.Server?.AbsoluteUri;

    private async Task<SynologyBinding> CurrentAsync(int userId, CancellationToken ct, bool tracking = false) {
        var bindings = tracking ? db.SynologyBindings : db.SynologyBindings.AsNoTracking();
        var binding = await bindings.SingleOrDefaultAsync(x => x.UserId == userId, ct);
        if (binding is null || !SameServer(binding)) {
            throw new SynologyException("请先在账号页绑定当前群晖服务器。", true);
        }
        if (binding.ProtectedSession.Length == 0) {
            throw new SynologyException("群晖访问已暂停，请在账号页使用原账号重新登录。", true);
        }

        return binding;
    }

    private IDataProtector Protector(SynologyBinding binding, string purpose) =>
        protection.CreateProtector("OurStory.Synology.v1", binding.Server, binding.Id.ToString("N"), purpose);

    private static string SessionKey(SynologyBinding binding) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(binding.ProtectedSession)));

    private ITimeLimitedDataProtector Picker(SynologyBinding binding) =>
        Protector(binding, "picker." + SessionKey(binding)).ToTimeLimitedDataProtector();

    private SynologyPhoto Choice(SynologyBinding binding, string token) {
        try {
            var json = Picker(binding).Unprotect(token);
            return JsonSerializer.Deserialize<SynologyPhoto>(json)!;
        } catch (CryptographicException) {
            throw new SynologyException("选图凭据无效或已过期，请重新选择。");
        }
    }

    private SynologySession Session(SynologyBinding binding) =>
        TrySession(binding) ?? throw new SynologyException("请在账号页重新登录群晖。", true);

    private SynologySession? TrySession(SynologyBinding binding) {
        if (binding.ProtectedSession.Length == 0) {
            return null;
        }
        try {
            return JsonSerializer.Deserialize<SynologySession>(Protector(binding, "session").Unprotect(binding.ProtectedSession));
        } catch (CryptographicException) {
            return null;
        }
    }

    private async Task CloseAsync(SynologySession session) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try {
            await client.LogoutAsync(session, timeout.Token);
        } catch (Exception ex) when (ex is SynologyException or HttpRequestException or OperationCanceledException) {
            // 网站已撤回旧会话，DSM 离线时等它自行到期。
        }
    }
}
