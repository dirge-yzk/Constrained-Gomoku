using System.Diagnostics;

namespace ConstrainedGomoku.AI;

public sealed record SearchAiOptions
{
    /// <summary>1 手に使う時間の上限（目安。少しはみ出すことがある）。</summary>
    public TimeSpan TimeLimit { get; init; } = TimeSpan.FromMilliseconds(1000);

    /// <summary>反復深化の最大深さ。</summary>
    public int MaxDepth { get; init; } = 12;

    /// <summary>内部ノードで調べる手の数（並べ替えの上位だけ）。</summary>
    public int Width { get; init; } = 14;

    /// <summary>連続脅威（VCF）探索で攻め側が打つ手数の上限。</summary>
    public int VcfDepth { get; init; } = 12;

    /// <summary>自分の VCF 探索に使う時間の割合。</summary>
    public double VcfTimeShare { get; init; } = 0.25;
}

/// <summary>直前の思考の記録（デバッグ・UI 表示用）。</summary>
public sealed record SearchReport(Move Move, string Reason, int Depth, long Nodes, int Score, TimeSpan Elapsed)
{
    /// <summary>探索の内訳など（デバッグ表示用）。</summary>
    public string? Detail { get; init; }
}

/// <summary>
/// 探索 AI。
/// <list type="number">
/// <item>勝てる空点があれば勝つ。相手の勝ち点が 1 つなら塞ぐ（2 つ以上・塞ぐと自滅なら負け確定）。</item>
/// <item>VCF：脅威（勝ち点を 1 つ作る手）を続けて勝ち切れるかを読む。相手は毎回その 1 点を塞ぐしかなく、
///       塞ぐ点が相手の「ちょうど四」になるなら相手は塞げない＝このルール特有の詰み筋。</item>
/// <item>相手に VCF があるなら、それを消す手に絞る。</item>
/// <item>反復深化の αβ 探索（強制応手は深さを減らさない）＋窓の形による静的評価。</item>
/// </list>
/// 自滅手（置けば負け）は、他に手が無いとき以外は打たない。
/// </summary>
public sealed class SearchAi : IPlayer
{
    private const int WinScore = 1_000_000;
    private const int WinThreshold = WinScore - 10_000;
    private const int MaxPly = 128;
    private const int ExtensionPlyLimit = 48;

    private readonly SearchAiOptions _opt;
    private readonly Stopwatch _sw = new();
    private readonly List<int>[] _cands;
    private readonly List<(int Idx, int Score)>[] _moves;
    private readonly List<int>[] _vcfCands;
    private MoveOutcome[] _outcomeBuf = [];
    private SearchState _st = null!;
    private TimeSpan _deadline;
    private bool _abort;
    private long _nodes;

    public SearchAi(SearchAiOptions? options = null)
    {
        _opt = options ?? new SearchAiOptions();
        _cands = new List<int>[MaxPly + 1];
        _moves = new List<(int, int)>[MaxPly + 1];
        for (int i = 0; i <= MaxPly; i++)
        {
            _cands[i] = [];
            _moves[i] = [];
        }
        _vcfCands = new List<int>[_opt.VcfDepth * 2 + 2];
        for (int i = 0; i < _vcfCands.Length; i++) _vcfCands[i] = [];
    }

    public string Name => "SearchAi";
    public SearchAiOptions Options => _opt;
    public SearchReport? LastReport { get; private set; }

