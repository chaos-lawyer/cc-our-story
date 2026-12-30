// Licensed under the MIT License.
namespace OurStory.Web.Infrastructure.Games;

/// <summary>一局游戏的服务器存档。牌序和未揭晓的答案只用于判定，不能直接返回客户端。</summary>
public sealed class GameRules {
    public const string Memory = "memory";
    public const string Guess = "guess";
    public const string Three = "three";
    public const string Gomoku = "gomoku";

    public string Kind { get; set; } = "";
    public int First { get; set; }
    public int Turn { get; set; }
    public bool Finished { get; set; }
    public int? Winner { get; set; }
    public int[] WinLine { get; set; } = [];
    public int[] Moves { get; set; } = [];

    public int[] Deck { get; set; } = [];
    public int[] Matched { get; set; } = [];
    public int? OpenCard { get; set; }
    public int Attempts { get; set; }
    public int[] LastMiss { get; set; } = [];

    public int QuestionIndex { get; set; } = -1;
    public string Question { get; set; } = "";
    public string[] Options { get; set; } = [];
    public int[][] Answers { get; set; } = [[], []];

    public static bool Valid(string kind) => kind is Memory or Guess or Three or Gomoku;

    public static GameRules Start(string kind, int first = 0, int previousQuestion = -1) {
        if (!Valid(kind)) throw new ArgumentException("没有这款游戏。", nameof(kind));
        if (first is not (0 or 1)) throw new ArgumentOutOfRangeException(nameof(first));
        var game = new GameRules { Kind = kind, First = first, Turn = first };
        if (kind == Memory) {
            game.Deck = [0, 1, 2, 3, 4, 5, 0, 1, 2, 3, 4, 5];
            Random.Shared.Shuffle(game.Deck);
        } else if (kind == Guess) {
            var skip = previousQuestion >= 0 && previousQuestion < Questions.Length;
            var index = Random.Shared.Next(Questions.Length - (skip ? 1 : 0));
            if (skip && index >= previousQuestion) index++;
            // 保存本局的题面，避免题库更新后已提交的选项发生变化。
            game.QuestionIndex = index;
            game.Question = Questions[index][0];
            game.Options = Questions[index][1..];
        }
        return game;
    }

    public bool Play(int player, int value, int? prediction = null) {
        if (Finished || player is not (0 or 1)) return false;
        if (Kind == Guess) return Answer(player, value, prediction);
        if (prediction != null || player != Turn) return false;
        return Kind switch {
            Memory => Flip(value),
            Three or Gomoku => Place(value),
            _ => false
        };
    }

    private bool Flip(int cell) {
        if (cell < 0 || cell >= Deck.Length || cell == OpenCard || Matched.Contains(cell)) return false;
        LastMiss = [];
        if (OpenCard is not int first) {
            OpenCard = cell;
            Turn = 1 - Turn;
            return true;
        }
        // 翻第二张的人先翻下一轮，两人轮流做提示者。
        Attempts++;
        OpenCard = null;
        if (Deck[first] == Deck[cell]) {
            Matched = [.. Matched, first, cell];
            Finished = Matched.Length == Deck.Length;
        } else {
            LastMiss = [first, cell];
        }
        return true;
    }

    private bool Answer(int player, int choice, int? prediction) {
        if (Answers[player].Length != 0 || choice < 0 || choice >= Options.Length ||
            prediction is not int guess || guess < 0 || guess >= Options.Length) return false;
        Answers[player] = [choice, guess];
        var other = Answers[1 - player];
        if (other.Length == 0) {
            Turn = 1 - player;
        } else {
            Finished = true;
            var correct = guess == other[0];
            if (correct != (other[1] == choice)) Winner = correct ? player : 1 - player;
        }
        return true;
    }

