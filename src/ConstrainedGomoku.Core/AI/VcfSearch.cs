using System.Diagnostics;

namespace ConstrainedGomoku.AI;

/// <summary>
/// VCF（連続脅威での勝ち）探索。手番側（攻め）が「勝ち点を作る手」だけを続けて勝ち切れるかを読む。
/// 守りは勝ち点を塞ぐしかなく、守り側に勝ち点が 1 つあれば攻めはそこを「脅威を作りながら」塞ぐしかない。
/// 攻めが勝ち点を 2 つ同時に作るか、守りの塞ぐ点が守りの自滅点（ちょうど四）なら勝ち。
/// </summary>
internal sealed class VcfSearch
{
    private readonly List<int>[] _cands;
    private readonly Dictionary<ulong, int> _failed = new();
    private Position _pos = null!;

    public VcfSearch(int maxDepth)
    {
        MaxDepth = maxDepth;
        _cands = new List<int>[maxDepth * 2 + 4];
        for (int i = 0; i < _cands.Length; i++) _cands[i] = [];
    }

    public int MaxDepth { get; }
    public Stopwatch Clock { get; set; } = new();
    public TimeSpan Deadline { get; set; } = TimeSpan.MaxValue;
    public bool Aborted { get; private set; }
    public long Nodes { get; set; }

    public void Reset(Position pos)
    {
        _pos = pos;
        _failed.Clear();
        Aborted = false;
    }

    public void ClearCache() => _failed.Clear();

    /// <summary>手番側が depth 手以内の連続脅威で勝てるか。first = 最初の手。</summary>
    public bool Find(int depth, out int first)
    {
        Aborted = false;
        return Search(Math.Min(depth, MaxDepth), 0, out first);
    }

    /// <summary>
    /// 相手（手番でない側）に VCF があるとき、root の手のうちそれを消す手だけを残す。
    /// 1 つも無ければ null。時間切れなら調べた所までで判断し、残りは後ろにそのまま付ける。
    /// </summary>
    public List<int>? FilterAgainstOpponent(List<int> root, int depth, TimeSpan budget)
    {
        Deadline = Clock.Elapsed + budget;
        _pos.PassTurn();
        _failed.Clear();
        bool oppVcf = Find(depth, out _);
        _pos.PassTurn();
        if (!oppVcf || Aborted) return null;

        var keep = new List<int>();
        int scanned = 0;
        foreach (var p in root)
        {
            _pos.Make(p);
            _failed.Clear();
            bool lost = Find(depth, out _);
            _pos.Unmake();
            if (Aborted) break;
            scanned++;
            if (!lost) keep.Add(p);
        }
        _failed.Clear();
        if (keep.Count == 0) return null;
        keep.AddRange(root.Skip(scanned));
        return keep;
    }

    private bool Search(int depthLeft, int level, out int first)
    {
        first = -1;
        byte att = _pos.ToMove, def = Position.Opp(att);
        if (_pos.WinCount(att) > 0)
        {
            _pos.FindWinCells(att, out first, out _);
            return true;
        }
        if (depthLeft <= 0 || level >= _cands.Length) return false;
        if ((++Nodes & 255) == 0 && Clock.Elapsed > Deadline) Aborted = true;
        if (Aborted) return false;

        int defWins = _pos.WinCount(def);
        if (defWins >= 2) return false;
        ulong key = _pos.Hash;
        if (_failed.TryGetValue(key, out int failedAt) && failedAt >= depthLeft) return false;

        var cands = _cands[level];
        cands.Clear();
        if (defWins == 1)
        {
            _pos.FindWinCells(def, out int g, out _);
            if (_pos.Status(g, att) == Position.StNeutral) cands.Add(g);
        }
        else
        {
            foreach (var p in _pos.Cells)
                if (_pos.IsEmpty(p) && _pos.IsNear(p) && _pos.Status(p, att) == Position.StNeutral && _pos.CouldMakeThreat(p, att))
                    cands.Add(p);
        }

        foreach (var c in cands)
        {
            _pos.Make(c);
            bool win = false;
            int n = _pos.WinCount(att);
            if (_pos.WinCount(def) == 0 && !_pos.IsFull)
            {
                if (n >= 2) win = true;
                else if (n == 1)
                {
                    _pos.FindWinCellsNear(c, att, out int gap, out _);
                    if (gap < 0) _pos.FindWinCells(att, out gap, out _);
                    if (_pos.Status(gap, def) == Position.StLose) win = true;
                    else
                    {
                        _pos.Make(gap);
                        if (!_pos.IsFull) win = Search(depthLeft - 1, level + 1, out _);
                        _pos.Unmake();
                    }
                }
            }
            _pos.Unmake();
            if (win)
            {
                first = c;
                return true;
            }
            if (Aborted) return false;
        }
        if (!Aborted) _failed[key] = depthLeft;
        return false;
    }
}

/// <summary>探索の前に片付く局面（勝ち・塞ぎ・負け確定・自滅しか無い）の判定。</summary>
internal static class Tactics
{
    public const int WinScore = 1_000_000;

    /// <summary>即決できれば (手, 理由, 評価) を返す。safe には自滅しない近くの手が入る。</summary>
    public static (int Move, string Reason, int Score)? Immediate(Position pos, out List<int> safe)
    {
        safe = [];
        byte me = pos.ToMove, opp = Position.Opp(me);
        if (pos.StoneCount == 0) return (pos.Center, "opening", 0);
        if (pos.FindWinCells(me, out int win, out _) > 0) return (win, "win", WinScore);

        var cands = new List<int>();
        pos.Candidates(cands);
        foreach (var p in cands)
            if (pos.Status(p, me) != Position.StLose) safe.Add(p);

        int oppWins = pos.FindWinCells(opp, out int g, out _);
        if (oppWins > 0)
        {
            if (oppWins == 1 && pos.Status(g, me) != Position.StLose) return (g, "block", 0);
            // 塞ぎ切れない＝負け確定。相手の見落としに期待して、自滅しない手で粘る。
            return (safe.Count > 0 ? BestByScore(pos, safe, me) : g, "lost", -WinScore);
        }
        if (safe.Count == 0)
        {
            foreach (var p in pos.Cells)
                if (pos.IsEmpty(p) && pos.Status(p, me) != Position.StLose) return (p, "escape", 0);
            return (cands[0], "no-safe-move", -WinScore);
        }
        return null;
    }

    /// <summary>
    /// 探索を打ち切る時刻。手を返す処理・時計の確認の間隔・スレッドの切り替えのぶん、持ち時間から少し残す
    /// （5%、5〜50ms）。
    /// </summary>
    public static TimeSpan SafeLimit(TimeSpan limit) =>
        limit - TimeSpan.FromTicks(Math.Clamp(limit.Ticks / 20, TimeSpan.TicksPerMillisecond * 5, TimeSpan.TicksPerMillisecond * 50));

    public static int BestByScore(Position pos, List<int> moves, byte me)
    {
        int best = moves[0], bestScore = int.MinValue;
        foreach (var p in moves)
        {
            int s = pos.MoveScore(p, me);
            if (s > bestScore) { bestScore = s; best = p; }
        }
        return best;
    }
}
