using System.Diagnostics;

namespace ConstrainedGomoku.AI;

public sealed record AlphaBetaOptions
{
    public TimeSpan TimeLimit { get; init; } = TimeSpan.FromMilliseconds(1000);
    public int MaxDepth { get; init; } = 40;
    /// <summary>内部ノードで調べる手の数の上限。</summary>
    public int Width { get; init; } = 16;
    public int VcfDepth { get; init; } = 20;
    /// <summary>自分の VCF と相手の VCF の下見にそれぞれ使う時間の割合。</summary>
    public double VcfTimeShare { get; init; } = 0.15;
    /// <summary>置換表の大きさ（2 の何乗か）。</summary>
    public int TableBits { get; init; } = 18;
    /// <summary>葉で手番側の短い VCF を読む深さ（0 で読まない）。</summary>
    public int LeafVcfDepth { get; init; } = 0;
    /// <summary>遅い順番の手の深さを 1 減らす（LMR）。</summary>
    public bool LateMoveReduction { get; init; } = true;
    /// <summary>経過時間がこの割合を超えたら次の深さに入らない。</summary>
    public double NextDepthTimeShare { get; init; } = 0.9;
    /// <summary>評価に足す「自分だけの安全点の差」の重み。</summary>
    /// <summary>窓の形の点数（null で既定）。</summary>
    public EvalWeights? Weights { get; init; }
    public int TerritoryWeight { get; init; } = 40;
    /// <summary>安全な空点がこの数以下の局面は、全部の手を LMR なしで読む（0 で使わない）。</summary>
    public int EndgameSafeCells { get; init; } = 0;
}

/// <summary>
/// αβ 探索 AI（第 2 版）。差分更新の高速盤面（<see cref="Position"/>）の上で、
/// 置換表・キラー手・ヒストリー・PVS・LMR を使う反復深化。
/// 勝ち／塞ぎ／VCF（連続脅威）／相手の VCF 潰し を先に調べ、強制応手は深さを減らさない。
/// 評価は 5 マス窓の形で、自分が置くと負けになる空点（自滅点）を死んだ点として扱う。
/// </summary>
public sealed class AlphaBetaAi : IPlayer
{
    private const int WinScore = 1_000_000;
    private const int WinThreshold = WinScore - 10_000;
    private const int MaxPly = 160;
    private const byte FlagExact = 1, FlagLower = 2, FlagUpper = 3;

    private struct TtEntry
    {
        public ulong Key;
        public int Score;
        public int Move;
        public short Depth;
        public byte Flag;
    }

    private readonly AlphaBetaOptions _opt;
    private readonly Stopwatch _sw = new();
    private readonly TtEntry[] _tt;
    private readonly ulong _ttMask;
    private readonly List<int>[] _cands = new List<int>[MaxPly + 2];
    private readonly List<(int P, int S)>[] _moves = new List<(int, int)>[MaxPly + 2];
    private readonly int[,] _killers = new int[MaxPly + 2, 2];
    private readonly VcfSearch _vcf;
    private int[][] _history = [];
    private Position _pos = null!;
    private TimeSpan _deadline;
    private bool _abort;
    private long _nodes;

    public AlphaBetaAi(AlphaBetaOptions? options = null)
    {
        _opt = options ?? new AlphaBetaOptions();
        _tt = new TtEntry[1 << _opt.TableBits];
        _ttMask = (ulong)(_tt.Length - 1);
        for (int i = 0; i < _cands.Length; i++)
        {
            _cands[i] = [];
            _moves[i] = [];
        }
        _vcf = new VcfSearch(_opt.VcfDepth);
    }

    public string Name => "AlphaBetaAi";
    public AlphaBetaOptions Options => _opt;
    public SearchReport? LastReport { get; private set; }