    private bool Place(int cell) {
        var size = Kind == Three ? 3 : 15;
        if (cell < 0 || cell >= size * size) return false;
        // 三子棋先在空位落子，再移走最早的棋子。完整落子记录保留给两端重放。
        var from = Kind == Three ? Math.Max(0, Moves.Length - 6) : 0;
        if (Moves.AsSpan(from).Contains(cell)) return false;
        Moves = [.. Moves, cell];
        var mine = new HashSet<int>();
        for (var i = Moves.Length - 1; i >= 0 && (Kind == Gomoku || mine.Count < 3); i -= 2)
            mine.Add(Moves[i]);
        WinLine = WinningLine(mine, cell, size, Kind == Three ? 3 : 5);
        if (WinLine.Length != 0) Winner = Turn;
        Finished = Winner != null || Moves.Length == (Kind == Three ? 30 : size * size);
        if (!Finished) Turn = 1 - Turn;
        return true;
    }

    private static readonly (int Row, int Col)[] Directions = [(0, 1), (1, 0), (1, 1), (1, -1)];

    private static int[] WinningLine(HashSet<int> mine, int cell, int size, int target) {
        if (mine.Count < target) return [];
        bool Occupied(int row, int col) =>
            row >= 0 && row < size && col >= 0 && col < size && mine.Contains(row * size + col);
        foreach (var (dr, dc) in Directions) {
            var row = cell / size;
            var col = cell % size;
            while (Occupied(row - dr, col - dc)) {
                row -= dr;
                col -= dc;
            }
            var line = new List<int>();
            while (Occupied(row, col)) {
                line.Add(row * size + col);
                row += dr;
                col += dc;
            }
            if (line.Count >= target) return [.. line];
        }
        return [];
    }

    private static readonly string[][] Questions = [
        ["今晚突然多出两小时，你最想做什么？", "河边吹风", "窝着看电影", "出门吃夜宵", "开车兜风"],
        ["一起旅行，只能带回一样纪念品，你选什么？", "车票", "冰箱贴", "合照", "当地零食"],
        ["累了一天回家，最想收到哪份惊喜？", "一个长长的拥抱", "一桌热饭菜", "一束花", "洗好的碗"],
        ["如果能重放一个瞬间，你会选哪个？", "第一次见面", "第一次牵手", "第一次旅行", "某个平常的晚上"],
        ["把我们的故事拍成电影，会是哪种？", "公路片", "轻喜剧", "生活纪录片", "奇幻冒险片"],
        ["周末醒来发现下雪了，第一件事想干什么？", "去踩雪", "拍张照", "煮一锅热汤", "钻回被窝"],
        ["一起逛夜市，第一站会停在哪儿？", "烤串摊", "甜品车", "手作小店", "套圈摊"],
        ["家里多一小块空地，你想布置成什么？", "阅读角", "迷你花园", "咖啡角", "游戏区"],
        ["在海边待一天，最期待哪个时刻？", "清晨赶海", "午后躺平", "傍晚看日落", "夜里数星星"],
        ["如果我们合开一家小店，你想卖什么？", "鲜花", "面包", "旧书", "深夜小吃"],
        ["没有闹钟的早晨，你会想吃什么？", "豆浆油条", "面包咖啡", "热汤面", "直接吃午饭"],
        ["两个人一起学一件新本事，你选哪样？", "跳舞", "烘焙", "摄影", "陶艺"],
        ["临时决定去旅行，你最想坐什么出发？", "高铁", "自驾车", "飞机", "慢悠悠的船"],
        ["拍一张好玩的合照，你会提议怎么拍？", "一起跳起来", "互扮鬼脸", "拍地上的影子", "复刻旧照片"],
        ["约会赶上大雨，你最想躲进哪里？", "书店", "电影院", "咖啡馆", "火锅店"],
        ["如果只能保留一种晚安仪式，你选什么？", "说句悄悄话", "抱一会儿", "讲今天的趣事", "一起听首歌"],
        ["只带一样东西去草地野餐，你会选什么？", "相机", "风筝", "一盒水果", "铺开就能躺的毯子"],
        ["一起坐很久的车，你最想怎么打发时间？", "聊一路", "看窗外", "靠着睡", "轮流放歌"],
        ["如果拥有一天超能力，你想带我做什么？", "飞到云上", "潜入深海", "穿越到未来", "回到小时候"],
        ["要给一年后的我们寄件礼物，你会选什么？", "手写信", "今天的合照", "一段录音", "两张旅行票"]
    ];
}
