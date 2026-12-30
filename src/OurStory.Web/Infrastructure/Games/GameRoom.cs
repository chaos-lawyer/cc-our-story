// Licensed under the MIT License.
using Microsoft.EntityFrameworkCore;
using OurStory.Core.Entities;
using OurStory.Data;
using System.Text.Json;

namespace OurStory.Web.Infrastructure.Games;

public sealed record GameCommand(string Action, string? RoundId = null, int Version = 0,
    int? Value = null, int? Prediction = null);
public sealed record GameTile(int Face, bool Matched, GamePhoto? Photo);
public sealed record GameSummary(string Kind, string Status, bool Mine, int? Rematch);
public sealed record GameView {
    public string Status { get; init; } = "empty";
    public string? RoundId { get; init; }
    public int Version { get; init; }
    public int Player { get; init; }
    public bool Mine { get; init; }
    public int First { get; init; }
    public int Turn { get; init; }
    public int? Rematch { get; init; }
    public int? Winner { get; init; }
    public int[] WinLine { get; init; } = [];
    public int[] Moves { get; init; } = [];
    public Dictionary<int, GameTile> Cards { get; init; } = [];
    public int Attempts { get; init; }
    public bool ShowingMiss { get; init; }
    public string Question { get; init; } = "";
    public string[] Options { get; init; } = [];
    public int[][]? Answers { get; init; }
    public bool PartnerAnswered { get; init; }
}

/// <summary>对局只由当前关系和登录身份定位，客户端不指定对手、座位或棋盘。</summary>
public sealed class GameRoom(OurStoryDbContext db, TogetherService together, GamePhotos photos) {
    public static bool IsRefresh(HttpRequest request) => HttpMethods.IsGet(request.Method)
        && request.Path.StartsWithSegments("/games") && request.Query.ContainsKey("handler");

    internal static IQueryable<GameSession> Rooms(OurStoryDbContext db, TogetherService.Pair pair, int localId) =>
        db.GameSessions.Where(r => r.RelationshipId == pair.Id && r.LocalUserId == localId &&
            ((r.CreatorId == pair.Boy && r.PartnerId == pair.Girl) || (r.CreatorId == pair.Girl && r.PartnerId == pair.Boy)));

    private static GameRules Load(GameSession room) => JsonSerializer.Deserialize<GameRules>(room.State)!;
    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private static string Phase(GameSession room, GameRules game) =>
        !room.Joined ? "waiting" : game.Finished ? "finished" : "playing";

    private static bool MyTurn(GameSession room, GameRules game, int seat) =>
        !room.Joined ? seat == 1 : !game.Finished && (room.LocalUserId != 0 ||
            (game.Kind == GameRules.Guess ? game.Answers[seat].Length == 0 : game.Turn == seat));

    public async Task<GameSummary[]?> LobbyAsync(int me, bool local, CancellationToken ct) {
        var pair = await together.PairAsync(me, ct);
        if (pair == null) return null;
        var rooms = await Rooms(db, pair, local ? me : 0).AsNoTracking().ToListAsync(ct);
        return rooms.Select(room => {
            var game = Load(room);
            return new GameSummary(room.Kind, Phase(room, game), MyTurn(room, game, me == room.CreatorId ? 0 : 1),
                room.RematchBy == null ? null : room.RematchBy == me ? 0 : 1);
        }).ToArray();
    }

    public async Task<GameView?> ReadAsync(int me, string kind, bool local, CancellationToken ct) {
        if (!GameRules.Valid(kind) || await together.PairAsync(me, ct) is not { } pair) return null;
        var room = await Rooms(db, pair, local ? me : 0).AsNoTracking().SingleOrDefaultAsync(r => r.Kind == kind, ct);
        if (room == null) return new();
        var g = Load(room);
        var seat = room.CreatorId == me ? 0 : 1;
        var showing = room.RevealUntilMs > Now;
        var cards = new Dictionary<int, GameTile>();
        if (kind == GameRules.Memory && room.Joined) {
            var visible = new List<int>(g.Matched);
            if (g.OpenCard is int cell) visible.Add(cell);
            if (showing) visible.AddRange(g.LastMiss);
            if (visible.Count != 0) {
                var refs = JsonSerializer.Deserialize<GamePhotoRef[]>(room.Photos)!;
                var images = await photos.ResolveAsync(me, refs, ct);
                foreach (var i in visible) {
                    int face = g.Deck[i];
                    var matched = g.Matched.Contains(i);
                    var photo = images.GetValueOrDefault(face);
                    if (!matched && photo != null) photo = photo with { DiaryUrl = "", Title = "" };
                    cards[i] = new GameTile(face, matched, photo);
                }
            }
        }
        // 严格按可见内容投影。不能把原始牌序、照片引用、单边答案序列化给任一台手机。
        return new GameView {
            Status = Phase(room, g), RoundId = room.RoundId, Version = room.Version,
            Player = seat, First = g.First, Turn = g.Turn, Mine = MyTurn(room, g, seat) && !showing,
            Rematch = room.RematchBy == null ? null : room.RematchBy == me ? 0 : 1,
            Moves = g.Moves, Winner = g.Winner, WinLine = g.WinLine,
            Cards = cards, Attempts = g.Attempts, ShowingMiss = showing,
            Question = room.Joined ? g.Question : "", Options = room.Joined ? g.Options : [],
            PartnerAnswered = g.Answers[1 - seat].Length != 0,
            Answers = g.Finished && kind == GameRules.Guess ? g.Answers : null
        };
    }

