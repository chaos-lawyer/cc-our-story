// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Models;
using OurStory.Data;
using OurStory.Services.Moments;
using OurStory.Services.Settings;
using OurStory.Services.Storage;
using System.Security.Cryptography;
using System.Text.Json;

namespace OurStory.Web.Infrastructure;

public sealed record GuestItem(string Title, string? Cover, string? Detail = null);
public sealed record VisitorInventory(string Version, int Locked, List<GuestItem> Diaries,
    List<GuestItem> Dates, List<GuestItem> Wishes, List<GuestItem> Files, int Comments);
public sealed record VisitorRequest(Guid Id, int Owner, string Version, DateTimeOffset Until);

// 只保存提议的版本和期限。两次确认之间，公开范围发生变化就需要重新预览。
public sealed class VisitorPreview(OurStoryDbContext db, StoragePaths paths, ISettingsService settings,
    Mailbox box, IMomentService moments) {
    private const string Pending = "home.guestRequest";
    public async Task<VisitorInventory> InventoryAsync(CancellationToken ct) {
        var entries = await db.Moments.AsNoTracking().Where(m => m.Status == MomentStatus.Published)
            .OrderBy(m => m.Id).Select(m => new { m.Id, m.UpdatedAt, Locked = m.Password != null && m.Password != "" }).ToListAsync(ct);
        var dates = await db.Anniversaries.AsNoTracking().Where(a => !a.IsPrivate)
            .OrderBy(a => a.Id).Select(a => new { a.Id, a.UpdatedAt, a.Title, a.CoverUrl }).ToListAsync(ct);
        var wishes = await db.ShopItems.AsNoTracking().Where(w => !w.IsPrivate && w.Status != ShopItemStatus.Withdrawn)
            .OrderBy(w => w.Id).Select(w => new { w.Id, w.UpdatedAt, w.Title }).ToListAsync(ct);
        var replies = await db.Comments.AsNoTracking().Where(c => c.IsApproved && c.Moment!.Status == MomentStatus.Published)
            .OrderBy(c => c.Id).Select(c => new { c.Id, c.Content, c.AuthorName }).ToListAsync(ct);
        var files = new DirectoryInfo(paths.UploadsRoot).EnumerateFiles("*", new EnumerationOptions {
            RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint
        }).Select(file => new { Name = Path.GetRelativePath(paths.UploadsRoot, file.FullName).Replace('\\', '/'),
            file.Length, file.LastWriteTimeUtc }).OrderBy(f => f.Name, StringComparer.Ordinal).ToList();
        var site = await settings.GetAsync(ct);
        var version = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {
            entries, dates, wishes, replies, files, site.BoyName, site.GirlName, site.BoyAvatar, site.GirlAvatar,
            site.HomeSentence, site.LoveStartedAt, site.BoySentence, site.GirlSentence, site.DailyNote, site.LoveLetters
        })));
        var cards = await moments.GetLatestAsync(entries.Count, MomentViewer.Anonymous, ct);
        return new VisitorInventory(version, entries.Count(e => e.Locked),
            cards.Select(c => new GuestItem(c.Title, Local(c.CoverUrl), c.IsLocked ? "需要单篇口令" : c.Excerpt)).ToList(),
            dates.Select(d => new GuestItem(d.Title, Local(d.CoverUrl))).ToList(),
            wishes.Select(w => new GuestItem(w.Title, null)).ToList(),
            files.Select(f => new GuestItem(f.Name, Local("/uploads/" + f.Name))).ToList(), replies.Count);
    }

    private static string? Local(string? url) =>
        url?.StartsWith("/uploads/", StringComparison.Ordinal) == true && ObjectKeyFactory.IsSafe(url[9..])
        && Path.GetExtension(url).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" ? url : null;

    public async Task<VisitorRequest?> CurrentAsync(string version, CancellationToken ct) {
        var raw = await settings.GetRawAsync(Pending, ct);
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var request = JsonSerializer.Deserialize<VisitorRequest>(raw);
        return request?.Version == version && request.Until > DateTimeOffset.UtcNow ? request : null;
    }

    public async Task<string> ApplyAsync(int me, bool close, string? version, Guid? proposal, CancellationToken ct) {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        string message;
        if (close) {
            await settings.SetRawAsync(SiteAccess.PrivacyKey, "true", ct);
            await settings.SetRawAsync(Pending, "", ct);
            message = "小窝已保持私密，开放申请已清除。";
        } else {
            if (!await SiteAccess.IsPrivateAsync(settings, ct)) return "访客访问已开启。";
            var inventory = await InventoryAsync(ct);
            var pending = await CurrentAsync(inventory.Version, ct);
            if (inventory.Version != version || pending?.Id != proposal)
                return "预览内容或申请已经变化，请重新查看后再决定。";
            if (await box.PartnerAsync(me, ct) is not int partner) return "需要两个有效账号才能开放访客访问。";
            if (pending == null) {
                var request = new VisitorRequest(Guid.NewGuid(), me, inventory.Version, DateTimeOffset.UtcNow.AddHours(24));
                await settings.SetRawAsync(Pending, JsonSerializer.Serialize(request), ct);
                message = "仍然私密。请对方在 24 小时内查看这里的预览，再确认是否开放。";
            } else if (pending.Owner == partner) {
                await settings.SetRawAsync(SiteAccess.PrivacyKey, "false", ct);
                await settings.SetRawAsync(Pending, "", ct);
                message = "双方已同意允许访客访问。任何一人都可以立即关闭。";
            } else return "已提交，等待对方确认。";
        }
        await tx.CommitAsync(ct);
        return message;
    }
}
