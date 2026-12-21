using System.Diagnostics;

namespace ConstrainedGomoku.AI;

/// <summary>MCTS の葉の値の出し方。</summary>
public enum MctsLeaf
{
    /// <summary>静的評価（窓の形）を tanh で [-1,1] にした値。</summary>
    Eval,
    /// <summary>規則を守る速いプレイアウト（勝つ・塞ぐ・自滅しない、上位の手から乱択）を数手指してから評価。</summary>
    Rollout,
}

public sealed record MctsOptions
{
    public TimeSpan TimeLimit { get; init; } = TimeSpan.FromMilliseconds(1000);
    /// <summary>PUCT の探索係数。</summary>
    public double Cpuct { get; init; } = 1.2;
    /// <summary>事前確率 softmax(手の点 / T) の温度。</summary>
    public double PriorTemperature { get; init; } = 60;
    /// <summary>評価値を tanh(e / scale) で勝率風の値にするときの尺度。</summary>
    public double EvalScale { get; init; } = 150;
    public MctsLeaf Leaf { get; init; } = MctsLeaf.Rollout;
    public int RolloutMoves { get; init; } = 12;
    /// <summary>漸進的拡大：子の数 ≦ ceil(WideningC × 訪問数^WideningAlpha)。</summary>
    public double WideningC { get; init; } = 2.0;
    public double WideningAlpha { get; init; } = 0.5;
    /// <summary>根で読む VCF の深さと、それに使う時間の割合。</summary>
    public int VcfDepth { get; init; } = 20;
    public double VcfTimeShare { get; init; } = 0.15;
    /// <summary>葉を広げるときに手番側の短い VCF を読む深さ（0 で読まない）。見つかれば勝ちと証明する。</summary>
    public int ExpandVcfDepth { get; init; } = 0;
    /// <summary>自分だけの安全点（相手が置くと負ける点）に打つ手の減点（事前確率とプレイアウトの手選び）。</summary>
    public int PrivateCellPenalty { get; init; } = 0;
    /// <summary>安全な空点（どちらかが置ける点）がこの数以下なら、プレイアウトを最後まで指す（0 で使わない）。</summary>
    public int EndgameSafeCells { get; init; } = 0;
    /// <summary>評価に足す「自分だけの安全点の差」の重み（プレイアウトの終わりと葉の評価で使う）。</summary>
    /// <summary>窓の形の点数（null で既定）。</summary>
    public EvalWeights? Weights { get; init; }
    public int TerritoryWeight { get; init; } = 40;
    /// <summary>前の手で育てた木のうち、実際に進んだ先の部分木を次の手で使い回す。</summary>
    public bool ReuseTree { get; init; } = true;
    /// <summary>並列に育てる木の数（根並列）。1 なら 1 スレッド。強さの測定は 1 で行う。</summary>
    public int Threads { get; init; } = 1;
    public int? Seed { get; init; }
}

/// <summary>
/// モンテカルロ木探索 AI（PUCT ＋ 漸進的拡大 ＋ MCTS-Solver ＋ 規則を守るプレイアウト）。
/// このルールは「塞ぐしかない」一本道が多いので、木の中でも
/// 勝ち点があれば勝ち、相手の勝ち点が 1 つなら塞ぐ手だけ、2 つ以上なら負け、と規則で枝を切り、
/// 勝ち負けが確定した節は証明済みとして親へ伝える。根では VCF と相手の VCF 潰しを先に調べる。
/// Threads ≧ 2 なら独立した木を並行して育て、根の手ごとの訪問数を合算して選ぶ。
/// </summary>
public sealed class MctsAi : IPlayer
{
    private readonly MctsOptions _opt;
    private readonly Stopwatch _sw = new();
    private readonly VcfSearch _vcf;
    private readonly Worker[] _workers;
    private Position _pos = null!;
    private long _iterations;
    private int _maxDepth;
    private TimeSpan _treeStart;