    public async Task<bool> ChangeAsync(int me, string kind, bool local, GameCommand command, CancellationToken ct) {
        if (!GameRules.Valid(kind)) return false;
        // SQLite 先取得写事务再读取，避免两台手机在同一版本上同时落子或各建一局。
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await together.PairAsync(me, ct) is not { } pair) return false;
        var key = local ? me : 0;
        var room = await db.GameSessions.SingleOrDefaultAsync(r => r.RelationshipId == pair.Id &&
            r.LocalUserId == key && r.Kind == kind, ct);
        var partner = pair.Other(me);
        if (room != null && !((room.CreatorId == me && room.PartnerId == partner) ||
            (room.PartnerId == me && room.CreatorId == partner))) {
            // 关系换人后原存档不可复用，只有明确发起新局才会替换。
            if (command.Action != "start") return false;
            room.CreatorId = me;
            room.PartnerId = partner;
            room.RoundId = "";
        }

        if (command.Action == "start") {
            if (command.RoundId != null || command.Version != 0 || room?.RoundId.Length > 0) return false;
            if (room == null) {
                room = new GameSession { RelationshipId = pair.Id, LocalUserId = key, CreatorId = me,
                    PartnerId = partner, Kind = kind };
                db.GameSessions.Add(room);
            }
            await BeginAsync(room, local, null, ct);
        } else {
            if (room == null || command.RoundId != room.RoundId) return false;
            var g = Load(room);
            var seat = room.CreatorId == me ? 0 : 1;
            // 两边可同时作答；仅允许相同局中另一人刚刚提交产生的一个版本差。
            bool simultaneous = kind == GameRules.Guess && !local && command.Action == "play" &&
                g.Answers[seat].Length == 0 && g.Answers[1 - seat].Length > 0 && command.Version == room.Version - 1;
            if (command.Version != room.Version && !simultaneous) return false;
            switch (command.Action) {
                case "join" when !local && !room.Joined && seat == 1:
                    room.Joined = true;
                    break;
                case "close" when !g.Finished:
                    db.GameSessions.Remove(room);
                    break;
                case "play" when room.Joined && command.Value is int cell && room.RevealUntilMs <= Now:
                    if (!g.Play(local ? g.Turn : seat, cell, command.Prediction)) return false;
                    room.State = JsonSerializer.Serialize(g);
                    room.RevealUntilMs = g.LastMiss.Length != 0 ? Now + 2500 : 0;
                    break;
                case "again" when g.Finished && room.RematchBy != me:
                    if (local || room.RematchBy != null) await BeginAsync(room, true, g, ct);
                    else room.RematchBy = me;
                    break;
                case "decline" when g.Finished && room.RematchBy != null:
                    room.RematchBy = null;
                    break;
                default: return false;
            }
        }
        room.Version++;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    private async Task BeginAsync(GameSession room, bool joined, GameRules? previous, CancellationToken ct) {
        var game = GameRules.Start(room.Kind, previous == null ? 0 : 1 - previous.First, previous?.QuestionIndex ?? -1);
        room.RoundId = Guid.NewGuid().ToString("N");
        room.Version = 0;
        room.Joined = joined;
        room.RematchBy = null;
        room.RevealUntilMs = 0;
        room.State = JsonSerializer.Serialize(game);
        room.Photos = room.Kind == GameRules.Memory
            ? JsonSerializer.Serialize(await photos.PickAsync(room.CreatorId, ct)) : "[]";
    }
}