    public Move ChooseMove(Game game)
    {
        if (game.Status != GameStatus.Ongoing) throw new InvalidOperationException("対局は終わっている。");
        _sw.Restart();
        _abort = false;
        _nodes = 0;
        _st = new SearchState(game.Board, game.Rules, game.ToMove);
        if (_outcomeBuf.Length != _st.Size * _st.Size) _outcomeBuf = new MoveOutcome[_st.Size * _st.Size];
        var me = _st.ToMove;
        var opp = me.Opponent();

        if (_st.Board.StoneCount == 0) return Finish(_st.Center, "opening", 0, 0);

        var cands = new List<int>();
        _st.Candidates(cands);
        var outcome = new Dictionary<int, MoveOutcome>(cands.Count);
        foreach (var c in cands) outcome[c] = _st.Preview(c, me);

        // 1. 勝ち
        foreach (var c in cands)
            if (outcome[c] == MoveOutcome.Win) return Finish(c, "win", 0, WinScore);

        var safe = cands.Where(c => outcome[c] is MoveOutcome.Continue or MoveOutcome.Draw).ToList();

        // 2. 相手の勝ち点
        var oppWins = new List<int>();
        _st.WinCells(cands, opp, oppWins);
        if (oppWins.Count > 0)
        {
            var blocks = oppWins.Where(c => outcome[c] != MoveOutcome.Lose).ToList();
            if (oppWins.Count == 1 && blocks.Count == 1) return Finish(blocks[0], "block", 0, 0);
            // 塞ぎ切れない＝負け確定。相手の見落としに期待して、自滅しない手で粘る。
            int pick = blocks.Count > 0 ? blocks[0] : safe.Count > 0 ? BestByHeuristic(safe, me) : cands[0];
            return Finish(pick, "lost", 0, -WinScore);
        }
        if (safe.Count == 0)
        {
            // 近くが全部自滅点でも、遠くに安全な空点があればそこへ逃げる
            for (int i = 0; i < _st.Size * _st.Size; i++)
            {
                if (_st.Board.At(i) != Stone.Empty) continue;
                if (_st.Preview(i, me) is MoveOutcome.Continue or MoveOutcome.Draw) return Finish(i, "escape", 0, 0);
            }
            return Finish(cands[0], "no-safe-move", 0, -WinScore);
        }

        // 3. 自分の VCF
        _deadline = Scale(_opt.TimeLimit, _opt.VcfTimeShare);
        if (Vcf(_opt.VcfDepth, 0, out int vcfMove)) return Finish(vcfMove, "vcf", 0, WinScore);
        _abort = false;

        var root = safe
            .Select(c => (Idx: c, Score: outcome[c] == MoveOutcome.Draw ? 0 : _st.MoveScore(c, me)))
            .OrderByDescending(t => t.Score)
            .Select(t => t.Idx)
            .ToList();

        // 4. 相手の VCF を消す手に絞る
        string reason = "search";
        _deadline = _sw.Elapsed + Scale(_opt.TimeLimit, _opt.VcfTimeShare * 1.5);
        _st.ToMove = opp;
        bool oppHasVcf = Vcf(_opt.VcfDepth, 0, out _);
        _st.ToMove = me;
        if (oppHasVcf && !_abort)
        {
            var keep = new List<int>();
            int scanned = 0;
            foreach (var c in root)
            {
                if (outcome[c] == MoveOutcome.Draw) { keep.Add(c); scanned++; continue; }
                _st.Make(c);
                bool lost = _st.LineWinCells(c, me, out _, out _) == 0 && Vcf(_opt.VcfDepth, 0, out _);
                _st.Unmake(c);
                if (_abort) break;
                scanned++;
                if (!lost) keep.Add(c);
            }
            if (keep.Count > 0)
            {
                root = keep.Concat(root.Skip(scanned)).ToList();
                reason = "defend-vcf";
            }
        }
        _abort = false;

        // 5. 反復深化 αβ
        _deadline = _opt.TimeLimit;
        int rootWidth = Math.Max(_opt.Width * 2, 8);
        if (root.Count > rootWidth) root = root.Take(rootWidth).ToList();
        int bestMove = root[0], bestScore = 0, depthDone = 0;
        var scores = new Dictionary<int, int>();
        for (int depth = 1; depth <= _opt.MaxDepth; depth++)
        {
            int alpha = -WinScore - 1;
            const int beta = WinScore + 1;
            int iterBest = -1, iterScore = int.MinValue;
            foreach (var c in root)
            {
                int v;
                if (outcome[c] == MoveOutcome.Draw) v = 0;
                else
                {
                    _st.Make(c);
                    v = -Negamax(depth - 1, -beta, -alpha, 1);
                    _st.Unmake(c);
                }
                if (_abort) break;
                scores[c] = v;
                if (v > iterScore) { iterScore = v; iterBest = c; }
                if (v > alpha) alpha = v;
            }
            if (_abort)
            {
                // 前回の最善手（先頭）は読み切っているので、途中までの結果でも使える
                if (iterBest >= 0) { bestMove = iterBest; bestScore = iterScore; }
                break;
            }
            bestMove = iterBest;
            bestScore = iterScore;
            depthDone = depth;
            root = root.OrderByDescending(c => c == bestMove ? int.MaxValue : scores[c]).ToList();
            if (Math.Abs(bestScore) >= WinThreshold) break;
            if (_sw.Elapsed > Scale(_opt.TimeLimit, 0.45)) break;
        }
        return Finish(bestMove, reason, depthDone, bestScore);
    }