    public Move ChooseMove(Game game)
    {
        if (game.Status != GameStatus.Ongoing) throw new InvalidOperationException("対局は終わっている。");
        _sw.Restart();
        _nodes = 0;
        _abort = false;
        _pos = new Position(game.Board, game.Rules, game.ToMove, trackMoveScores: false, weights: _opt.Weights);
        if (_history.Length == 0 || _history[1].Length != _pos.CellArraySize)
            _history = [[], new int[_pos.CellArraySize], new int[_pos.CellArraySize]];
        else
            for (int c = 1; c <= 2; c++)
                for (int i = 0; i < _history[c].Length; i++) _history[c][i] >>= 2;
        Array.Clear(_killers);

        byte me = _pos.ToMove;
        // 1〜2. 勝ち・塞ぎ・負け確定
        if (Tactics.Immediate(_pos, out var safe) is { } quick) return Finish(quick.Move, quick.Reason, 0, quick.Score);

        // 3. 自分の VCF
        _vcf.Reset(_pos);
        _vcf.Clock = _sw;
        _vcf.Nodes = 0;
        _vcf.Deadline = Scale(_opt.TimeLimit, _opt.VcfTimeShare);
        if (_vcf.Find(_opt.VcfDepth, out int vcfMove)) return Finish(vcfMove, "vcf", 0, WinScore);

        if (_opt.EndgameSafeCells > 0 && _pos.AnySafe <= _opt.EndgameSafeCells) _pos.FarSafeCells(me, safe);
        var root = safe.OrderByDescending(p => _pos.MoveScore(p, me)).ToList();

        // 4. 相手の VCF があれば、それを消す手に絞る
        string reason = "search";
        if (_vcf.FilterAgainstOpponent(root, _opt.VcfDepth, Scale(_opt.TimeLimit, _opt.VcfTimeShare * 3)) is { } kept)
        {
            root = kept;
            reason = "defend-vcf";
        }
        _vcf.ClearCache();

        // 5. 反復深化
        _deadline = Tactics.SafeLimit(_opt.TimeLimit);
        int bestMove = root[0], bestScore = 0, depthDone = 0;
        var scores = new Dictionary<int, int>();
        for (int depth = 1; depth <= _opt.MaxDepth; depth++)
        {
            int alpha = -WinScore - 1;
            const int beta = WinScore + 1;
            int iterBest = -1, iterScore = int.MinValue;
            for (int i = 0; i < root.Count; i++)
            {
                int p = root[i];
                _pos.Make(p);
                int v;
                if (_pos.IsFull) v = 0;
                else if (i == 0) v = -Negamax(depth - 1, -beta, -alpha, 1);
                else
                {
                    v = -Negamax(depth - 1, -alpha - 1, -alpha, 1);
                    if (v > alpha && !_abort) v = -Negamax(depth - 1, -beta, -alpha, 1);
                }
                _pos.Unmake();
                if (_abort) break;
                scores[p] = v;
                if (v > iterScore) { iterScore = v; iterBest = p; }
                if (v > alpha) alpha = v;
            }
            if (_abort)
            {
                if (iterBest >= 0) { bestMove = iterBest; bestScore = iterScore; }
                break;
            }
            bestMove = iterBest;
            bestScore = iterScore;
            depthDone = depth;
            root = root.OrderByDescending(p => p == bestMove ? int.MaxValue : scores.GetValueOrDefault(p, int.MinValue)).ToList();
            if (Math.Abs(bestScore) >= WinThreshold) break;
            // 次の深さは途中で時間切れになっても、先頭（前回の最善手）を読み終えていれば結果を使える
            if (_sw.Elapsed > Scale(_opt.TimeLimit, _opt.NextDepthTimeShare)) break;
        }
        return Finish(bestMove, reason, depthDone, bestScore);
    }

