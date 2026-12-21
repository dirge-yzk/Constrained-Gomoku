using System.Diagnostics;
using ConstrainedGomoku;
using ConstrainedGomoku.AI;

/// <summary>
/// 強さの測定。決まった序盤（乱数で数手置いた局面）を先後入れ替えて 2 局ずつ指し、
/// A の得点率・Elo 差（95% 信頼区間）・先手と後手の勝率を出す。
/// 1 局は 1 スレッドで指し、局を並列に回す（物理コア数まで）。
/// </summary>
static class Match
{
    public sealed record GameRecord(int Opening, bool ABlack, GameStatus Status, MoveOutcome LastOutcome, int Moves, double AMaxMs, double BMaxMs,
        List<double> ATimes, List<double> BTimes, string AWorst, string BWorst);

    public static int Run(Options o)
    {
        string specA = o.Str("a", "ab:300");
        string specB = o.Str("b", "v1:300");
        int pairs = Math.Max(1, o.Int("games", 100) / 2);
        int plies = o.Int("plies", 4);
        int seed = o.Int("seed", 1);
        int parallel = o.Int("parallel", Math.Max(1, Environment.ProcessorCount / 2));
        bool verbose = o.Has("verbose");
        var rules = o.Rules();

        Console.WriteLine($"A = {specA} / B = {specB} / {pairs * 2} 局（序盤 {pairs} 通り × 先後）/ 序盤 {plies} 手 / 並列 {parallel}");
        var openings = Enumerable.Range(0, pairs).Select(i => MakeOpening(rules, plies, seed * 100_003 + i)).ToArray();
        var records = new GameRecord[pairs * 2];
        var sw = Stopwatch.StartNew();
        int done = 0;
        Parallel.For(0, pairs * 2, new ParallelOptions { MaxDegreeOfParallelism = parallel }, k =>
        {
            int opening = k / 2;
            bool aBlack = k % 2 == 0;
            var a = PlayerSpec.Create(specA, seed + k);
            var b = PlayerSpec.Create(specB, seed + k + 7919);
            var r = PlayOne(rules, openings[opening], a, b, aBlack, opening);
            records[k] = r;
            int n = Interlocked.Increment(ref done);
            if (verbose)
                lock (records)
                    Console.WriteLine($"[{n,4}] 序盤{opening,4} A={(aBlack ? "黒" : "白")} {r.Moves,3}手 {Describe(r)}");
        });

        Report(records, sw.Elapsed);
        return 0;
    }

    private static GameRecord PlayOne(GameRules rules, Move[] opening, IPlayer a, IPlayer b, bool aBlack, int openingId)
    {
        var game = new Game(rules);
        foreach (var m in opening) game.Play(m);
        double aMax = 0, bMax = 0;
        var aTimes = new List<double>();
        var bTimes = new List<double>();
        string aWorst = "", bWorst = "";
        while (game.Status == GameStatus.Ongoing)
        {
            bool aTurn = (game.ToMove == Stone.Black) == aBlack;
            var p = aTurn ? a : b;
            var sw = Stopwatch.StartNew();
            var m = p.ChooseMove(game);
            double ms = sw.Elapsed.TotalMilliseconds;
            if (aTurn)
            {
                aTimes.Add(ms);
                if (ms > aMax) { aMax = ms; aWorst = $"{game.History.Count + 1} 手目 {PlayerSpec.Info(p)}"; }
            }
            else
            {
                bTimes.Add(ms);
                if (ms > bMax) { bMax = ms; bWorst = $"{game.History.Count + 1} 手目 {PlayerSpec.Info(p)}"; }
            }
            if (!game.IsLegal(m)) throw new InvalidOperationException($"{p.Name} の非合法手 {m}");
            game.Play(m);
        }
        return new GameRecord(openingId, aBlack, game.Status, game.LastOutcome, game.History.Count, aMax, bMax, aTimes, bTimes, aWorst, bWorst);
    }

    /// <summary>中央付近に乱数で plies 手置く。終局・即勝ちの脅威がある局面は作り直す。</summary>
    public static Move[] MakeOpening(GameRules rules, int plies, int seed)
    {
        var rng = new Random(seed);
        int c = rules.BoardSize / 2;
        while (true)
        {
            var g = new Game(rules);
            var moves = new List<Move>();
            bool ok = true;
            for (int i = 0; i < plies && ok; i++)
            {
                Move m;
                int tries = 0;
                do m = new Move(c + rng.Next(-3, 4), c + rng.Next(-3, 4));
                while (!g.IsLegal(m) && ++tries < 100);
                if (!g.IsLegal(m) || g.Play(m) != MoveOutcome.Continue) ok = false;
                moves.Add(m);
            }
            if (ok) return moves.ToArray();
        }
    }

    private static string Describe(GameRecord r)
    {
        if (r.Status == GameStatus.Draw) return "引き分け";
        bool blackWon = r.Status == GameStatus.BlackWon;
        bool aWon = blackWon == r.ABlack;
        string how = r.LastOutcome == MoveOutcome.Lose ? "（自滅）" : "（五）";
        return (aWon ? "A 勝ち" : "B 勝ち") + how;
    }

