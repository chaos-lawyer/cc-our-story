// Copyright (c) 2026 Keeleycenc.
// Licensed under the MIT License.
// See LICENSE file in the project root for full license information.

using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Data;
using System.Globalization;
using System.Text;

namespace OurStory.Services.Accounts;

internal class UserService(OurStoryDbContext db) : IUserService {
    public async Task<User?> AuthenticateAsync(string userName, string password, CancellationToken cancellationToken = default) {
        if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrEmpty(password)) {
            return null;
        }

        var user = await FindByNameAsync(userName, cancellationToken);

        if (user is null || !user.IsActive || !PasswordHasher.Verify(password, user.PasswordHash)) {
            return null;
        }

        var now = DateTimeOffset.UtcNow;
        var updated = await CurrentAccount(user).ExecuteUpdateAsync(
            update => update.SetProperty(item => item.LastLoginAt, now), cancellationToken);
        if (updated == 0) {
            return null;
        }

        user.LastLoginAt = now;
        return user;
    }

    public Task<User?> FindAsync(int id, CancellationToken cancellationToken = default) =>
        db.Users.AsNoTracking().FirstOrDefaultAsync(user => user.Id == id, cancellationToken);

    public Task<User?> FindByNameAsync(string userName, CancellationToken cancellationToken = default) {
        // 和登录名唯一索引共用 SQLite 的 NOCASE 规则。
        var normalized = (userName ?? string.Empty).Trim();
        return db.Users.AsNoTracking().FirstOrDefaultAsync(user => user.UserName == normalized, cancellationToken);
    }

    public async Task<IReadOnlyList<User>> ListAsync(CancellationToken cancellationToken = default) =>
        await db.Users.AsNoTracking().OrderBy(user => user.Id).ToListAsync(cancellationToken);

    public async Task<ChangeUserNameResult> ChangeUserNameAsync(int id, int sessionVersion, string currentPassword,
        string newUserName, CancellationToken cancellationToken = default) {
        var name = newUserName?.Trim() ?? string.Empty;
        if (!IsValidUserName(name)) {
            return ChangeUserNameResult.InvalidName;
        }

        var user = await FindAsync(id, cancellationToken);
        if (user is null || !user.IsActive || user.SessionVersion != sessionVersion) {
            return ChangeUserNameResult.StaleSession;
        }
        if (!PasswordHasher.Verify(currentPassword, user.PasswordHash)) {
            return ChangeUserNameResult.IncorrectPassword;
        }

        // SQLite 在同一个写语句中检查占用并改名。现名也算占用，避免只改大小写就退出所有设备。
        var updated = await CurrentAccount(user)
            .Where(_ => !db.Users.Any(owner => owner.UserName == name))
            .ExecuteUpdateAsync(update => update
                .SetProperty(item => item.UserName, name)
                .SetProperty(item => item.SessionVersion, item => item.SessionVersion + 1), cancellationToken);
        if (updated == 1) {
            return ChangeUserNameResult.Success;
        }

        var owner = await FindByNameAsync(name, cancellationToken);
        if (owner is null || (owner.Id == id && owner.SessionVersion != sessionVersion)) {
            return ChangeUserNameResult.StaleSession;
        }
        return owner.Id == id ? ChangeUserNameResult.Unchanged : ChangeUserNameResult.NameTaken;
    }

    private static bool IsValidUserName(string name) {
        // 命令行重置口令时会把连字符开头的参数识别为开关。
        if (name.Length is < 1 or > 32 || name.StartsWith('-')) {
            return false;
        }
        foreach (var rune in name.EnumerateRunes()) {
            if (Rune.IsWhiteSpace(rune) || Rune.IsControl(rune) || rune == Rune.ReplacementChar ||
                Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format) {
                return false;
            }
        }
        return true;
    }

    // 口令校验期间若凭据已变，拒绝用旧快照签发登录或覆盖新的凭据。
    private IQueryable<User> CurrentAccount(User user) => db.Users.Where(item =>
        item.Id == user.Id && item.IsActive && item.SessionVersion == user.SessionVersion);

    public async Task<bool> ChangePasswordAsync(int id, string currentPassword, string newPassword, CancellationToken cancellationToken = default) {
        var user = await FindAsync(id, cancellationToken);
        if (user is null || !user.IsActive || !PasswordHasher.Verify(currentPassword, user.PasswordHash)) {
            return false;
        }

        return await SetPasswordAsync(CurrentAccount(user), newPassword, cancellationToken) == 1;
    }

    public async Task ResetPasswordAsync(int id, string newPassword, CancellationToken cancellationToken = default) {
        _ = await SetPasswordAsync(db.Users.Where(user => user.Id == id), newPassword, cancellationToken);
    }

    private static Task<int> SetPasswordAsync(IQueryable<User> account, string password, CancellationToken cancellationToken) {
        var hash = PasswordHasher.Hash(password);
        return account.ExecuteUpdateAsync(update => update
            .SetProperty(user => user.PasswordHash, hash)
            .SetProperty(user => user.SessionVersion, user => user.SessionVersion + 1), cancellationToken);
    }

    public Task<User?> FindByRoleAsync(UserRole role, CancellationToken cancellationToken = default) => 
        db.Users.AsNoTracking().FirstOrDefaultAsync(user => user.Role == role, cancellationToken);
}
