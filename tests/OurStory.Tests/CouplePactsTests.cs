// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core;
using OurStory.Core.Entities;
using OurStory.Core.Models;
using OurStory.Web.Infrastructure;
using Xunit;

namespace OurStory.Tests;

public sealed class CouplePactsTests {
    private static readonly PactInput Original = new("conflict", "留一点时间", "生气时允许冷静", "都需要喘口气");
    private static readonly PactInput Edited = new("日常生活", "一起商量", "等准备好了再谈", "希望听到你的想法");

    private static Task<PactChange> Send(CouplePacts service, int me, int id, int version, string action,
        PactInput? input = null, string? note = null) => service.ChangeAsync(me, id, version, action, input, note, default);

    [Fact]
    public async Task BothMustSignTheSameDraftAndEveryRevisionRetainsItsTwoOriginalSignatures() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var names = new SiteSettings { BoyName = "小熊", GirlName = "小兔" };
        var svc = new CouplePacts(h.Db, new SettingsStub(names));
        Assert.Empty(await svc.RowsAsync(a, default));
        var created = await Send(svc, a, 0, 0, "propose", Original);
        var id = created.Id!.Value;
        Assert.True(created.Saved);
        Assert.Equal(b, created.PartnerId);
        Assert.False((await Send(svc, a, id, 1, "sign")).Saved);
        Assert.False((await Send(svc, b, 0, 0, "propose", Original)).Saved);
        Assert.Equal(0, await svc.PendingCountAsync(a, default));
        Assert.Equal(1, await svc.PendingCountAsync(b, default));
        var proposal = Assert.Single(await svc.RowsAsync(b, default));
        Assert.True(proposal.NeedsMe(b));
        Assert.False(proposal.Active);
        Assert.Null(await svc.ActiveAsync(a, id, 0, default));

