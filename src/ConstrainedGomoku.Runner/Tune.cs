using System.Collections.Concurrent;
using ConstrainedGomoku;
using ConstrainedGomoku.AI;

/// <summary>
/// Texel tuning：自己対戦の棋譜の局面ごとに「手番側が最後に勝ったか」を記録し、
/// 評価（窓の形の重み・特徴量 ＋ 陣地の重み × 陣地の差）を勝率の予測としてロジスティック回帰で合わせる。
/// 評価の大きさ（散らばり）は今の評価にそろえて整数に丸める。
/// </summary>
static class Tune
{
    private const int F = EvalWeights.Count + 1;   // 最後は陣地

    public static int Run(Options o)
    {
        var rules = o.Rules();
        int games = o.Int("games", 2000), seed = o.Int("seed", 31), parallel = o.Int("parallel", Math.Max(1, Environment.ProcessorCount / 2));
        string ai = o.Str("ai", "ab:50");
        int skip = o.Int("skip", 8);

        var data = new ConcurrentBag<(double[] F, double Y)>();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int done = 0;
        Parallel.For(0, games, new ParallelOptions { MaxDegreeOfParallelism = parallel }, i =>
        {
            var a = PlayerSpec.Create(ai, seed * 7919 + 2 * i);
            var b = PlayerSpec.Create(ai, seed * 7919 + 2 * i + 1);
            var game = new Game(rules);
            foreach (var m in Match.MakeOpening(rules, 4, seed * 100_003 + i)) game.Play(m);
            var snaps = new List<(double[] F, Stone ToMove)>();
            while (game.Status == GameStatus.Ongoing)
            {
                if (game.History.Count >= skip)
                {
                    var pos = new Position(game.Board, rules, game.ToMove, trackMoveScores: false);
                    byte me = pos.ToMove;
                    // 静かな局面（どちらにも勝ち点が無い）だけ使う
                    if (pos.WinCount(me) == 0 && pos.WinCount(Position.Opp(me)) == 0)
                    {
                        var f = new double[F];
                        pos.EvalFeatures(me, f);
                        snaps.Add((f, game.ToMove));
                    }
                }
                var p = game.ToMove == Stone.Black ? a : b;
                game.Play(p.ChooseMove(game));
            }
            var winner = game.Winner;
            foreach (var (f, side) in snaps)
                data.Add((f, winner == Stone.Empty ? 0.5 : winner == side ? 1 : 0));
            int n = Interlocked.Increment(ref done);
            if (n % 200 == 0) Console.Error.WriteLine($"{n}/{games} 局（{sw.Elapsed.TotalSeconds:F0} 秒、局面 {data.Count}）");
        });
        var set = data.ToArray();
        Console.WriteLine($"{games} 局・{set.Length} 局面（{sw.Elapsed.TotalSeconds:F0} 秒、{ai}）");

        var legacy = EvalWeights.Legacy.ToArray().Select(v => (double)v).Append(new AlphaBetaOptions().TerritoryWeight).ToArray();
        // 今の評価：縮尺 K だけ合わせたときの損失
        double kLegacy = FitScale(set, legacy);
        double lossLegacy = Loss(set, legacy, kLegacy);

        // 特徴量を標準化して、重みを勾配法（Adam）で合わせる
        var sd = new double[F];
        for (int j = 0; j < F; j++)
            sd[j] = Math.Sqrt(set.Average(d => d.F[j] * d.F[j])) + 1e-9;
        var w = new double[F];
        for (int j = 0; j < F; j++) w[j] = legacy[j] * kLegacy * sd[j];
        var m1 = new double[F];
        var m2 = new double[F];
        const double lr = 0.01, b1 = 0.9, b2 = 0.999;
        for (int it = 1; it <= 3000; it++)
        {
            var g = new double[F];
            foreach (var (f, y) in set)
            {
                double z = 0;
                for (int j = 0; j < F; j++) z += w[j] * f[j] / sd[j];
                double e = Sigmoid(z) - y;
                for (int j = 0; j < F; j++) g[j] += e * f[j] / sd[j];
            }
            for (int j = 0; j < F; j++)
            {
                g[j] /= set.Length;
                m1[j] = b1 * m1[j] + (1 - b1) * g[j];
                m2[j] = b2 * m2[j] + (1 - b2) * g[j] * g[j];
                double mh = m1[j] / (1 - Math.Pow(b1, it)), vh = m2[j] / (1 - Math.Pow(b2, it));
                w[j] -= lr * mh / (Math.Sqrt(vh) + 1e-8);
            }
        }
        var raw = new double[F];
        for (int j = 0; j < F; j++) raw[j] = w[j] / sd[j];
        double lossTuned = Loss(set, raw, 1);

        // 大きさを今の評価にそろえる（予測値の散らばりを同じにする）
        double s = Spread(set, legacy) / Spread(set, raw);
        var tuned = raw.Select(v => (int)Math.Round(v * s)).ToArray();
        double lossRounded = Loss(set, tuned.Select(v => (double)v).ToArray(), FitScale(set, tuned.Select(v => (double)v).ToArray()));

        string[] names = ["One", "TwoBase", "TwoPerGood", "ThreeDead", "ThreeBase", "ThreePerGood", "FourThreat", "FourOther", "Territory"];
        Console.WriteLine($"損失（対数）  今の重み {lossLegacy:F5}  合わせた重み {lossTuned:F5}  整数に丸めて {lossRounded:F5}");
        for (int j = 0; j < F; j++) Console.WriteLine($"  {names[j],-13} {legacy[j],6}  →  {tuned[j],6}");
        return 0;
    }

    private static double Sigmoid(double z) => 1 / (1 + Math.Exp(-z));

    private static double Dot(double[] f, double[] w)
    {
        double z = 0;
        for (int j = 0; j < F; j++) z += w[j] * f[j];
        return z;
    }

    private static double Loss((double[] F, double Y)[] set, double[] w, double k)
    {
        double l = 0;
        foreach (var (f, y) in set)
        {
            double p = Math.Clamp(Sigmoid(k * Dot(f, w)), 1e-12, 1 - 1e-12);
            l -= y * Math.Log(p) + (1 - y) * Math.Log(1 - p);
        }
        return l / set.Length;
    }

    /// <summary>重みを固定して、縮尺 k だけを黄金分割探索で合わせる。</summary>
    private static double FitScale((double[] F, double Y)[] set, double[] w)
    {
        double lo = 1e-5, hi = 1;
        for (int i = 0; i < 60; i++)
        {
            double a = lo + (hi - lo) * 0.382, b = lo + (hi - lo) * 0.618;
            if (Loss(set, w, a) < Loss(set, w, b)) hi = b; else lo = a;
        }
        return (lo + hi) / 2;
    }

    private static double Spread((double[] F, double Y)[] set, double[] w) =>
        Math.Sqrt(set.Average(d => Math.Pow(Dot(d.F, w), 2)));
}