    private int Negamax(int depth, int alpha, int beta, int ply)
    {
        if ((++_nodes & 255) == 0 && _sw.Elapsed > _deadline) _abort = true;
        if (_abort) return 0;

        byte me = _pos.ToMove, opp = Position.Opp(me);
        if (_pos.WinCount(me) > 0) return WinScore - ply;
        if (_pos.IsFull) return 0;
        int oppWins = _pos.WinCount(opp);
        if (oppWins >= 2) return -(WinScore - ply - 1);
        if (oppWins == 1)
        {
            _pos.FindWinCells(opp, out int g, out _);
            if (_pos.Status(g, me) == Position.StLose) return -(WinScore - ply - 1);
            _pos.Make(g);
            int v = _pos.IsFull ? 0 : -Negamax(ply < MaxPly / 2 ? depth : depth - 1, -beta, -alpha, ply + 1);
            _pos.Unmake();
            return v;
        }
        if (depth <= 0 || ply >= MaxPly)
        {
            if (_opt.LeafVcfDepth > 0)
            {
                _vcf.Deadline = _deadline;
                if (_vcf.Find(_opt.LeafVcfDepth, out _)) return WinScore - ply - 2 * _opt.LeafVcfDepth;
                if (_vcf.Aborted) { _abort = true; return 0; }
            }
            return _pos.EvaluateWithTerritory(me, _opt.TerritoryWeight);
        }

        // 置換表
        ulong key = _pos.Hash;
        ref var e = ref _tt[key & _ttMask];
        int ttMove = -1;
        if (e.Key == key)
        {
            ttMove = e.Move;
            if (e.Depth >= depth)
            {
                int s = FromTt(e.Score, ply);
                if (e.Flag == FlagExact) return s;
                if (e.Flag == FlagLower && s >= beta) return s;
                if (e.Flag == FlagUpper && s <= alpha) return s;
            }
        }

        // 終盤（安全な空点が少ない）は全部の手を、深さを減らさずに読む（安全な点の取り合いを読み切る）
        bool endgame = _opt.EndgameSafeCells > 0 && _pos.AnySafe <= _opt.EndgameSafeCells;
        var cands = _cands[ply];
        if (endgame) _pos.FarSafeCells(me, cands);
        else _pos.Candidates(cands);
        var moves = _moves[ply];
        moves.Clear();
        int k0 = _killers[ply, 0], k1 = _killers[ply, 1];
        var hist = _history[me];
        foreach (var p in cands)
        {
            if (_pos.Status(p, me) == Position.StLose) continue;
            int s = p == ttMove ? int.MaxValue
                : _pos.MoveScore(p, me) + (p == k0 ? 300 : p == k1 ? 200 : 0) + Math.Min(hist[p] >> 4, 150);
            moves.Add((p, s));
        }
        if (moves.Count == 0)
        {
            // 近くに安全な点が無くても、離れた所に残っていればそこへ逃げられる
            _pos.FarSafeCells(me, cands);
            foreach (var p in cands) moves.Add((p, 0));
            if (moves.Count == 0) return -(WinScore - ply - 1);
        }
        moves.Sort((a, b) => b.S.CompareTo(a.S));

        int alphaOrig = alpha;
        int best = int.MinValue, bestMove = moves[0].P;
        int count = endgame ? moves.Count : Math.Min(moves.Count, _opt.Width);
        for (int i = 0; i < count; i++)
        {
            int p = moves[i].P;
            _pos.Make(p);
            int v;
            if (i == 0) v = -Negamax(depth - 1, -beta, -alpha, ply + 1);
            else
            {
                int r = _opt.LateMoveReduction && !endgame && i >= 4 && depth >= 3 && moves[i].S < Patterns.ThreatMoveBonus ? 1 : 0;
                v = -Negamax(depth - 1 - r, -alpha - 1, -alpha, ply + 1);
                if (v > alpha && !_abort && (r > 0 || v < beta)) v = -Negamax(depth - 1, -beta, -alpha, ply + 1);
            }
            _pos.Unmake();
            if (_abort) return 0;
            if (v > best) { best = v; bestMove = p; }
            if (v > alpha) alpha = v;
            if (alpha >= beta)
            {
                if (p != _killers[ply, 0])
                {
                    _killers[ply, 1] = _killers[ply, 0];
                    _killers[ply, 0] = p;
                }
                hist[p] += depth * depth;
                break;
            }
        }

        e.Key = key;
        e.Score = ToTt(best, ply);
        e.Move = bestMove;
        e.Depth = (short)depth;
        e.Flag = best <= alphaOrig ? FlagUpper : best >= beta ? FlagLower : FlagExact;
        return best;
    }

    private static int ToTt(int s, int ply) => s >= WinThreshold ? s + ply : s <= -WinThreshold ? s - ply : s;
    private static int FromTt(int s, int ply) => s >= WinThreshold ? s - ply : s <= -WinThreshold ? s + ply : s;

    private Move Finish(int p, string reason, int depth, int score)
    {
        var m = _pos.ToMoveStruct(p);
        LastReport = new SearchReport(m, reason, depth, _nodes + _vcf.Nodes, score, _sw.Elapsed);
        return m;
    }

    private static TimeSpan Scale(TimeSpan t, double f) => TimeSpan.FromTicks((long)(t.Ticks * f));
}
