// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Entities;
using OurStory.Data;
using OurStory.Services.Storage;
using OurStory.Web.Infrastructure;
using OurStory.Web.Infrastructure.Games;
using OurStory.Web.Synology;
using System.Text.Json;
using Xunit;

namespace OurStory.Tests;

public sealed class GameRoomTests {
    private static GameRoom Room(OurStoryDbContext db) {
        var clock = TestDoubles.Clock();
        var book = new MemoryBook(db, clock, null!, new SynologyOptions(null));
        var media = new MediaUrls(new StoragePaths("/data/uploads", "/data/thumbs", "/uploads"), TestDoubles.Configuration());
        return new GameRoom(db, new TogetherService(db, clock), new GamePhotos(book, media));
    }

    // 每次请求用单独的上下文，确保读到另一端已保存的局面。
    private sealed class Match(SqliteHarness h, string kind, bool local = false) {
        public async Task<GameView> Read(int me) {
            await using var db = h.CreateContext();
            return Assert.IsType<GameView>(await Room(db).ReadAsync(me, kind, local, default));
        }

        public async Task<bool> Send(int me, string action, GameView? view = null, int? value = null, int? guess = null) {
            await using var db = h.CreateContext();
            var command = new GameCommand(action, view?.RoundId, view?.Version ?? 0, value, guess);
            return await Room(db).ChangeAsync(me, kind, local, command, default);
        }

        public async Task<GameView> Open(int creator, int partner) {
            Assert.True(await Send(creator, "start"));
            if (!local) Assert.True(await Send(partner, "join", await Read(partner)));
            var game = await Read(creator);
            Assert.Equal("playing", game.Status);
            return game;
        }
    }

