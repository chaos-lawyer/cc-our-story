// Licensed under the MIT License.
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using System.Security.Cryptography;
using System.Text.Json;

namespace OurStory.Web.Synology;

public sealed record VideoChoice(string Token, string Name, long Bytes, bool Added);
public sealed record StoryVideo(Guid Id, bool Mine, bool Available, DateTimeOffset CreatedAt);

public sealed partial class SynologyLibrary {
    public const int VideoPageSize = 12;
    private ISynologyVideoClient VideoClient => client as ISynologyVideoClient ??
        throw new SynologyException("请检查 Synology Photos 的视频支持。");

    private IQueryable<StoryCollection> VideoCollections(int userId) =>
        db.StoryCollections.AsNoTracking().Where(c => db.Users.Any(u =>
            u.Id == userId && u.IsActive && (u.Role == UserRole.Boy || u.Role == UserRole.Girl) &&
            u.CoupleRelationshipId == c.RelationshipId && u.CoupleRelationship!.IsActive));

    public Task<string?> VideoCollectionAsync(int userId, int collectionId, CancellationToken ct) =>
        VideoCollections(userId).Where(c => c.Id == collectionId).Select(c => c.Title).SingleOrDefaultAsync(ct);

    private IQueryable<SynologyVideoReference> VisibleVideos(int userId) {
        var collections = VideoCollections(userId);
        return db.SynologyVideos.AsNoTracking().Where(v =>
            collections.Any(c => c.Id == v.CollectionId) && db.Users.Any(u => u.Id == v.Binding.UserId && u.IsActive &&
                (u.Role == UserRole.Boy || u.Role == UserRole.Girl) && u.CoupleRelationshipId == v.Collection.RelationshipId));
    }

    public async Task<IReadOnlyList<StoryVideo>> StoryVideosAsync(int userId, int collectionId, CancellationToken ct) {
        var server = options.Server?.AbsoluteUri;
        return await VisibleVideos(userId).Where(v => v.CollectionId == collectionId)
            .OrderByDescending(v => v.CreatedAt).ThenBy(v => v.Id)
            .Select(v => new StoryVideo(v.Id, v.Binding.UserId == userId,
                v.Binding.Server == server && v.Binding.ProtectedSession != "", v.CreatedAt))
            .ToListAsync(ct);
    }

    private ITimeLimitedDataProtector VideoPicker(SynologyBinding binding, int collectionId) =>
        Protector(binding, $"video-picker.{collectionId}.{SessionKey(binding)}").ToTimeLimitedDataProtector();

    private IDataProtector VideoKey(SynologyBinding binding, SynologyVideoReference row) =>
        Protector(binding, $"story-video.{row.CollectionId}.{row.Id:N}");

    private PersonalVideo DecodeChoice(SynologyBinding binding, int collectionId, string token) {
        if (token.Length is > 0 and <= 8192) {
            try {
                var data = VideoPicker(binding, collectionId).Unprotect(token);
                if (JsonSerializer.Deserialize<PersonalVideo>(data) is { } video) return video;
            } catch (Exception ex) when (ex is CryptographicException or JsonException) {
                // 会话、账号、故事集任一变化都必须重新选择。
            }
        }
        throw new SynologyException("选片已过期，请刷新后重新选择。");
    }

    private async Task<bool> StillBoundAsync(SynologyBinding binding, int collectionId, CancellationToken ct) =>
        await VideoCollections(binding.UserId).AnyAsync(c => c.Id == collectionId &&
            db.SynologyBindings.Any(b => b.Id == binding.Id && b.UserId == binding.UserId &&
                b.ProtectedSession == binding.ProtectedSession && b.Server == binding.Server), ct);

    public async Task<SynologyPage<VideoChoice>> VideoChoicesAsync(int userId, int collectionId, int offset, CancellationToken ct) {
        if (!await VideoCollections(userId).AnyAsync(c => c.Id == collectionId, ct))
            throw new SynologyException("无法访问这个故事集。");
        var binding = await CurrentAsync(userId, ct);
        var page = await VideoClient.VideosAsync(Session(binding), offset, VideoPageSize, ct);
        if (!await StillBoundAsync(binding, collectionId, ct)) throw new SynologyException("绑定已变化，请刷新。");
        var existing = await db.SynologyVideos.Where(v => v.CollectionId == collectionId && v.BindingId == binding.Id)
            .Select(v => v.SourceKey).ToHashSetAsync(ct);
        var key = VideoPicker(binding, collectionId);
        return new(page.Items.Select(video => new VideoChoice(
            key.Protect(JsonSerializer.Serialize(video), TimeSpan.FromMinutes(20)),
            video.Photo.Name, video.Bytes, existing.Contains(PhotoIdentity(binding.Id, video.Photo)))).ToArray(),
            page.HasMore, page.NextOffset);
    }