    public MctsAi(MctsOptions? options = null)
    {
        _opt = options ?? new MctsOptions();
        _vcf = new VcfSearch(_opt.VcfDepth);
        int seed = _opt.Seed ?? Environment.TickCount;
        _workers = Enumerable.Range(0, Math.Max(1, _opt.Threads)).Select(i => new Worker(_opt, seed + 7919 * i)).ToArray();
    }

    public string Name => "MctsAi";
    public MctsOptions Options => _opt;
    public SearchReport? LastReport { get; private set; }

    public Move ChooseMove(Game game)
    {
        if (game.Status != GameStatus.Ongoing) throw new InvalidOperationException("対局は終わっている。");
        _sw.Restart();
        _iterations = 0;
        _maxDepth = 0;
        _treeStart = TimeSpan.Zero;
        _vcf.Nodes = 0;
        _pos = new Position(game.Board, game.Rules, game.ToMove, weights: _opt.Weights);
        byte me = _pos.ToMove;

        if (Tactics.Immediate(_pos, out var safe) is { } quick) return Finish(quick.Move, quick.Reason, quick.Score);

        _vcf.Reset(_pos);
        _vcf.Clock = _sw;
        _vcf.Nodes = 0;
        _vcf.Deadline = Scale(_opt.TimeLimit, _opt.VcfTimeShare);
        if (_vcf.Find(_opt.VcfDepth, out int vcfMove)) return Finish(vcfMove, "vcf", Tactics.WinScore);

        var root = safe.OrderByDescending(p => _pos.MoveScore(p, me)).ToList();
        string reason = "mcts";
        if (_vcf.FilterAgainstOpponent(root, _opt.VcfDepth, Scale(_opt.TimeLimit, _opt.VcfTimeShare * 3)) is { } kept)
        {
            root = kept;
            reason = "defend-vcf";
        }
        _vcf.ClearCache();
        if (root.Count == 1) return Finish(root[0], reason, 0);

        _treeStart = _sw.Elapsed;
        // 相手の VCF で候補を絞ったときは、前の木の子と候補が食い違うので使い回さない
        foreach (var w in _workers) w.Start(game, root, _sw, Tactics.SafeLimit(_opt.TimeLimit), allowReuse: reason == "mcts" && _opt.ReuseTree);
        if (_workers.Length == 1) _workers[0].Run();
        else Parallel.ForEach(_workers, new ParallelOptions { MaxDegreeOfParallelism = _workers.Length }, w => w.Run());

        // 根の手ごとに合算：どれかの木で勝ち確定 → その手。負け確定（全部の木で）は避け、訪問数最大。
        var visits = new Dictionary<int, (long N, double W, bool Win, int Lost)>();
        foreach (var w in _workers)
        {
            _iterations += w.Iterations;
            _maxDepth = Math.Max(_maxDepth, w.MaxDepth);
            foreach (var c in w.RootChildren)
            {
                var v = visits.GetValueOrDefault(c.Move);
                visits[c.Move] = (v.N + c.N, v.W + c.W, v.Win || c.Proven == 1, v.Lost + (c.Proven == -1 ? 1 : 0));
            }
        }
        var win = visits.Where(kv => kv.Value.Win).Select(kv => (int?)kv.Key).FirstOrDefault();
        if (win is { } wm) return Finish(wm, "mcts-proven", Tactics.WinScore);
        // VCF で時間を使い切り、木を 1 回も広げられなかったときは並べ替えの先頭
        if (visits.Count == 0) return Finish(root[0], reason, 0);
        var ordered = visits.OrderByDescending(kv => kv.Value.N).ToList();
        var best = ordered.FirstOrDefault(kv => kv.Value.Lost == 0);
        if (best.Equals(default(KeyValuePair<int, (long, double, bool, int)>))) best = ordered[0];
        int score = best.Value.N > 0 ? (int)(best.Value.W / best.Value.N * 1000) : 0;
        return Finish(best.Key, reason, score);
    }

