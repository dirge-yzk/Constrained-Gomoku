using System.Diagnostics;
using ConstrainedGomoku;
using ConstrainedGomoku.AI;

/// <summary>高速盤面の操作ごとの速さを測る（最適化の確認用）。</summary>
static class Bench
{
    public static int Run(Options o)
    {
        var rules = o.Rules();
        // 中盤の局面を簡易 CPU 同士で作る
        var game = new Game(rules);
        var cpu = new HeuristicCpu(o.Int("seed", 1), noise: 30);
        for (int i = 0; i < o.Int("plies", 30) && game.Status == GameStatus.Ongoing; i++) game.Play(cpu.ChooseMove(game));
        var pos = new Position(game.Board, rules, game.ToMove);
        var cands = new List<int>();
        pos.Candidates(cands);
        Console.WriteLine($"{game.History.Count} 手目の局面、候補 {cands.Count} 点");
        int n = 200_000;

        foreach (var spec in new[] { "ab:300", "mcts:300" })
        {
            var ai = PlayerSpec.Create(spec, 1);
            ai.ChooseMove(game);   // JIT と初回の確保を除く
            long b0 = GC.GetTotalAllocatedBytes(true);
            int g0 = GC.CollectionCount(0), g2 = GC.CollectionCount(2);
            var pause0 = GC.GetTotalPauseDuration();
            const int moves = 5;
            for (int i = 0; i < moves; i++) ai.ChooseMove(game);
            Console.WriteLine($"{spec,-10} 1 手あたり確保 {(GC.GetTotalAllocatedBytes(true) - b0) / moves / 1e6:F1} MB、" +
                $"GC gen0 {GC.CollectionCount(0) - g0} 回 / gen2 {GC.CollectionCount(2) - g2} 回、停止 {(GC.GetTotalPauseDuration() - pause0).TotalMilliseconds:F0} ms（{moves} 手）");
        }
        if (o.Has("alloc-only")) return 0;

        Time("Make+Unmake", n, () =>
        {
            for (int i = 0; i < n; i++) { pos.Make(cands[i % cands.Count]); pos.Unmake(); }
        });
        var lite = new Position(game.Board, rules, game.ToMove, trackMoveScores: false);
        Time("Make+Unmake（手の点を保たない）", n, () =>
        {
            for (int i = 0; i < n; i++) { lite.Make(cands[i % cands.Count]); lite.Unmake(); }
        });
        Time("Candidates", n, () =>
        {
            for (int i = 0; i < n; i++) pos.Candidates(cands);
        });
        Time("MoveScore(全候補, 覚えあり)", n / 50, () =>
        {
            for (int i = 0; i < n / 50; i++) foreach (var p in cands) pos.MoveScore(p, Position.Black);
        });
        Time("Make+全候補MoveScore+Unmake", n / 50, () =>
        {
            for (int i = 0; i < n / 50; i++)
            {
                pos.Make(cands[i % cands.Count]);
                foreach (var p in cands) if (pos.IsEmpty(p)) pos.MoveScore(p, Position.White);
                pos.Unmake();
            }
        });
        Time("FindWinCells", n, () =>
        {
            for (int i = 0; i < n; i++) pos.FindWinCells(Position.Black, out _, out _);
        });
        Time("Evaluate", n, () =>
        {
            for (int i = 0; i < n; i++) pos.Evaluate(Position.Black);
        });
        return 0;
    }

    private static void Time(string name, int n, Action a)
    {
        a(); // 温める
        var sw = Stopwatch.StartNew();
        a();
        Console.WriteLine($"{name,-32} {sw.Elapsed.TotalMilliseconds * 1000 / n,8:F2} µs/回");
    }
}
