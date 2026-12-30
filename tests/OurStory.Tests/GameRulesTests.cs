// Licensed under the MIT License.
using System.Text.Json;
using OurStory.Web.Infrastructure.Games;
using Xunit;

namespace OurStory.Tests;

public sealed class GameRulesTests {
    private static GameRules Resume(GameRules game) =>
        JsonSerializer.Deserialize<GameRules>(JsonSerializer.Serialize(game))!;

    private static void Reject(GameRules game, int player, int cell, int? guess = null) {
        var before = JsonSerializer.Serialize(game);
        Assert.False(game.Play(player, cell, guess));
        Assert.Equal(before, JsonSerializer.Serialize(game));
    }

    [Fact]
    public void UnknownGameAndInvalidFirstPlayerCannotStart() {
        Assert.False(GameRules.Valid(""));
        Assert.Throws<ArgumentException>(() => GameRules.Start("other"));
        Assert.Throws<ArgumentOutOfRangeException>(() => GameRules.Start(GameRules.Three, 2));
    }

    [Fact]
    public void MemoryKeepsMissUntilNextLegalFlipAndAlternatesLead() {
        var game = GameRules.Start(GameRules.Memory, 1);
        Assert.Equal(new[] { 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5 }, game.Deck.Order());
        Reject(game, 0, 0);
        Reject(game, 1, 12);
        Reject(game, 1, 0, 1);
        Assert.True(game.Play(1, 0));
        game = Resume(game);
        Assert.Equal(0, game.OpenCard);
        Reject(game, 0, 0);
        var different = Array.FindIndex(game.Deck, face => face != game.Deck[0]);
        Reject(game, 1, different);
        Assert.True(game.Play(0, different));
        Assert.Null(game.OpenCard);
        Assert.Equal(new[] { 0, different }, game.LastMiss);
        Assert.Empty(game.Matched);
        Reject(game, 1, 0);
        var lead = 0;
        for (var face = 0; face < 6; face++) {
            var left = Array.IndexOf(game.Deck, face);
            var right = Array.LastIndexOf(game.Deck, face);
            Assert.True(game.Play(lead, left));
            Assert.Empty(game.LastMiss);
            Assert.True(game.Play(1 - lead, right));
            lead = 1 - lead;
            Assert.Contains(left, game.Matched);
            Assert.Contains(right, game.Matched);
            Reject(game, lead, left);
        }
        Assert.True(game.Finished);
        Assert.Null(game.Winner);
        Assert.Equal(7, game.Attempts);
    }

    [Theory]
    [InlineData(0, 1, null)]
    [InlineData(2, 0, null)]
    [InlineData(0, 3, 1)]
    [InlineData(3, 1, 0)]
    public void GuessLocksEachAnswerIndependentlyOfStartingPlayer(int prediction1, int prediction0, int? winner) {
        var game = GameRules.Start(GameRules.Guess);
        Assert.False(string.IsNullOrWhiteSpace(game.Question));
        Assert.Equal(4, game.Options.Distinct().Count());
        Reject(game, 2, 0, 0);
        Reject(game, 0, -1, 0);
        Reject(game, 0, 4, 0);
        Reject(game, 1, 1);
        Reject(game, 1, 1, 4);
        Assert.True(game.Play(1, 1, prediction1));
        game = Resume(game);
        Assert.False(game.Finished);
        Assert.Empty(game.Answers[0]);
        Reject(game, 1, 2, 1);
        Assert.True(game.Play(0, 0, prediction0));
        Assert.True(game.Finished);
        Assert.Equal(winner, game.Winner);
        Assert.Equal(new[] { 1, prediction1 }, game.Answers[1]);
        Reject(game, 0, 2, 2);
        Assert.NotEqual(game.QuestionIndex, GameRules.Start(GameRules.Guess, 1, game.QuestionIndex).QuestionIndex);
    }

    [Fact]
    public void ThreeChecksVacancyBeforeRemovalAndWinsOnlyOnRemainingStones() {
        var game = GameRules.Start(GameRules.Three, 1);
        foreach (var cell in new[] { 0, 3, 1, 5, 6, 7 }) Assert.True(game.Play(game.Turn, cell));
        game = Resume(game);
        Reject(game, 0, 2);
        Reject(game, 1, 0);
        Reject(game, 1, 9);
        Assert.True(game.Play(1, 2)); // 0 已经消失，不能与 1、2 连成一线。
        Assert.False(game.Finished);
        Assert.True(game.Play(0, 0));
        Assert.True(game.Play(1, 4));
        Assert.True(game.Finished);
        Assert.Equal(1, game.Winner);
        Assert.Equal(new[] { 2, 4, 6 }, game.WinLine);
        Reject(game, game.Turn, 8);
    }

    [Fact]
    public void ThreeDrawsAfterThirtyMoves() {
        var game = GameRules.Start(GameRules.Three);
        int[] cycle = [0, 2, 1, 5, 3, 6, 4, 7];
        for (var step = 0; step < 30; step++) Assert.True(game.Play(step % 2, cycle[step % cycle.Length]));
        Assert.True(game.Finished);
        Assert.Null(game.Winner);
        Reject(game, game.Turn, 8);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(14, 15)]
    [InlineData(160, 16)]
    [InlineData(14, 14)]
    public void GomokuWinsOnAllAxesAtBoardEdges(int start, int stride) {
        var game = GameRules.Start(GameRules.Gomoku, 1);
        Reject(game, 0, start);
        Reject(game, 1, 225);
        Reject(game, 1, -1);
        foreach (var i in new[] { 0, 1, 4, 3 }) {
            Assert.True(game.Play(1, start + i * stride));
            Reject(game, 0, start + i * stride);
            Assert.True(game.Play(0, 90 + i));
        }
        game = Resume(game);
        Assert.True(game.Play(1, start + 2 * stride));
        Assert.Equal(Enumerable.Range(0, 5).Select(i => start + i * stride), game.WinLine);
        Assert.True(game.Finished);
        Assert.Equal(1, game.Winner);
        Reject(game, game.Turn, 120);
    }

    [Fact]
    public void GomokuNeverWrapsRowsAndAllowsSixInARow() {
        var game = GameRules.Start(GameRules.Gomoku);
        foreach (var cell in new[] { 13, 90, 14, 92, 15, 94, 16, 96, 17, 98, 19, 100, 20, 102 })
            Assert.True(game.Play(game.Turn, cell));
        Assert.False(game.Finished);
        Assert.True(game.Play(0, 18));
        Assert.Equal(new[] { 15, 16, 17, 18, 19, 20 }, game.WinLine);
        Assert.Equal(0, game.Winner);
    }

    [Fact]
    public void GomokuDrawsOnFullBoardWithoutFive() {
        var game = GameRules.Start(GameRules.Gomoku);
        // 每行两颗同色相邻，下一行反色。横、直、斜均无法连五。
        var cells = Enumerable.Range(0, 225).ToLookup(cell => (cell / 15 + cell % 15 / 2) % 2);
        var players = new[] { new Queue<int>(cells[0]), new Queue<int>(cells[1]) };
        for (var i = 0; i < 225; i++) Assert.True(game.Play(i % 2, players[i % 2].Dequeue()));
        Assert.True(game.Finished);
        Assert.Null(game.Winner);
        Assert.Empty(game.WinLine);
    }
}