    private Move Finish(int p, string reason, int score)
    {
        var m = _pos.ToMoveStruct(p);
        LastReport = new SearchReport(m, reason, _maxDepth, _iterations + _vcf.Nodes, score, _sw.Elapsed)
        {
            Detail = _treeStart > TimeSpan.Zero
                ? $"VCF {_treeStart.TotalMilliseconds:F0}ms / 木 {(_sw.Elapsed - _treeStart).TotalMilliseconds:F0}ms {_iterations}回 再利用{_workers.Sum(w => w.ReusedVisits)}"
                : null,
        };
        return m;
    }

    private static TimeSpan Scale(TimeSpan t, double f) => TimeSpan.FromTicks((long)(t.Ticks * f));

    private sealed class Node
    {
        public int Move;
        public Node? Parent;
        public List<Node>? Children;
        public int[]? Pending;
        public float[]? PendingPrior;
        public int PendingIndex;
        public int N;
        public double W;          // この節の手を指した側から見た価値の合計
        public float Prior;
        public sbyte Proven;      // +1: この手を指した側の勝ち確定 / -1: 負け確定
        public bool Draw;
        public bool Expanded;

        public bool HasPending => Pending is not null && PendingIndex < Pending.Length;
    }

    /// <summary>1 本の木を育てる者。自分の盤と乱数を持つので、並列に動かせる。</summary>
    private sealed class Worker
    {
        private readonly MctsOptions _opt;
        private readonly Random _rng;
        private readonly VcfSearch _vcf;
        private readonly List<int> _tmp = [];
        private readonly List<(int P, int S)> _scored = [];
        private Position _pos = null!;
        private Node _root = null!;
        private Stopwatch _clock = null!;
        private TimeSpan _deadline;

        public Worker(MctsOptions opt, int seed)
        {
            _opt = opt;
            _rng = new Random(seed);
            _vcf = new VcfSearch(Math.Max(1, opt.ExpandVcfDepth));
        }

        public long Iterations { get; private set; }
        public int MaxDepth { get; private set; }
        public List<Node> RootChildren => _root.Children ?? [];

        public int ReusedVisits { get; private set; }

        public void Start(Game game, List<int> rootMoves, Stopwatch clock, TimeSpan deadline, bool allowReuse)
        {
            _pos = new Position(game.Board, game.Rules, game.ToMove, weights: _opt.Weights);
            _clock = clock;
            _deadline = deadline;
            Iterations = 0;
            MaxDepth = 0;
            ReusedVisits = 0;

            // 前回の木で「自分の手 → 相手の手」と進んだ先が育っていれば、それを根にする
            Node? reused = null;
            var h = game.History;
            if (allowReuse && _root is not null && h.Count == _prevHistory.Count + 2
                && h.Take(_prevHistory.Count).SequenceEqual(_prevHistory))
            {
                int mine = _pos.Index(h[^2]), theirs = _pos.Index(h[^1]);
                var a = _root.Children?.FirstOrDefault(c => c.Move == mine);
                var b = a?.Children?.FirstOrDefault(c => c.Move == theirs);
                if (b is { Expanded: true, Proven: 0, Draw: false, Pending: not null }
                    && b.Pending.Length == rootMoves.Count && b.Pending.All(rootMoves.Contains))
                    reused = b;
            }
            _prevHistory = h.ToList();
            if (reused is not null)
            {
                reused.Parent = null;
                _root = reused;
                ReusedVisits = reused.N;
                return;
            }
            _root = new Node { Move = -1, Expanded = true };
            SetPending(_root, rootMoves, _pos.ToMove);
        }

        private List<Move> _prevHistory = [];

        public void Run()
        {
            while (_clock.Elapsed < _deadline)
            {
                // 時計の確認は数十 ns と軽いので、こまめに見る（序盤は 1 回の反復が 0.3ms ほどかかる）
                for (int i = 0; i < 4; i++) Iterate();
                if (_root.Proven != 0) break;
            }
        }

