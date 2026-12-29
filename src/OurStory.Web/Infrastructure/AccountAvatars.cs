// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Configuration;
using OurStory.Core.Models;
using OurStory.Data;
using OurStory.Services.Settings;

namespace OurStory.Web.Infrastructure;

/// <summary>两个账号独立更换头像。数据目录仅存放重新编码的圆形图片，公开地址随每次保存更新。</summary>
public sealed class AccountAvatars(OurStoryDbContext db, ISettingsService settings, ConfigurationStore store,
    ILogger<AccountAvatars> logger) {
    private static readonly SemaphoreSlim Updates = new(1, 1);

    public async Task<string?> SaveAsync(int userId, byte[] crop, CancellationToken ct) {
        var owner = await OwnerAsync(userId, ct);
        if (owner is null) {
            return null;
        }

        var bytes = AvatarImages.EncodeAvatar(crop);
        var (role, key) = owner.Value;
        var id = Guid.NewGuid();
        var url = Address(role, id);
        var path = FilePath(role, id);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try {
            await File.WriteAllBytesAsync(path, bytes, ct);
            await ReplaceAsync(role, key, url, ct);
        } catch {
            Delete(path);
            throw;
        }
        return url;
    }

    public async Task<bool> SetLinkAsync(int userId, string url, CancellationToken ct) {
        var owner = await OwnerAsync(userId, ct);
        if (owner is null) {
            return false;
        }
        if (url.Length > 0 && !ValidLink(url)) {
            throw new InvalidDataException("请填写公开图片的 HTTP、HTTPS 地址或站内图片路径。");
        }
        await ReplaceAsync(owner.Value.Role, owner.Value.Key, url, ct);
        return true;
    }

    public async Task<byte[]?> ReadAsync(string role, Guid id, CancellationToken ct) {
        var key = role switch { "boy" => SettingKeys.BoyAvatar, "girl" => SettingKeys.GirlAvatar, _ => null };
        if (key is null || await settings.GetRawAsync(key, ct) != Address(role, id)) {
            return null;
        }
        try {
            return await File.ReadAllBytesAsync(FilePath(role, id), ct);
        } catch (IOException) {
            return null;
        }
    }

    private async Task<(string Role, string Key)?> OwnerAsync(int userId, CancellationToken ct) {
        var role = await db.Users.AsNoTracking().Where(u => u.Id == userId && u.IsActive)
            .Select(u => (UserRole?)u.Role).SingleOrDefaultAsync(ct);
        return role switch {
            UserRole.Boy => ("boy", SettingKeys.BoyAvatar),
            UserRole.Girl => ("girl", SettingKeys.GirlAvatar),
            _ => null
        };
    }

    private static bool ValidLink(string url) {
        if (url.Length > 500 || url.Any(char.IsControl) || url.Contains('\\') || url.StartsWith("//", StringComparison.Ordinal)) {
            return false;
        }

        if (!Uri.TryCreate(new Uri("https://site.invalid/"), url, out var address) ||
            !(url.StartsWith('/') || Uri.TryCreate(url, UriKind.Absolute, out _)) ||
            address.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(address.UserInfo)) {
            return false;
        }
        var path = Uri.UnescapeDataString(address.AbsolutePath);
        return !path.StartsWith("/private/", StringComparison.OrdinalIgnoreCase)
            && !path.StartsWith("/admin/", StringComparison.OrdinalIgnoreCase)
            && !path.StartsWith("/avatars/", StringComparison.OrdinalIgnoreCase);
    }

    private async Task ReplaceAsync(string role, string key, string url, CancellationToken ct) {
        await Updates.WaitAsync(ct);
        try {
            var previous = await settings.GetRawAsync(key, ct);
            await settings.SetRawAsync(key, url, ct);
            // 旧版允许手填任意图片地址。只清理本账号在本站生成的文件。
            if (previous != url && Guid.TryParseExact(Path.GetFileNameWithoutExtension(previous), "N", out var oldId)
                && previous == Address(role, oldId)) {
                Delete(FilePath(role, oldId));
            }
        } finally {
            Updates.Release();
        }
    }

    private void Delete(string path) {
        try {
            File.Delete(path);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            logger.LogWarning(ex, "清理已撤下的头像文件失败。");
        }
    }

    private static string Address(string role, Guid id) => $"/avatars/{role}/{id:N}.webp";
    private string FilePath(string role, Guid id) => Path.Combine(store.DataDirectory, "avatars", role, $"{id:N}.webp");
}
