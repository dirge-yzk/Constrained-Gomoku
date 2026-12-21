using System.Globalization;
using ConstrainedGomoku;
using ConstrainedGomoku.AI;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
Console.OutputEncoding = System.Text.Encoding.UTF8;

var opts = Options.Parse(args.Skip(1).ToArray());
string command = args.Length > 0 ? args[0] : "help";
switch (command)
{
    case "match": return Match.Run(opts);
    case "watch": return Watch(opts);
    case "play": return Play(opts);
    case "bench": return Bench.Run(opts);
    case "tune": return Tune.Run(opts);
    default:
        Console.WriteLine("""
            使い方（対戦者は 種類:持ち時間ms[:鍵=値,…]。種類 = ab（既定）/ mcts / mctsmt（並列）/ v1 / cpu）:
              match  [--a ab:300] [--b v1:300] [--games 100] [--plies 4] [--seed 1] [--parallel 8] [--verbose]
                     決まった序盤を先後入れ替えて指し、A の得点率・Elo 差・先手/後手の勝率を出す。
              watch  [--black ab:500] [--white cpu]   1 局を手順と盤面つきで表示する。
              play   [--ai ab:1000] [--white]         人 対 AI（H8 のように入力。undo / quit）。
              bench                                    高速盤面の操作ごとの速さを測る。
              tune   [--ai ab:50] [--games 2000]       自己対戦の棋譜から評価の重みを合わせる（Texel tuning）。
            共通: [--overline win|neutral|lose] [--four-first]（五と四を同時に作ったら負け）
              [--size 15]（盤の一辺） [--adjacent]（石の隣にしか置けない）
            """);
        return command == "help" ? 0 : 1;
}

static int Watch(Options o)
{
    var rules = o.Rules();
    var game = new Game(rules);
    var black = PlayerSpec.Create(o.Str("black", PlayerSpec.Default + ":500"), o.Int("seed", 1));
    var white = PlayerSpec.Create(o.Str("white", "cpu"), o.Int("seed", 1) + 1);
    while (game.Status == GameStatus.Ongoing)
    {
        var p = game.ToMove == Stone.Black ? black : white;
        var m = p.ChooseMove(game);
        game.Play(m);
        Console.WriteLine($"{game.History.Count}. {(game.ToMove == Stone.White ? "黒" : "白")}({p.Name}) {m}  {PlayerSpec.Info(p)}");
    }
    Console.WriteLine(game.Board.Render(game.LastMove));
    Console.WriteLine(Describe(game));
    return 0;
}

static int Play(Options o)
{
    var rules = o.Rules();
    var game = new Game(rules);
    var ai = PlayerSpec.Create(o.Str("ai", PlayerSpec.Default + ":1000"), o.Int("seed", 1));
    var human = o.Has("white") ? Stone.White : Stone.Black;
    Console.WriteLine($"あなたは{(human == Stone.Black ? "黒(X)・先手" : "白(O)・後手")}。ちょうど 4 つ並べたら負け、5 つで勝ち。");
    while (game.Status == GameStatus.Ongoing)
    {
        if (game.ToMove == human)
        {
            Console.WriteLine(game.Board.Render(game.LastMove));
            Console.Write("手 > ");
            var line = Console.ReadLine();
            if (line is null || line.Trim() == "quit") return 0;
            if (line.Trim() == "undo")
            {
                if (game.History.Count >= 2) { game.Undo(); game.Undo(); }
                continue;
            }
            if (!Move.TryParse(line, rules.BoardSize, out var m) || !game.IsLegal(m))
            {
                Console.WriteLine("打てない手。例: H8");
                continue;
            }
            game.Play(m);
        }
        else
        {
            var m = ai.ChooseMove(game);
            game.Play(m);
            Console.WriteLine($"AI: {m}  {PlayerSpec.Info(ai)}");
        }
    }
    Console.WriteLine(game.Board.Render(game.LastMove));
    Console.WriteLine(Describe(game));
    return 0;
}

static string Describe(Game g)
{
    if (g.Status == GameStatus.Draw) return "引き分け（盤が埋まった）";
    string winner = g.Winner == Stone.Black ? "黒" : "白";
    string why = g.LastOutcome == MoveOutcome.Lose ? "相手が 4 つ並べた（または負けの長連）" : "5 つ並べた";
    return $"{winner}の勝ち：{why}";
}

sealed class Options
{
    private readonly Dictionary<string, string?> _map = new();

    public static Options Parse(string[] args)
    {
        var o = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal)) continue;
            string key = args[i][2..];
            string? val = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : null;
            o._map[key] = val;
        }
        return o;
    }

    public bool Has(string key) => _map.ContainsKey(key);

    public int Int(string key, int fallback) =>
        _map.TryGetValue(key, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : fallback;

    public string Str(string key, string fallback) => _map.TryGetValue(key, out var v) && v is not null ? v : fallback;

    public GameRules Rules()
    {
        var overline = _map.GetValueOrDefault("overline") switch
        {
            "neutral" => OverlineRule.Neutral,
            "lose" => OverlineRule.Lose,
            _ => OverlineRule.Win,
        };
        return new GameRules
        {
            Overline = overline,
            FiveBeatsFour = !Has("four-first"),
            BoardSize = Int("size", 15),
            AdjacentOnly = Has("adjacent"),
        };
    }
}