        private void Iterate()
        {
            Iterations++;
            var node = _root;
            int depth = 0;
            double value;
            while (true)
            {
                if (node.Proven != 0) { value = node.Proven; break; }
                if (node.Draw) { value = 0; break; }
                if (!node.Expanded)
                {
                    Expand(node);
                    if (node.Proven != 0) value = node.Proven;
                    else if (node.Draw) value = 0;
                    else value = -LeafValue(); // 葉の手番側の値 → この節の手を指した側の値
                    break;
                }
                var child = Select(node);
                if (child is null)
                {
                    // 子が全部負け確定（Select が null を返すのはこの時だけ）
                    value = node.Proven;
                    break;
                }
                _pos.Make(child.Move);
                node = child;
                depth++;
            }
            if (depth > MaxDepth) MaxDepth = depth;

            // 逆伝播（＋証明の伝播）
            for (var n = node; n is not null; n = n.Parent)
            {
                n.N++;
                n.W += value;
                value = -value;
                var parent = n.Parent;
                if (parent is null) break;
                if (n.Proven == 1 && parent.Proven == 0) parent.Proven = -1;
                else if (n.Proven == -1 && parent.Proven == 0 && !parent.HasPending && parent.Children!.All(c => c.Proven == -1))
                    parent.Proven = 1;
                _pos.Unmake();
            }
        }

        private Node? Select(Node node)
        {
            // 漸進的拡大
            int allowed = (int)Math.Ceiling(_opt.WideningC * Math.Pow(node.N + 1, _opt.WideningAlpha));
            node.Children ??= [];
            while (node.Children.Count < allowed && node.HasPending)
            {
                int i = node.PendingIndex++;
                node.Children.Add(new Node { Move = node.Pending![i], Prior = node.PendingPrior![i], Parent = node });
            }

            Node? best = null;
            double bestScore = double.NegativeInfinity;
            double sqrtN = Math.Sqrt(node.N + 1);
            foreach (var c in node.Children)
            {
                if (c.Proven == 1) return c;
                if (c.Proven == -1) continue;
                double q = c.N > 0 ? c.W / c.N : 0;
                double u = _opt.Cpuct * c.Prior * sqrtN / (1 + c.N);
                if (q + u > bestScore) { bestScore = q + u; best = c; }
            }
            if (best is null)
            {
                if (node.HasPending)
                {
                    // 広げた子が全部負けなら、次の候補を広げる
                    int i = node.PendingIndex++;
                    var c = new Node { Move = node.Pending![i], Prior = node.PendingPrior![i], Parent = node };
                    node.Children.Add(c);
                    return c;
                }
                node.Proven = 1;
            }
            return best;
        }

        /// <summary>節を広げる。手番側（この節の手を指した側の相手）の候補を規則で絞る。</summary>
        private void Expand(Node node)
        {
            node.Expanded = true;
            byte me = _pos.ToMove, opp = Position.Opp(me);
            if (_pos.WinCount(me) > 0) { node.Proven = -1; return; }
            if (_pos.IsFull) { node.Draw = true; return; }
            int oppWins = _pos.FindWinCells(opp, out int g, out _);
            if (oppWins >= 2) { node.Proven = 1; return; }
            if (oppWins == 1)
            {
                if (_pos.Status(g, me) == Position.StLose) { node.Proven = 1; return; }
                node.Pending = [g];
                node.PendingPrior = [1f];
                return;
            }
            if (_opt.ExpandVcfDepth > 0)
            {
                _vcf.Reset(_pos);
                _vcf.Clock = _clock;
                _vcf.Deadline = _deadline;
                if (_vcf.Find(_opt.ExpandVcfDepth, out _)) { node.Proven = -1; return; }
            }
            _pos.Candidates(_tmp);
            var safe = new List<int>(_tmp.Count);
            foreach (var p in _tmp)
                if (_pos.Status(p, me) != Position.StLose) safe.Add(p);
            // 近くに安全な点が無くても、離れた所に残っていればそこへ逃げられる
            if (safe.Count == 0) _pos.FarSafeCells(me, safe);
            if (safe.Count == 0) { node.Proven = 1; return; }
            SetPending(node, safe, me);
        }