    private int Negamax(int depth, int alpha, int beta, int ply)
    {
        if ((++_nodes & 127) == 0 && _sw.Elapsed > _deadline) _abort = true;
        if (_abort) return 0;

        var me = _st.ToMove;
        var opp = me.Opponent();
        var cands = _cands[ply];
        _st.Candidates(cands);
        if (cands.Count == 0) return 0;

        foreach (var c in cands)
        {
            var o = _st.Preview(c, me);
            if (o == MoveOutcome.Win) return WinScore - ply;
            _outcomeBuf[c] = o;
        }

        int oppWin = -1, oppWinCount = 0;
        foreach (var c in cands)
        {
            if (_st.Preview(c, opp) != MoveOutcome.Win) continue;
            oppWin = c;
            if (++oppWinCount >= 2) break;
        }
        if (oppWinCount >= 2) return -(WinScore - ply - 1);
        if (oppWinCount == 1)
        {
            // 塞ぐ以外は即負けなので一本道。深さを減らさずに延長する。
            var o = _outcomeBuf[oppWin];
            if (o == MoveOutcome.Lose) return -(WinScore - ply);
            if (o == MoveOutcome.Draw) return 0;
            int next = ply < ExtensionPlyLimit ? depth : depth - 1;
            _st.Make(oppWin);
            int v = -Negamax(next, -beta, -alpha, ply + 1);
            _st.Unmake(oppWin);
            return v;
        }

        if (depth <= 0 || ply >= MaxPly - 1) return Patterns.Evaluate(_st.Board, me);

        var moves = _moves[ply];
        moves.Clear();
        bool anyDraw = false;
        foreach (var c in cands)
        {
            var o = _outcomeBuf[c];
            if (o == MoveOutcome.Continue) moves.Add((c, _st.MoveScore(c, me)));
            else if (o == MoveOutcome.Draw) anyDraw = true;
        }
        if (moves.Count == 0) return anyDraw ? 0 : -(WinScore - ply);
        moves.Sort((a, b) => b.Score.CompareTo(a.Score));

        int best = anyDraw ? 0 : -WinScore - 1;
        if (best > alpha) alpha = best;
        int count = Math.Min(moves.Count, _opt.Width);
        for (int i = 0; i < count; i++)
        {
            int c = moves[i].Idx;
            _st.Make(c);
            int v = -Negamax(depth - 1, -beta, -alpha, ply + 1);
            _st.Unmake(c);
            if (_abort) return 0;
            if (v > best) best = v;
            if (v > alpha) alpha = v;
            if (alpha >= beta) break;
        }
        return best;
    }

    /// <summary>
    /// 手番側（攻め）が脅威の連続で勝ち切れるか。前提：どちらにも今すぐの勝ち点が無い。
    /// 攻めは勝ち点を 1 つ以上作る手だけを打ち、守りはその 1 点を塞ぐしかない。
    /// 勝ち点を 2 つ同時に作るか、塞ぐ点が守り側の自滅点なら勝ち。
    /// </summary>
    private bool Vcf(int depthLeft, int level, out int first)
    {
        first = -1;
        if (depthLeft <= 0 || level >= _vcfCands.Length) return false;
        if ((++_nodes & 255) == 0 && _sw.Elapsed > _deadline) _abort = true;
        if (_abort) return false;

        var att = _st.ToMove;
        var def = att.Opponent();
        var cands = _vcfCands[level];
        _st.Candidates(cands);
        foreach (var c in cands)
        {
            if (!_st.CouldMakeThreat(c, att)) continue;
            if (_st.Preview(c, att) != MoveOutcome.Continue) continue;

            _st.Make(c);
            int n = _st.LineWinCells(c, att, out int gap, out _);
            bool win = false;
            if (n >= 2) win = true;
            else if (n == 1)
            {
                var o = _st.Preview(gap, def);
                if (o == MoveOutcome.Lose) win = true;
                else if (o == MoveOutcome.Continue)
                {
                    _st.Make(gap);
                    // 塞いだ石で守り側が勝ち点を作ったら（逆脅威）、この筋は打ち切る
                    if (_st.LineWinCells(gap, def, out _, out _) == 0)
                        win = Vcf(depthLeft - 1, level + 1, out _);
                    _st.Unmake(gap);
                }
            }
            _st.Unmake(c);
            if (win)
            {
                first = c;
                return true;
            }
            if (_abort) return false;
        }
        return false;
    }

    private int BestByHeuristic(List<int> moves, Stone me)
    {
        int best = moves[0], bestScore = int.MinValue;
        foreach (var c in moves)
        {
            int s = _st.MoveScore(c, me);
            if (s > bestScore) { bestScore = s; best = c; }
        }
        return best;
    }

    private Move Finish(int idx, string reason, int depth, int score)
    {
        var m = _st.ToMoveStruct(idx);
        LastReport = new SearchReport(m, reason, depth, _nodes, score, _sw.Elapsed);
        return m;
    }

    private static TimeSpan Scale(TimeSpan t, double f) => TimeSpan.FromTicks((long)(t.Ticks * f));
}