    private static void Report(GameRecord[] rs, TimeSpan elapsed)
    {
        int n = rs.Length;
        int aWin = 0, bWin = 0, draw = 0, blackWin = 0, whiteWin = 0, suicide = 0;
        int aWinAsBlack = 0, aWinAsWhite = 0, bWinAsBlack = 0, bWinAsWhite = 0;
        foreach (var r in rs)
        {
            if (r.Status == GameStatus.Draw) { draw++; continue; }
            bool blackWon = r.Status == GameStatus.BlackWon;
            if (blackWon) blackWin++; else whiteWin++;
            if (r.LastOutcome == MoveOutcome.Lose) suicide++;
            bool aWon = blackWon == r.ABlack;
            if (aWon) { aWin++; if (r.ABlack) aWinAsBlack++; else aWinAsWhite++; }
            else { bWin++; if (r.ABlack) bWinAsWhite++; else bWinAsBlack++; }
        }
        int half = n / 2;
        double score = (aWin + 0.5 * draw) / n;
        // 1 局の得点（1 / 0.5 / 0）の分散から 95% 区間
        double var = rs.Select(r => GameScore(r)).Select(s => (s - score) * (s - score)).Sum() / Math.Max(1, n - 1);
        double se = Math.Sqrt(var / n);
        double lo = Math.Clamp(score - 1.96 * se, 0.0001, 0.9999), hi = Math.Clamp(score + 1.96 * se, 0.0001, 0.9999);

        Console.WriteLine();
        Console.WriteLine($"A {aWin} 勝 / B {bWin} 勝 / 引分 {draw}   （{elapsed.TotalSeconds:F0} 秒、平均 {rs.Average(r => r.Moves):F1} 手、自滅で決着 {suicide} 局）");
        Console.WriteLine($"A の得点率 {score:P1}  95%区間 [{lo:P1}, {hi:P1}]  Elo 差 {Elo(score):+0;-0} [{Elo(lo):+0;-0}, {Elo(hi):+0;-0}]");
        Console.WriteLine($"先手（黒）勝率 {(double)blackWin / n:P1}  後手（白）勝率 {(double)whiteWin / n:P1}  引分 {(double)draw / n:P1}");
        Console.WriteLine($"  A: 黒番 {aWinAsBlack}/{half} 勝 ({(double)aWinAsBlack / half:P0})  白番 {aWinAsWhite}/{half} 勝 ({(double)aWinAsWhite / half:P0})");
        Console.WriteLine($"  B: 黒番 {bWinAsBlack}/{half} 勝 ({(double)bWinAsBlack / half:P0})  白番 {bWinAsWhite}/{half} 勝 ({(double)bWinAsWhite / half:P0})");
        Console.WriteLine($"1 手の思考時間  A {TimeStats(rs.SelectMany(r => r.ATimes))} / B {TimeStats(rs.SelectMany(r => r.BTimes))}");
        Console.WriteLine($"1 手の最大思考時間  A {rs.Max(r => r.AMaxMs):F0} ms / B {rs.Max(r => r.BMaxMs):F0} ms");
        Console.WriteLine($"  A の最長: {rs.MaxBy(r => r.AMaxMs)!.AWorst}");
        Console.WriteLine($"  B の最長: {rs.MaxBy(r => r.BMaxMs)!.BWorst}");
        int distinct = rs.Select(r => (r.Opening, r.ABlack, r.Moves, r.Status)).Distinct().Count();
        Console.WriteLine($"（区別できる対局 {distinct}/{n}）");
        Console.WriteLine($"GC: 停止合計 {GC.GetTotalPauseDuration().TotalMilliseconds:F0} ms、回数 gen0 {GC.CollectionCount(0)} / gen1 {GC.CollectionCount(1)} / gen2 {GC.CollectionCount(2)}、{(System.Runtime.GCSettings.IsServerGC ? "server" : "workstation")}");
    }

    private static string TimeStats(IEnumerable<double> times)
    {
        var t = times.Order().ToArray();
        if (t.Length == 0) return "-";
        double P(double q) => t[Math.Min(t.Length - 1, (int)(q * t.Length))];
        return $"中央 {P(0.5):F0} / 99% {P(0.99):F0} / 99.9% {P(0.999):F0} ms";
    }

    private static double GameScore(GameRecord r) =>
        r.Status == GameStatus.Draw ? 0.5 : ((r.Status == GameStatus.BlackWon) == r.ABlack ? 1.0 : 0.0);

    private static double Elo(double p)
    {
        p = Math.Clamp(p, 0.001, 0.999);
        return -400 * Math.Log10(1 / p - 1);
    }
}

/// <summary>"種類:持ち時間ms" で対戦者を作る。cpu / v1:300 / ab:300 / mcts:300 など。</summary>
static class PlayerSpec
{
    /// <summary>play / watch の既定の AI（測定でいちばん強かったもの）。</summary>
    public const string Default = "ab";