    public async Task<SynologyImage?> ChoicePosterAsync(int userId, int collectionId, string token, CancellationToken ct) {
        var binding = await CurrentAsync(userId, ct);
        var video = DecodeChoice(binding, collectionId, token);
        if (!await StillBoundAsync(binding, collectionId, ct)) return null;
        var session = Session(binding);
        await VideoClient.VerifyVideoAsync(session, video, ct);
        var image = await gate.ReadAsync(client, binding.Id, session, video.Photo, SynologySize.Thumb, ct, picker: true);
        return await StillBoundAsync(binding, collectionId, ct) ? image : null;
    }

    public async Task<bool> PublishVideoAsync(int userId, int collectionId, string token, CancellationToken ct) {
        var binding = await CurrentAsync(userId, ct);
        var video = DecodeChoice(binding, collectionId, token);
        if (!await StillBoundAsync(binding, collectionId, ct)) throw new SynologyException("无法访问这个故事集。");
        await VideoClient.VerifyVideoAsync(Session(binding), video, ct);
        var source = PhotoIdentity(binding.Id, video.Photo);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await StillBoundAsync(binding, collectionId, ct)) throw new SynologyException("绑定已变化，请刷新。");
        if (await db.SynologyVideos.AnyAsync(v =>
            v.CollectionId == collectionId && v.BindingId == binding.Id && v.SourceKey == source, ct)) return false;
        var row = new SynologyVideoReference { CollectionId = collectionId, BindingId = binding.Id, SourceKey = source };
        row.ProtectedVideo = VideoKey(binding, row).Protect(JsonSerializer.Serialize(video));
        db.SynologyVideos.Add(row);
        await db.SaveChangesAsync(ct);
        await BumpCollectionAsync(collectionId, ct);
        await tx.CommitAsync(ct);
        return true;
    }

    // 让旧页面上的删除确认失效，避免误删对方刚加进来的内容。
    private Task<int> BumpCollectionAsync(int collectionId, CancellationToken ct) =>
        db.StoryCollections.Where(c => c.Id == collectionId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Version, c => c.Version + 1), ct);

    public async Task<bool> RemoveVideoAsync(int userId, int collectionId, Guid id, CancellationToken ct) {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var removed = await VisibleVideos(userId)
            .Where(v => v.Id == id && v.CollectionId == collectionId && v.Binding.UserId == userId).ExecuteDeleteAsync(ct);
        if (removed == 0) return false;
        await BumpCollectionAsync(collectionId, ct);
        await tx.CommitAsync(ct);
        return true;
    }

    public async Task<IResult> ReadVideoAsync(int userId, Guid id, bool poster, CancellationToken ct) {
        var allowed = VisibleVideos(userId).Where(v => v.Id == id && v.Binding.ProtectedSession != "");
        var row = await allowed.Include(v => v.Binding).SingleOrDefaultAsync(ct);
        if (row == null || !SameServer(row.Binding)) return Results.NotFound();
        var session = Session(row.Binding);
        var video = JsonSerializer.Deserialize<PersonalVideo>(VideoKey(row.Binding, row).Unprotect(row.ProtectedVideo));
        if (video == null) return Results.NotFound();
        Task<bool> Active(CancellationToken token) => allowed.AnyAsync(v =>
            v.Binding.ProtectedSession == row.Binding.ProtectedSession && v.ProtectedVideo == row.ProtectedVideo, token);
        await VideoClient.VerifyVideoAsync(session, video, ct);
        if (poster) {
            var image = await gate.ReadAsync(client, row.BindingId, session, video.Photo, SynologySize.Thumb, ct);
            return await Active(ct) ? image : Results.NotFound();
        }
        if (!await Active(ct)) return Results.NotFound();
        return new VideoStreamResult(VideoClient, session, video, Active);
    }
}
