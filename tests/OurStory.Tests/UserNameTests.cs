// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Services.Accounts;
using Xunit;

namespace OurStory.Tests;

public sealed class UserNameTests {
    private const string Password = "账号口令-123!";

    [Theory]
    [InlineData(UserRole.Boy, " 小明_A.1 ", "小明_A.1", "小明_a.1")]
    [InlineData(UserRole.Girl, "rose-秋@home", "rose-秋@home", "ROSE-秋@HOME")]
    public async Task RenameKeepsTheSameAccountAndOnlyInvalidatesItsSessions(
        UserRole role, string input, string name, string login) {
        await using var fixture = SqliteHarness.Create();
        var db = fixture.Db;
        var (boy, girl) = await fixture.SeedCoupleAsync();
        var id = role == UserRole.Boy ? boy : girl;
        var otherId = id == boy ? girl : boy;
        var me = await db.Users.SingleAsync(u => u.Id == id);
        me.PasswordHash = PasswordHasher.Hash(Password);
        me.SessionVersion = 3;
        var binding = new SynologyBinding { UserId = id, Account = "nas", ProtectedSession = "protected" };
        db.SynologyBindings.Add(binding);
        db.Moments.Add(new Moment { AuthorId = id, Title = "日记", Slug = "example" });
        await db.SaveChangesAsync();
        var users = new UserService(db);
        var before = await users.FindAsync(id);
        var partner = await users.FindAsync(otherId);

        Assert.Equal(ChangeUserNameResult.Success,
            await users.ChangeUserNameAsync(id, 3, Password, input));

        var after = await users.FindByNameAsync(name);
        Assert.NotNull(after);
        Assert.Equal(name, after.UserName);
        Assert.Equal(id, after.Id);
        Assert.Equal(role, after.Role);
        Assert.Equal(4, after.SessionVersion);
        Assert.Equal(before!.PasswordHash, after.PasswordHash);
        Assert.Equal(before.CoupleRelationshipId, after.CoupleRelationshipId);
        Assert.Equal(before.LastLoginAt, after.LastLoginAt);
        Assert.Equal(id, (await db.Moments.AsNoTracking().SingleAsync()).AuthorId);
        var kept = await db.SynologyBindings.AsNoTracking().SingleAsync();
        Assert.Equal(binding.Id, kept.Id);
        Assert.Equal(id, kept.UserId);
        Assert.Equal(binding.ProtectedSession, kept.ProtectedSession);
        var other = await users.FindAsync(otherId);
        Assert.Equal(partner!.UserName, other!.UserName);
        Assert.Equal(partner.SessionVersion, other.SessionVersion);
        Assert.Equal(partner.PasswordHash, other.PasswordHash);
        Assert.Null(await users.AuthenticateAsync(before.UserName, Password));
        var signedIn = await users.AuthenticateAsync(login, Password);
        Assert.Equal(after.Id, signedIn!.Id);
        Assert.Equal(after.SessionVersion, signedIn.SessionVersion);
        Assert.Equal(after.UserName, signedIn.UserName);
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("one two")]
    [InlineData("in\nvalid")]
    [InlineData("na\u0000me")]
    [InlineData("na\u200Bme")]
    [InlineData("na\u202Eme")]
    [InlineData("-h")]
    [InlineData("--reset-password")]
    [InlineData("012345678901234567890123456789012")]
    public async Task InvalidOrUnaddressableNameDoesNotRevokeSessions(string name) {
        await using var fixture = SqliteHarness.Create();
        var (id, _) = await fixture.SeedCoupleAsync();
        var users = new UserService(fixture.Db);
        Assert.Equal(ChangeUserNameResult.InvalidName, await users.ChangeUserNameAsync(id, 0, Password, name));
        var unchanged = await users.FindByNameAsync("boy");
        Assert.Equal(0, unchanged!.SessionVersion);
    }

    [Fact]
    public async Task RejectsWrongPasswordDuplicateAndCaseOnlyEditsWithoutChangingCredentials() {
        var errors = new List<string>();
        await using var fixture = SqliteHarness.Create(errors: errors);
        var (boy, _) = await fixture.SeedCoupleAsync();
        var users = new UserService(fixture.Db);
        await users.ResetPasswordAsync(boy, Password);
        Assert.Equal(ChangeUserNameResult.IncorrectPassword, await users.ChangeUserNameAsync(boy, 1, "wrong", "new"));
        Assert.Equal(ChangeUserNameResult.IncorrectPassword, await users.ChangeUserNameAsync(boy, 1, "", "new"));
        Assert.Equal(ChangeUserNameResult.Unchanged, await users.ChangeUserNameAsync(boy, 1, Password, " BoY "));
        Assert.Equal(ChangeUserNameResult.NameTaken, await users.ChangeUserNameAsync(boy, 1, Password, " GIRL "));
        Assert.Empty(errors);
        var unchanged = await users.AuthenticateAsync("boy", Password);
        Assert.Equal(1, unchanged!.SessionVersion);
        Assert.Equal("boy", unchanged.UserName);
    }

    [Fact]
    public async Task OldSessionsCannotRenameAfterAnotherDeviceOrMaintenanceChangedCredentials() {
        await using var fixture = SqliteHarness.Create();
        var (boy, girl) = await fixture.SeedCoupleAsync();
        var users = new UserService(fixture.Db);
        await using var secondDb = fixture.CreateContext();
        var otherDevice = new UserService(secondDb);
        await users.ResetPasswordAsync(boy, Password);
        await users.ResetPasswordAsync(girl, Password);
        const string newName = "01234567890123456789012345678901";
        Assert.Equal(ChangeUserNameResult.Success, await otherDevice.ChangeUserNameAsync(boy, 1, Password, newName));
        Assert.Equal(ChangeUserNameResult.StaleSession, await users.ChangeUserNameAsync(boy, 1, Password, "other"));
        Assert.Equal(ChangeUserNameResult.NameTaken, await users.ChangeUserNameAsync(girl, 1, Password, newName));
        await otherDevice.ResetPasswordAsync(boy, "reset-123");
        Assert.Equal(ChangeUserNameResult.StaleSession, await users.ChangeUserNameAsync(boy, 2, Password, "other"));
        Assert.False(await users.ChangePasswordAsync(boy, Password, "another-123"));
        Assert.True(await users.ChangePasswordAsync(boy, "reset-123", "another-123"));
        Assert.Equal(ChangeUserNameResult.StaleSession, await otherDevice.ChangeUserNameAsync(boy, 3, "reset-123", "other"));
        Assert.Equal(4, (await otherDevice.AuthenticateAsync(newName, "another-123"))!.SessionVersion);
        Assert.Null(await users.FindByNameAsync("other"));
    }
}