        Assert.True((await Send(svc, b, id, 1, "comment", note: " 我想试试 ")).Saved);
        Assert.Equal("我想试试", Assert.Single((await svc.FindAsync(a, id, default))!.Pending!.Comments).Body);
        names.BoyName = "熊熊";
        names.GirlName = "兔兔";
        Assert.False((await Send(svc, b, id, 1, "sign")).Saved);
        Assert.True((await Send(svc, b, id, 2, "sign")).Saved);
        Assert.Empty(h.Db.PactComments);
        var original = (await svc.ActiveAsync(b, id, 0, default))!;
        Assert.Equal("小熊", original.ProposerName);
        Assert.Equal("兔兔", original.PartnerName);
        Assert.NotNull(original.CoSignedAt);
        Assert.Equal(1, original.Number);
        Assert.False((await Send(svc, b, id, 3, "sign")).Saved);
        Assert.True((await Send(svc, a, id, 3, "revise", Edited)).Saved);
        Assert.Equal(original.Id, (await svc.ActiveAsync(a, id, original.Id, default))!.Id);
        var negotiating = (await svc.FindAsync(a, id, default))!;
        Assert.True(negotiating.Active);
        Assert.Equal(Original.Title, negotiating.Current!.Title);
        Assert.Equal(Edited.Body, negotiating.Pending!.Body);
        Assert.True((await Send(svc, b, id, 4, "revise", Edited with { Body = "今晚聊聊" })).Saved);
        Assert.False((await Send(svc, b, id, 5, "sign")).Saved);
        Assert.Equal(1, await svc.PendingCountAsync(a, default));
        Assert.True((await Send(svc, a, id, 5, "sign")).Saved);
        var signed = (await svc.FindAsync(b, id, default))!;
        Assert.Null(signed.Pending);
        Assert.Equal(2, signed.Revisions.Count);
        Assert.Equal(2, signed.Current!.Number);
        Assert.Equal("今晚聊聊", signed.Current.Body);
        Assert.Equal("熊熊", signed.Current.PartnerName);
        Assert.Equal("小熊", signed.Revisions.Single(r => r.Number == 1).ProposerName);
        Assert.Null(await svc.ActiveAsync(a, id, original.Id, default));
        Assert.Equal(0, await svc.PendingCountAsync(a, default));
    }

    [Fact]
    public async Task ShelvingWithdrawalAndEditingNeverActivateOrLeakUnsignedProposals() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var svc = new CouplePacts(h.Db, new SettingsStub());
        var id = (await Send(svc, a, 0, 0, "propose", Original)).Id!.Value;
        Assert.False((await Send(svc, b, id, 1, "withdraw")).Saved);
        Assert.False((await Send(svc, a, id, 1, "archive")).Saved);
        Assert.True((await Send(svc, b, id, 1, "shelve")).Saved);
        Assert.False((await Send(svc, b, id, 2, "sign")).Saved);
        Assert.Equal(0, await svc.PendingCountAsync(b, default));
        Assert.True((await Send(svc, b, id, 2, "revise", Edited)).Saved);
        Assert.Equal(1, await svc.PendingCountAsync(a, default));
        Assert.True((await Send(svc, a, id, 3, "comment", note: "以后再聊")).Saved);
        var removed = await Send(svc, b, id, 4, "withdraw");
        Assert.True(removed.Saved);
        Assert.Null(removed.Id);
        Assert.Empty(h.Db.PactRevisions);
        Assert.Empty(h.Db.PactComments);
        Assert.Empty(h.Db.LovePacts);
        Assert.Empty(await svc.RowsAsync(b, default));
    }

    [Fact]
    public async Task EitherCanPauseImmediatelyButResumptionAndArchivalNeedBoth() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var svc = new CouplePacts(h.Db, new SettingsStub());
        var id = (await Send(svc, a, 0, 0, "propose", Original)).Id!.Value;
        Assert.True((await Send(svc, b, id, 1, "sign")).Saved);
        var first = (await svc.ActiveAsync(a, id, 0, default))!;
        h.Db.PactGestures.Add(new() { RelationshipId = 1, RevisionId = first.Id, PactId = id,
            ActorId = a, PartnerId = b, Open = true, Version = 1 });
        await h.Db.SaveChangesAsync();
        Assert.True((await Send(svc, b, id, 2, "revise", Edited)).Saved);
        Assert.True((await Send(svc, a, id, 3, "pause")).Saved);
        Assert.Null(await svc.ActiveAsync(a, id, 0, default));
        Assert.Empty(h.Db.PactGestures);
        Assert.False((await Send(svc, a, id, 4, "sign")).Saved);
        Assert.True((await Send(svc, b, id, 4, "resume")).Saved);
        Assert.Null(await svc.ActiveAsync(b, id, 0, default));
        Assert.False((await Send(svc, b, id, 5, "sign")).Saved);
        Assert.True((await Send(svc, a, id, 5, "sign")).Saved);
        Assert.Equal(first.Title, (await svc.ActiveAsync(a, id, 0, default))!.Title);
        Assert.True((await Send(svc, a, id, 6, "archive")).Saved);
        Assert.False((await Send(svc, a, id, 7, "archive")).Saved);
        Assert.Equal(1, await svc.PendingCountAsync(b, default));
        Assert.True((await svc.FindAsync(b, id, default))!.NeedsMe(b));
        Assert.True((await Send(svc, b, id, 7, "cancelArchive")).Saved);
        Assert.True((await Send(svc, b, id, 8, "archive")).Saved);
        Assert.True((await Send(svc, a, id, 9, "archive")).Saved);
        var archived = (await svc.FindAsync(a, id, default))!;
        Assert.NotNull(archived.ArchivedAt);
        Assert.Equal(2, archived.Revisions.Count);
        Assert.False(archived.Active);
        Assert.Null(await svc.ActiveAsync(b, id, 0, default));
        Assert.False((await Send(svc, b, id, 10, "revise", Edited)).Saved);
    }

    [Fact]
    public async Task OnlyFunCategoryCanHaveATreatAndServerRejectsInvalidInput() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var svc = new CouplePacts(h.Db, new SettingsStub());
        foreach (var bad in new[] { Original with { Title = "  " }, Original with { Title = new string('甲', 81) },
            Original with { Category = "fake" }, Original with { Body = new string('乙', 501) },
            Original with { Treat = "补买零食" }, Edited with { Treat = "礼物" },
            Original with { Category = "fun", Treat = new string('丙', 81) } }) {
            Assert.False((await Send(svc, a, 0, 0, "propose", bad)).Saved);
        }
        var fun = new PactInput("fun", " 不抢被子 ", "", Treat: "明天叠被子");
        var id = (await Send(svc, b, 0, 0, "propose", fun)).Id!.Value;
        Assert.False((await Send(svc, a, id, 1, "comment", note: " ")).Saved);
        Assert.True((await Send(svc, a, id, 1, "sign")).Saved);
        var current = (await svc.ActiveAsync(b, id, 0, default))!;
        Assert.Equal("不抢被子", current.Title);
        Assert.Equal("明天叠被子", current.Treat);
        Assert.Empty(h.Db.HeartPointEntries);
    }

    [Fact]
    public async Task GuestOtherPairAndReplacementAccountHaveNoAccess() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var svc = new CouplePacts(h.Db, new SettingsStub());
        var id = (await Send(svc, a, 0, 0, "propose", Original)).Id!.Value;
        var stranger = new User { UserName = "elsewhere", Role = UserRole.Girl, CoupleRelationship = new() };
        h.Db.Users.Add(stranger);
        h.Db.Users.Add(new User { UserName = "outside", Role = UserRole.Boy, CoupleRelationship = stranger.CoupleRelationship });
        await h.Db.SaveChangesAsync();
        foreach (var outsider in new[] { 0, stranger.Id }) {
            Assert.Empty(await svc.RowsAsync(outsider, default));
            Assert.Null(await svc.FindAsync(outsider, id, default));
            Assert.False((await Send(svc, outsider, id, 1, "sign")).Saved);
        }
        var other = await h.Db.Users.SingleAsync(u => u.Id == b);
        other.IsActive = false;
        await h.Db.SaveChangesAsync();
        Assert.False(await svc.AllowedAsync(a, default));
        Assert.Empty(await svc.RowsAsync(a, default));
        var replacement = new User { UserName = "new", Role = UserRole.Girl, CoupleRelationshipId = other.CoupleRelationshipId };
        h.Db.Users.Add(replacement);
        await h.Db.SaveChangesAsync();
        Assert.True(await svc.AllowedAsync(a, default));
        Assert.Empty(await svc.RowsAsync(a, default));
        Assert.Equal(0, await svc.PendingCountAsync(replacement.Id, default));
        Assert.False((await Send(svc, replacement.Id, id, 1, "sign")).Saved);
        other.IsActive = true;
        await h.Db.SaveChangesAsync();
        Assert.False(await svc.AllowedAsync(a, default));
        replacement.IsActive = false;
        other.CoupleRelationship!.IsActive = false;
        await h.Db.SaveChangesAsync();
        Assert.False(await svc.AllowedAsync(b, default));
        Assert.False((await Send(svc, b, id, 1, "sign")).Saved);
    }

    [Fact]
    public async Task UpgradePreservesExistingDataAndAllowsSigningOnMigratedSchema() {
        await using var h = SqliteHarness.Create(createSchema: false);
        await h.Db.Database.MigrateAsync("20261230015727_SharedStoriesAndActivities");
        var (a, b) = await h.SeedCoupleAsync();
        h.Db.ChecklistItems.Add(new ChecklistItem { RelationshipId = 1, Title = "看海" });
        await h.Db.SaveChangesAsync();
        await h.Db.Database.MigrateAsync();
        var svc = new CouplePacts(h.Db, new SettingsStub());
        var id = (await Send(svc, a, 0, 0, "propose", Original)).Id!.Value;
        Assert.True((await Send(svc, b, id, 1, "sign")).Saved);
        Assert.Equal("看海", (await h.Db.ChecklistItems.SingleAsync()).Title);
        Assert.Equal(Original.Why, (await svc.ActiveAsync(a, id, 0, default))!.Why);
        Assert.Empty(await h.Db.PactReflections.ToListAsync());
        Assert.Empty(await h.Db.PactGestures.ToListAsync());
    }

    [Fact]
    public async Task BothAnnualLettersCanBeReadButEachPersonOnlyControlsTheirOwn() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var settings = new SettingsStub(new() { LoveStartedAt = default });
        var svc = new CouplePacts(h.Db, settings);
        var queue = TestDoubles.Notifications();
        var clock = TestDoubles.Clock();
        var reviews = new PactReviews(h.Db, svc, clock, settings, new PactNotices(queue));
        var year = clock.Today.Year;
        var mine = new PactThoughts(" 先听你说 ", "不用翻旧账", "明年还要看海");
        var theirs = new PactThoughts("一起吃早餐", "", "");
        var id = (await Send(svc, a, 0, 0, "propose", Original)).Id!.Value;
        Assert.Null(await reviews.ReadAsync(a, null, default));
        Assert.Null(await reviews.NextAsync(b, default));
        Assert.False(await reviews.SaveAsync(a, year, 0, mine, false, default));
        Assert.True((await Send(svc, b, id, 1, "sign")).Saved);
        var signed = await svc.ActiveAsync(b, id, 0, default);
        var date = DateOnly.FromDateTime(clock.ToLocal(signed!.CoSignedAt!.Value));
        Assert.Equal(date.AddYears(1), (await reviews.NextAsync(a, default))!.Date);
        Assert.False(await reviews.SaveAsync(a, year - 1, 0, mine, false, default));
        Assert.False(await reviews.SaveAsync(a, year, 0, mine with { Kept = new string('甲', 501) }, false, default));
        Assert.False(await reviews.SaveAsync(a, year, 0, new(" ", "", ""), false, default));
        Assert.False(await reviews.SaveAsync(b, year, 0, theirs, true, default));
        Assert.True(await reviews.SaveAsync(a, year, 0, mine, false, default));
        Assert.Equal(b, Assert.Single(queue.Sent).TargetUserId);
        Assert.Equal("先听你说", Assert.Single((await reviews.ReadAsync(b, year, default))!.Notes).Kept);
        Assert.False(await reviews.SaveAsync(b, year, 1, theirs, true, default));
        Assert.True(await reviews.SaveAsync(b, year, 0, theirs, false, default));
        var page = (await reviews.ReadAsync(a, null, default))!;
        Assert.Equal(2, page.Notes.Count);
        Assert.Equal(Original.Title, Assert.Single(page.Signed).Title);
        Assert.Equal(theirs.Kept, page.Notes.Single(n => n.AuthorId == b).Kept);
        Assert.True(await reviews.SaveAsync(a, year, 1, mine with { Kept = "更新" }, false, default));
        Assert.False(await reviews.SaveAsync(a, year, 1, mine, true, default));
        Assert.True(await reviews.SaveAsync(a, year, 2, mine, true, default));
        var cleared = (await reviews.ReadAsync(a, year, default))!.Notes.Single(n => n.AuthorId == a);
        Assert.Equal(3, cleared.Version);
        Assert.Empty(cleared.Kept + cleared.Easier + cleared.Wish);
        Assert.False(await reviews.SaveAsync(a, year, 2, mine, false, default));
        Assert.False(await reviews.SaveAsync(a, year, 0, mine, false, default));
        Assert.Equal(theirs.Kept, Assert.Single((await reviews.ReadAsync(b, year, default))!.Notes).Kept);
        Assert.Equal([b, a, b], queue.Sent.Select(n => n.TargetUserId!.Value));
        Assert.All(queue.Sent, n => {
            Assert.Equal("/pacts/review", n.Message.Url);
            Assert.DoesNotContain(mine.Wish, n.Message.ToString());
            Assert.DoesNotContain(theirs.Kept, n.Message.ToString());
        });
        Assert.True(await reviews.SaveAsync(a, year, 3, mine, false, default));
    }

    [Fact]
    public async Task ReviewsGroupByLocalCosignYearAndNeverIncludeAnUnsignedDraft() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var settings = new SettingsStub();
        var svc = new CouplePacts(h.Db, settings);
        var clock = TestDoubles.Clock();
        var reviews = new PactReviews(h.Db, svc, clock, settings, new PactNotices(TestDoubles.Notifications()));
        var year = clock.Today.Year;
        var id = (await Send(svc, a, 0, 0, "propose", Original)).Id!.Value;
        await Send(svc, b, id, 1, "sign");
        var first = await h.Db.PactRevisions.SingleAsync();
        first.SignedAt = clock.ToUtc(new DateTime(year - 2, 12, 31, 23, 55, 0, DateTimeKind.Unspecified));
        first.CoSignedAt = clock.ToUtc(new DateTime(year - 1, 1, 1, 0, 5, 0, DateTimeKind.Unspecified));
        await h.Db.SaveChangesAsync();
        Assert.True((await Send(svc, a, id, 2, "revise", Edited)).Saved);
        Assert.Null(await reviews.ReadAsync(a, year - 2, default));
        var prior = (await reviews.ReadAsync(b, year - 1, default))!;
        Assert.Equal([year, year - 1], prior.Years);
        Assert.Equal(Original.Title, Assert.Single(prior.Signed).Title);
        Assert.Empty((await reviews.ReadAsync(b, year, default))!.Signed);
        Assert.True((await Send(svc, b, id, 3, "sign")).Saved);
        Assert.True((await Send(svc, b, id, 4, "archive")).Saved);
        Assert.True((await Send(svc, a, id, 5, "archive")).Saved);
        Assert.Equal(Edited.Title, Assert.Single((await reviews.ReadAsync(a, year, default))!.Signed).Title);
        Assert.Equal(Original.Title, Assert.Single((await reviews.ReadAsync(a, year - 1, default))!.Signed).Title);
    }

    [Fact]
    public async Task PastReflectionsCanBeRetractedByTheirAuthorOnlyAndCannotBeRewritten() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var settings = new SettingsStub();
        var svc = new CouplePacts(h.Db, settings);
        var clock = TestDoubles.Clock();
        var queue = TestDoubles.Notifications();
        var reviews = new PactReviews(h.Db, svc, clock, settings, new PactNotices(queue));
        var id = (await Send(svc, a, 0, 0, "propose", Original)).Id!.Value;
        await Send(svc, b, id, 1, "sign");
        var year = clock.Today.Year - 1;
        var past = clock.ToUtc(new DateTime(year, 8, 2, 17, 30, 0, DateTimeKind.Unspecified));
        var signed = await h.Db.PactRevisions.SingleAsync();
        signed.SignedAt = past.AddDays(-1);
        signed.CoSignedAt = past;
        h.Db.PactReflections.Add(new() {
            AuthorId = a, PartnerId = b, RelationshipId = (await svc.PairAsync(a, default))!.RelationshipId,
            Year = year, Kept = "过去的悄悄话", UpdatedAt = past.AddDays(2), Version = 2
        });
        await h.Db.SaveChangesAsync();
        Assert.Equal("过去的悄悄话", Assert.Single((await reviews.ReadAsync(b, year, default))!.Notes).Kept);
        var patch = new PactThoughts("改写", "", "");
        Assert.False(await reviews.SaveAsync(a, year, 2, patch, false, default));
        Assert.False(await reviews.SaveAsync(b, year, 2, patch, true, default));
        Assert.False(await reviews.SaveAsync(a, year, 1, patch, true, default));
        Assert.True(await reviews.SaveAsync(a, year, 2, patch, true, default));
        Assert.Empty((await reviews.ReadAsync(b, year, default))!.Notes);
        Assert.False(await reviews.SaveAsync(a, year, 2, patch, false, default));
        Assert.Empty(queue.Sent);
    }

    [Fact]
    public async Task ReviewTextCannotTravelAcrossRelationshipsOrToAReplacementPartner() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var settings = new SettingsStub();
        var svc = new CouplePacts(h.Db, settings);
        var clock = TestDoubles.Clock();
        var reviews = new PactReviews(h.Db, svc, clock, settings, new PactNotices(TestDoubles.Notifications()));
        var year = clock.Today.Year;
        var secret = new PactThoughts("只有第一对可见", "", "");
        var id = (await Send(svc, a, 0, 0, "propose", Original)).Id!.Value;
        await Send(svc, b, id, 1, "sign");
        Assert.True(await reviews.SaveAsync(a, year, 0, secret, false, default));
        var boy = new User { UserName = "anotherBoy", Role = UserRole.Boy, CoupleRelationship = new() };
        var girl = new User { UserName = "anotherGirl", Role = UserRole.Girl, CoupleRelationship = boy.CoupleRelationship };
        h.Db.AddRange(boy, girl);
        await h.Db.SaveChangesAsync();
        Assert.Null(await reviews.ReadAsync(boy.Id, null, default));
        var second = (await Send(svc, boy.Id, 0, 0, "propose", Edited)).Id!.Value;
        await Send(svc, girl.Id, second, 1, "sign");
        var page = (await reviews.ReadAsync(girl.Id, year, default))!;
        Assert.Empty(page.Notes);
        Assert.Equal(Edited.Title, Assert.Single(page.Signed).Title);
        (await h.Db.Users.SingleAsync(u => u.Id == b)).IsActive = false;
        var replacement = new User { UserName = "newGirl", Role = UserRole.Girl,
            CoupleRelationshipId = (await svc.PairAsync(a, default))!.RelationshipId };
        h.Db.Add(replacement);
        await h.Db.SaveChangesAsync();
        foreach (var user in new[] { 0, a, b, replacement.Id }) {
            Assert.Null(await reviews.NextAsync(user, default));
            Assert.Null(await reviews.ReadAsync(user, year, default));
            Assert.False(await reviews.SaveAsync(user, year, 1, secret, true, default));
        }
        var newId = (await Send(svc, replacement.Id, 0, 0, "propose", Edited)).Id!.Value;
        await Send(svc, a, newId, 1, "sign");
        Assert.Empty((await reviews.ReadAsync(a, year, default))!.Notes);
        Assert.Empty((await reviews.ReadAsync(replacement.Id, year, default))!.Notes);
        Assert.Equal(secret.Kept, (await h.Db.PactReflections.SingleAsync()).Kept);
    }

    [Fact]
    public void LeapDayAnniversariesStayOnFebruary29WhenPossibleAndIncludeToday() {
        var leap = new DateOnly(2024, 2, 29);
        Assert.Equal(new DateOnly(2025, 2, 28), PactReviews.NextDate(leap, default, leap).Date);
        Assert.Equal(new DateOnly(2027, 2, 28), PactReviews.NextDate(leap, default, new(2027, 2, 28)).Date);
        Assert.Equal(new DateOnly(2028, 2, 29), PactReviews.NextDate(leap, default, new(2027, 3, 1)).Date);
        Assert.Equal(new DateOnly(2028, 2, 29), PactReviews.NextDate(leap, default, new(2028, 2, 28)).Date);
        var earlier = PactReviews.NextDate(new(2025, 5, 20), leap, new(2026, 2, 27));
        Assert.Equal(new DateOnly(2026, 2, 28), earlier.Date);
        Assert.Equal("相恋周年", earlier.Label);
        Assert.Equal("首次签署周年", PactReviews.NextDate(new(2025, 5, 20), leap, new(2026, 3, 1)).Label);
    }

    [Fact]
    public void NoticesTargetTheOtherPersonAndNeverForwardPrivateContent() {
        var queue = TestDoubles.Notifications();
        var notices = new PactNotices(queue);
        const string privateText = "只有我们知道的公约和理由";
        var change = new PactChange(privateText, 9, 8, true);
        notices.Sent(change with { Saved = false }, "sign");
        notices.Sent(change with { PartnerId = null }, "sign");
        Assert.Empty(queue.Sent);
        foreach (var action in new[] { "propose", "revise", "resume", "sign", "comment", "shelve", "pause", "archive", "withdraw" }) {
            notices.Sent(change, action);
            var n = queue.Sent[^1];
            Assert.Equal(action == "withdraw" ? "/pacts" : "/pacts/detail?id=9", n.Message.Url);
            Assert.Equal(NotificationTopic.MissYou, n.Topic);
        }
        notices.Review(8, true);
        Assert.Equal(NotificationTopic.Anniversary, queue.Sent[^1].Topic);
        notices.Review(8, false);
        Assert.Equal(NotificationTopic.MissYou, queue.Sent[^1].Topic);
        Assert.Equal(11, queue.Sent.Count);
        Assert.All(queue.Sent, n => {
            Assert.Equal(8, n.TargetUserId);
            Assert.DoesNotContain(privateText, n.Message.ToString());
        });
    }
}