    public static string Info(IPlayer p) => p switch
    {
        SearchAi s when s.LastReport is { } r => Format(r),
        AlphaBetaAi s when s.LastReport is { } r => Format(r),
        MctsAi s when s.LastReport is { } r => Format(r),
        _ => "",
    };

    private static string Format(SearchReport r) =>
        $"[{r.Reason} 深さ{r.Depth} {r.Nodes}局面 {r.Elapsed.TotalMilliseconds:F0}ms 評価{r.Score}{(r.Detail is null ? "" : " " + r.Detail)}]";

    public static IPlayer Create(string spec, int seed)
    {
        // 種類:持ち時間[:鍵=値,鍵=値]（調整用。例 mctsro:300:rm=20,c=1.5）
        var parts = spec.Split(':');
        string kind = parts[0];
        int ms = parts.Length > 1 ? int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : 300;
        var t = TimeSpan.FromMilliseconds(ms);
        var kv = parts.Length > 2
            ? parts[2].Split(',').Select(s => s.Split('=')).ToDictionary(a => a[0], a => double.Parse(a[1], System.Globalization.CultureInfo.InvariantCulture))
            : new Dictionary<string, double>();
        double D(string k, double v) => kv.TryGetValue(k, out var x) ? x : v;
        if (kind is "mcts" or "mctsro" or "mctsev" or "mctsvcf" or "mctsmt" && kv.Count > 0)
        {
            var d = new MctsOptions();
            return new MctsAi(new MctsOptions
            {
                TimeLimit = t,
                Seed = seed,
                Leaf = kind == "mctsev" ? MctsLeaf.Eval : MctsLeaf.Rollout,
                Threads = kind == "mctsmt" ? Math.Max(2, Environment.ProcessorCount / 2) : (int)D("th", 1),
                RolloutMoves = (int)D("rm", d.RolloutMoves),
                Cpuct = D("c", d.Cpuct),
                PriorTemperature = D("t", d.PriorTemperature),
                EvalScale = D("es", d.EvalScale),
                WideningC = D("wc", d.WideningC),
                WideningAlpha = D("wa", d.WideningAlpha),
                ExpandVcfDepth = (int)D("ev", kind == "mctsvcf" ? 4 : 0),
                ReuseTree = D("ru", 1) > 0,
                EndgameSafeCells = (int)D("eg", d.EndgameSafeCells),
                PrivateCellPenalty = (int)D("pp", d.PrivateCellPenalty),
                Weights = D("ew", 0) == 1 ? EvalWeights.Tuned : null,
                TerritoryWeight = (int)D("tw", d.TerritoryWeight),
            });
        }
        if (kind == "ab" && kv.Count > 0)
        {
            var d = new AlphaBetaOptions();
            return new AlphaBetaAi(new AlphaBetaOptions
            {
                TimeLimit = t,
                Width = (int)D("w", d.Width),
                LeafVcfDepth = (int)D("lv", d.LeafVcfDepth),
                LateMoveReduction = D("lmr", 1) > 0,
                TerritoryWeight = (int)D("tw", d.TerritoryWeight),
                Weights = D("ew", 0) == 1 ? EvalWeights.Tuned : null,
                NextDepthTimeShare = D("nd", d.NextDepthTimeShare),
                VcfTimeShare = D("vs", d.VcfTimeShare),
                EndgameSafeCells = (int)D("eg", d.EndgameSafeCells),
            });
        }
        return kind switch
        {
            "cpu" => new HeuristicCpu(seed),
            "v1" => new SearchAi(new SearchAiOptions { TimeLimit = t }),
            "ab" => new AlphaBetaAi(new AlphaBetaOptions { TimeLimit = t }),
            "abnolmr" => new AlphaBetaAi(new AlphaBetaOptions { TimeLimit = t, LateMoveReduction = false }),
            "ableaf" => new AlphaBetaAi(new AlphaBetaOptions { TimeLimit = t, LeafVcfDepth = 3 }),
            "abw24" => new AlphaBetaAi(new AlphaBetaOptions { TimeLimit = t, Width = 24 }),
            "abw10" => new AlphaBetaAi(new AlphaBetaOptions { TimeLimit = t, Width = 10 }),
            "mcts" or "mctsro" => new MctsAi(new MctsOptions { TimeLimit = t, Seed = seed }),
            "mctsev" => new MctsAi(new MctsOptions { TimeLimit = t, Seed = seed, Leaf = MctsLeaf.Eval }),
            "mctsvcf" => new MctsAi(new MctsOptions { TimeLimit = t, Seed = seed, ExpandVcfDepth = 4 }),
            // 並列版（実際の対局用）。強さの測定では 1 局ずつ直列に回すこと（--parallel 1）
            "mctsmt" => new MctsAi(new MctsOptions { TimeLimit = t, Seed = seed, Threads = Math.Max(2, Environment.ProcessorCount / 2) }),
            _ => throw new ArgumentException($"知らない対戦者: {spec}"),
        };
    }
}
