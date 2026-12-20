using System.Diagnostics;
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
    case "arena": return Arena(opts);
    case "watch": return Watch(opts);
    case "play": return Play(opts);
    default:
        Console.WriteLine("""
            使い方:
              arena  [--games N] [--time ms] [--seed n] [--cpu-time ms]
                     SearchAi と HeuristicCpu を先後入れ替えて N 局。
                     --cpu-time を付けると相手も SearchAi（その持ち時間）にする。
              watch  [--time ms] [--seed n]   1 局を盤面つきで表示する。
              play   [--time ms] [--white]    人 対 SearchAi（H8 のように入力。undo / quit）。
            共通: [--overline win|neutral|lose] [--four-first]（五と四を同時に作ったら負け）
            """);
        return command == "help" ? 0 : 1;
}

static int Arena(Options o)
{
    int games = o.Int("games", 10);
    int seed = o.Int("seed", 1);
    var rules = o.Rules();
    int aiWins = 0, cpuWins = 0, draws = 0;
    long totalMoves = 0;
    double maxMs = 0, sumMs = 0;
    long aiMoves = 0;
    string maxAt = "";
    var reasons = new Dictionary<string, int>();
    for (int g = 0; g < games; g++)
    {
        var ai = new SearchAi(new SearchAiOptions { TimeLimit = TimeSpan.FromMilliseconds(o.Int("time", 300)) });
        IPlayer opponent = o.Has("cpu-time")
            ? new SearchAi(new SearchAiOptions { TimeLimit = TimeSpan.FromMilliseconds(o.Int("cpu-time", 300)) })
            : new HeuristicCpu(seed + g);
        bool aiBlack = g % 2 == 0;
        var game = new Game(rules);
        // 序盤を散らすため、最初の 2 手は乱数で中央付近に置く
        var rng = new Random(seed * 1000 + g);
        for (int i = 0; i < 2; i++)
        {
            Move m;
            do m = new Move(rules.BoardSize / 2 + rng.Next(-2, 3), rules.BoardSize / 2 + rng.Next(-2, 3));
            while (!game.IsLegal(m));
            game.Play(m);
        }
        while (game.Status == GameStatus.Ongoing)
        {
            bool aiTurn = (game.ToMove == Stone.Black) == aiBlack;
            var p = aiTurn ? ai : opponent;
            var sw = Stopwatch.StartNew();
            var m = p.ChooseMove(game);
            sw.Stop();
            if (aiTurn)
            {
                aiMoves++;
                sumMs += sw.Elapsed.TotalMilliseconds;
                var r = ai.LastReport!.Reason;
                if (sw.Elapsed.TotalMilliseconds > maxMs)
                {
                    maxMs = sw.Elapsed.TotalMilliseconds;
                    maxAt = $"第{g + 1}局 {game.History.Count + 1}手目 {r} 深さ{ai.LastReport.Depth}";
                }
                reasons[r] = reasons.GetValueOrDefault(r) + 1;
            }
            if (!game.IsLegal(m)) throw new InvalidOperationException($"{p.Name} の非合法手 {m}");
            game.Play(m);
        }
        totalMoves += game.History.Count;
        var aiColor = aiBlack ? Stone.Black : Stone.White;
        string result;
        if (game.Status == GameStatus.Draw) { draws++; result = "引き分け"; }
        else if (game.Winner == aiColor) { aiWins++; result = "AI 勝ち"; }
        else { cpuWins++; result = "相手 勝ち"; }
        string how = game.LastOutcome == MoveOutcome.Lose ? "（四で自滅）" : game.LastOutcome == MoveOutcome.Win ? "（五）" : "";
        Console.WriteLine($"第{g + 1,3}局 AI={(aiBlack ? "黒" : "白")} {game.History.Count,3}手 {result}{how}");
    }
    Console.WriteLine();
    Console.WriteLine($"AI {aiWins} 勝 / 相手 {cpuWins} 勝 / 引分 {draws}  平均 {(double)totalMoves / games:F1} 手");
    Console.WriteLine($"AI の思考時間 平均 {sumMs / Math.Max(1, aiMoves):F0} ms / 最大 {maxMs:F0} ms（{maxAt}）");
    Console.WriteLine("AI の手の内訳: " + string.Join(", ", reasons.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key}={kv.Value}")));
    return 0;
}

static int Watch(Options o)
{
    var rules = o.Rules();
    var game = new Game(rules);
    var ai = new SearchAi(new SearchAiOptions { TimeLimit = TimeSpan.FromMilliseconds(o.Int("time", 500)) });
    var cpu = new HeuristicCpu(o.Int("seed", 1));
    while (game.Status == GameStatus.Ongoing)
    {
        var p = game.ToMove == Stone.Black ? (IPlayer)ai : cpu;
        var m = p.ChooseMove(game);
        game.Play(m);
        string info = p == ai ? $"  [{ai.LastReport!.Reason} d={ai.LastReport.Depth} n={ai.LastReport.Nodes} s={ai.LastReport.Score}]" : "";
        Console.WriteLine($"{game.History.Count}. {(game.ToMove == Stone.White ? "黒" : "白")}({p.Name}) {m}{info}");
    }
    Console.WriteLine(game.Board.Render(game.LastMove));
    Console.WriteLine(Describe(game));
    return 0;
}

static int Play(Options o)
{
    var rules = o.Rules();
    var game = new Game(rules);
    var ai = new SearchAi(new SearchAiOptions { TimeLimit = TimeSpan.FromMilliseconds(o.Int("time", 1000)) });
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
            var r = ai.LastReport!;
            Console.WriteLine($"AI: {m}  [{r.Reason} 深さ{r.Depth} {r.Nodes}局面 {r.Elapsed.TotalMilliseconds:F0}ms]");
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

    public GameRules Rules()
    {
        var overline = _map.GetValueOrDefault("overline") switch
        {
            "neutral" => OverlineRule.Neutral,
            "lose" => OverlineRule.Lose,
            _ => OverlineRule.Win,
        };
        return new GameRules { Overline = overline, FiveBeatsFour = !Has("four-first") };
    }
}