        private void SetPending(Node node, List<int> moves, byte me)
        {
            _scored.Clear();
            foreach (var p in moves) _scored.Add((p, Score(p, me)));
            _scored.Sort((a, b) => b.S.CompareTo(a.S));
            int n = _scored.Count;
            node.Pending = new int[n];
            node.PendingPrior = new float[n];
            double max = _scored[0].S, sum = 0;
            var w = new double[n];
            for (int i = 0; i < n; i++)
            {
                w[i] = Math.Exp((_scored[i].S - max) / _opt.PriorTemperature);
                sum += w[i];
            }
            for (int i = 0; i < n; i++)
            {
                node.Pending[i] = _scored[i].P;
                node.PendingPrior[i] = (float)(w[i] / sum);
            }
        }

        /// <summary>手の点。相手が置くと負ける点（自分だけの安全点）は終盤の蓄えなので、使うと減点する。</summary>
        private int Score(int p, byte me) =>
            _pos.MoveScore(p, me) - (_opt.PrivateCellPenalty > 0 && _pos.Status(p, Position.Opp(me)) == Position.StLose ? _opt.PrivateCellPenalty : 0);

        /// <summary>葉の局面の、手番側から見た価値（-1〜1）。</summary>
        private double LeafValue()
        {
            if (_opt.Leaf == MctsLeaf.Eval) return Math.Tanh(_pos.EvaluateWithTerritory(_pos.ToMove, _opt.TerritoryWeight) / _opt.EvalScale);

            byte start = _pos.ToMove;
            int made = 0;
            double result = double.NaN;
            // 終盤（安全な空点が少ない）は、どちらが先に安全な点を使い切るかで決まるので最後まで指す
            int limit = _opt.RolloutMoves;
            if (_opt.EndgameSafeCells > 0
                && _pos.SharedSafe + _pos.PrivateSafe(Position.Black) + _pos.PrivateSafe(Position.White) <= _opt.EndgameSafeCells)
                limit = int.MaxValue;
            for (int step = 0; step < limit; step++)
            {
                byte me = _pos.ToMove, opp = Position.Opp(me);
                if (_pos.WinCount(me) > 0) { result = me == start ? 1 : -1; break; }
                if (_pos.IsFull) { result = 0; break; }
                int oppWins = _pos.FindWinCells(opp, out int g, out _);
                int move;
                if (oppWins >= 2) { result = me == start ? -1 : 1; break; }
                if (oppWins == 1)
                {
                    if (_pos.Status(g, me) == Position.StLose) { result = me == start ? -1 : 1; break; }
                    move = g;
                }
                else
                {
                    _pos.Candidates(_tmp);
                    int b1 = -1, b2 = -1, b3 = -1, s1 = int.MinValue, s2 = int.MinValue, s3 = int.MinValue;
                    foreach (var p in _tmp)
                    {
                        if (_pos.Status(p, me) == Position.StLose) continue;
                        int s = Score(p, me);
                        if (s > s1) { b3 = b2; s3 = s2; b2 = b1; s2 = s1; b1 = p; s1 = s; }
                        else if (s > s2) { b3 = b2; s3 = s2; b2 = p; s2 = s; }
                        else if (s > s3) { b3 = p; s3 = s; }
                    }
                    if (b1 < 0)
                    {
                        _pos.FarSafeCells(me, _tmp);
                        if (_tmp.Count == 0) { result = me == start ? -1 : 1; break; }
                        b1 = _tmp[_rng.Next(_tmp.Count)];
                        b2 = b3 = -1;
                    }
                    int r = _rng.Next(6);
                    move = r < 3 || b2 < 0 ? b1 : r < 5 || b3 < 0 ? b2 : b3;
                }
                _pos.Make(move);
                made++;
            }
            if (double.IsNaN(result))
            {
                double e = Math.Tanh(_pos.EvaluateWithTerritory(_pos.ToMove, _opt.TerritoryWeight) / _opt.EvalScale);
                result = _pos.ToMove == start ? e : -e;
            }
            for (int i = 0; i < made; i++) _pos.Unmake();
            return result;
        }
    }
}