    [Fact]
    public async Task OnlyPartnerCanJoinAndOnlyCurrentPlayerCanMoveOnLatestBoard() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var m = new Match(h, GameRules.Gomoku);
        Assert.True(await m.Send(b, "start"));
        var invite = await m.Read(a);
        Assert.Equal("waiting", invite.Status);
        Assert.Equal(1, invite.Player);
        Assert.True(invite.Mine);
        Assert.False((await m.Read(b)).Mine);
        Assert.False(await m.Send(a, "start"));
        Assert.False(await m.Send(b, "join", invite));
        Assert.False(await m.Send(b, "play", invite, 112));
        Assert.True(await m.Send(a, "join", invite));
        var initial = await m.Read(b);
        Assert.Equal(0, initial.Player);
        Assert.False(await m.Send(a, "play", initial, 113));
        Assert.True(await m.Send(b, "play", initial, 112));
        Assert.False(await m.Send(a, "play", initial, 113));
        var next = await m.Read(a);
        Assert.True(next.Mine);
        Assert.Equal(112, Assert.Single(next.Moves));
        Assert.False(await m.Send(b, "play", next, 113));
        Assert.True(await m.Send(a, "play", next, 113));
        Assert.Equal(new[] { 112, 113 }, (await m.Read(b)).Moves);
        (await h.Db.CoupleRelationships.SingleAsync()).IsActive = false;
        await h.Db.SaveChangesAsync();
        await using var db = h.CreateContext();
        Assert.Null(await Room(db).ReadAsync(a, GameRules.Gomoku, false, default));
        Assert.False(await m.Send(b, "start"));
    }

    [Fact]
    public async Task GuessAcceptsCrossedAnswersButNeverAReplayFromAPreviousRound() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var m = new Match(h, GameRules.Guess);
        var original = await m.Open(a, b);
        Assert.True(await m.Send(b, "play", original, 1, 0));
        var waiting = await m.Read(a);
        Assert.Null(waiting.Answers);
        Assert.True(waiting.PartnerAnswered);
        Assert.Null((await m.Read(b)).Answers);
        Assert.False(await m.Send(b, "play", await m.Read(b), 3, 3));
        Assert.True(await m.Send(a, "play", original, 0, 2));
        var result = await m.Read(b);
        Assert.Equal("finished", result.Status);
        Assert.Equal(1, result.Winner);
        Assert.NotNull(result.Answers);
        Assert.Equal(new[] { 0, 2 }, result.Answers[0]);
        Assert.Equal(new[] { 1, 0 }, result.Answers[1]);
        Assert.True(await m.Send(a, "again", result));
        var offer = await m.Read(b);
        Assert.Equal("finished", offer.Status);
        Assert.True(await m.Send(b, "decline", offer));
        Assert.True(await m.Send(b, "again", await m.Read(b)));
        Assert.True(await m.Send(a, "again", await m.Read(a)));
        var next = await m.Read(a);
        Assert.Equal("playing", next.Status);
        Assert.NotEqual(original.RoundId, next.RoundId);
        Assert.False(await m.Send(b, "play", original with { Version = next.Version }, 1, 0));
        Assert.Null((await m.Read(a)).Answers);
    }

    [Fact]
    public async Task BothPhonesOnlyReceiveVisibleCards() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        for (var i = 0; i < 6; i++) h.Db.Add(new Moment { AuthorId = a, Slug = $"day-{i}", CoverUrl = $"/uploads/card{i}.jpg" });
        await h.Db.SaveChangesAsync();
        var m = new Match(h, GameRules.Memory);
        var hidden = await m.Open(a, b);
        Assert.Empty(hidden.Cards);
        var json = JsonSerializer.Serialize(hidden);
        Assert.DoesNotContain("Deck", json);
        Assert.DoesNotContain(".jpg", json);
        Assert.True(await m.Send(a, "play", hidden, 8));
        foreach (var me in new[] { a, b }) {
            var open = Assert.Single((await m.Read(me)).Cards);
            Assert.Equal(8, open.Key);
            var photo = Assert.IsType<GamePhoto>(open.Value.Photo);
            Assert.Empty(photo.DiaryUrl);
            Assert.Empty(photo.Title);
        }
    }

    [Fact]
    public async Task MatchedCardsLinkToTheDiaryOnlyWhilePublishedAndMissesExpireOnBothPhones() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var diary = new Moment { AuthorId = b, Slug = "island", Title = "上岛", CoverUrl = "/uploads/island.jpg" };
        h.Db.Add(diary);
        await h.Db.SaveChangesAsync();
        var match = new Match(h, GameRules.Memory);
        var start = await match.Open(a, b);
        var session = await h.Db.GameSessions.AsNoTracking().SingleAsync();
        var deck = JsonSerializer.Deserialize<GameRules>(session.State)!.Deck;
        var first = Array.IndexOf(deck, 0);
        var second = Array.LastIndexOf(deck, 0);
        Assert.True(await match.Send(a, "play", start, first));
        var open = await match.Read(b);
        Assert.False(await match.Send(b, "play", open, first));
        Assert.True(await match.Send(b, "play", open, second));
        foreach (var viewer in new[] { a, b }) {
            var view = await match.Read(viewer);
            Assert.Equal(2, view.Cards.Count);
            Assert.All(view.Cards.Values, card => {
                Assert.True(card.Matched);
                Assert.Equal("/moments/island", card.Photo?.DiaryUrl);
            });
        }
        diary.Status = OurStory.Core.MomentStatus.Draft;
        await h.Db.SaveChangesAsync();
        foreach (var viewer in new[] { a, b })
            Assert.All((await match.Read(viewer)).Cards.Values, card => Assert.Null(card.Photo));

        Assert.True(await match.Send(b, "play", await match.Read(b), Array.IndexOf(deck, 1)));
        Assert.True(await match.Send(a, "play", await match.Read(a), Array.IndexOf(deck, 2)));
        // 在数据库中推进显示期限，测试无需 sleep。
        await h.Db.GameSessions.ExecuteUpdateAsync(s => s.SetProperty(x => x.RevealUntilMs, long.MaxValue));
        var blocked = await match.Read(a);
        Assert.False(blocked.Mine);
        Assert.True(blocked.ShowingMiss);
        Assert.Equal(4, (await match.Read(b)).Cards.Count);
        Assert.False(await match.Send(a, "play", blocked, Array.IndexOf(deck, 3)));
        await h.Db.GameSessions.ExecuteUpdateAsync(s => s.SetProperty(x => x.RevealUntilMs, 1L));
        Assert.Equal(2, (await match.Read(b)).Cards.Count);
        var next = await match.Read(a);
        Assert.True(next.Mine);
        Assert.False(next.ShowingMiss);
        Assert.True(await match.Send(a, "play", next, Array.IndexOf(deck, 3)));
    }

    [Fact]
    public async Task LocalPlayUsesOneAccountAndNeverChangesTheSharedBoard() {
        await using var h = SqliteHarness.Create();
        var (a, b) = await h.SeedCoupleAsync();
        var shared = new Match(h, GameRules.Three);
        var local = new Match(h, GameRules.Three, true);
        var online = await shared.Open(a, b);
        var own = await local.Open(a, b);
        Assert.Equal("empty", (await local.Read(b)).Status);
        Assert.False(await local.Send(b, "play", own, 2));
        Assert.False(await shared.Send(a, "play", own, 2));
        Assert.True(await local.Send(a, "play", own, 0));
        Assert.True(await local.Send(a, "play", await local.Read(a), 1));
        Assert.Empty((await shared.Read(b)).Moves);
        Assert.True(await shared.Send(a, "close", online));
        Assert.Equal("empty", (await shared.Read(b)).Status);
        Assert.Equal(new[] { 0, 1 }, (await local.Read(a)).Moves);
    }
}
