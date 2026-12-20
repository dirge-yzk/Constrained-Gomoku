using System.Numerics;

namespace ConstrainedGomoku.AI;

/// <summary>
/// 探索用の高速盤面。周りに壁を巡らせた 1 次元配列で、置く・戻すごとに次を差分で更新する。
/// <list type="bullet">
/// <item>空点ごと・色ごとの「そこに置いたら」の判定（勝ち／負け／続行）と、勝ち点の数。
///   石を p に置いて変わるのは、置いた色の判定だけで、しかも p を通る 4 本の連の両端の先にある
///   最初の空点（最大 8 点）だけ。相手の色の判定は変わらない（p 自身を除く）。</item>
/// <item>5 マス窓ごとの両者の石の並びと、窓の点の合計（評価関数）。窓の点は空点の判定
///   （自分が置くと負けになる「自滅点」か、勝ち点か）も使う。</item>
/// <item>Zobrist ハッシュ、近く（2 マス以内）に石がある空点の数。</item>
/// </list>
/// </summary>
internal sealed class Position
{
    public const byte Empty = 0, Black = 1, White = 2, Wall = 3;
    public const byte StNeutral = 0, StWin = 1, StLose = 2;
    public const int ThreatWindowScore = 300;
    private const int NearRadius = 2;

    private readonly byte[] _cell;
    private readonly byte[][] _status = new byte[3][];
    private readonly int[] _winCount = new int[3];
    private readonly int[] _loseCount = new int[3];
    private int _bothLose;
    private readonly int[] _near;
    private readonly int[] _stack;
    private int _sp;

    // 窓
    private readonly int _windowCount;
    private readonly int[] _windowCells;   // id*5 + k → セル
    private readonly int[] _cellWinStart;  // セル → _cellWinList の範囲
    private readonly int[] _cellWinList;   // (id << 3) | pos
    private readonly int[][] _mask = new int[3][];
    private readonly int[][] _contrib = new int[3][];
    private readonly int[] _total = new int[3];
    private readonly int[] _windowStamp;
    private int _stamp;
    private readonly List<int> _changed = new(32);

    // 手の点：窓ごとの寄与の合計を差分で保つ（_threatWindows は「置くと内側空点の四になる窓」の数）
    private readonly int[][] _moveScore = new int[3][];
    private readonly int[][] _threatWindows = new int[3][];
    private readonly List<int> _affected = new(64);
    private int _affectedWithStone;
    private readonly bool _track;
    private static readonly bool[] SplitFour = Enumerable.Range(0, 32).Select(Patterns.IsSplitFour).ToArray();

    // ハッシュ
    private readonly ulong[][] _zobrist = new ulong[3][];
    private readonly ulong _zobristSide;

    private static readonly int[] WindowTable = BuildWindowTable();
    private static readonly int[] BaseTable = BuildBaseTable();

    /// <param name="trackMoveScores">
    /// true なら手の点を差分で保つ（何度も引くプレイアウト向け）。false なら引くたびに計算する
    /// （置く・戻すが軽くなるので、葉の多い αβ 向け）。
    /// </param>
    public Position(Board board, GameRules rules, Stone toMove, bool trackMoveScores = true)
    {
        _track = trackMoveScores;
        Rules = rules;
        N = board.Size;
        W = N + 1;
        CellArraySize = (N + 2) * W + 2;
        Dir = [1, W, W + 1, W - 1];
        _cell = new byte[CellArraySize];
        Array.Fill(_cell, Wall);
        Cells = new int[N * N];
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                int p = Index(x, y);
                Cells[y * N + x] = p;
                _cell[p] = Empty;
            }
        for (int c = 1; c <= 2; c++)
        {
            _status[c] = new byte[CellArraySize];
        }
        _near = new int[CellArraySize];
        _stack = new int[N * N + 1];
        for (int c = 1; c <= 2; c++)
        {
            _moveScore[c] = new int[CellArraySize];
            _threatWindows[c] = new int[CellArraySize];
        }

        // 窓の表
        var winCells = new List<int>();
        var perCell = new List<int>[CellArraySize];
        foreach (var p in Cells) perCell[p] = [];
        int id = 0;
        foreach (var p in Cells)
        {
            for (int d = 0; d < 4; d++)
            {
                bool ok = true;
                for (int k = 0; k < 5; k++)
                    if (_cell[p + k * Dir[d]] == Wall) { ok = false; break; }
                if (!ok) continue;
                for (int k = 0; k < 5; k++)
                {
                    int q = p + k * Dir[d];
                    winCells.Add(q);
                    perCell[q].Add(id << 3 | k);
                }
                id++;
            }
        }
        _windowCount = id;
        _windowCells = winCells.ToArray();
        _cellWinStart = new int[CellArraySize + 1];
        var list = new List<int>();
        for (int p = 0; p < CellArraySize; p++)
        {
            _cellWinStart[p] = list.Count;
            if (perCell[p] is { } l) list.AddRange(l);
        }
        _cellWinStart[CellArraySize] = list.Count;
        _cellWinList = list.ToArray();
        _windowStamp = new int[_windowCount];
        for (int c = 1; c <= 2; c++)
        {
            _mask[c] = new int[_windowCount];
            _contrib[c] = new int[_windowCount];
        }

        var rng = new Random(20261221);
        for (int c = 1; c <= 2; c++)
        {
            _zobrist[c] = new ulong[CellArraySize];
            for (int p = 0; p < CellArraySize; p++) _zobrist[c][p] = (ulong)rng.NextInt64() ^ ((ulong)rng.NextInt64() << 1);
        }
        _zobristSide = (ulong)rng.NextInt64() ^ ((ulong)rng.NextInt64() << 1);

        // 石を並べてから全部を作り直す
        ToMove = toMove == Stone.White ? White : Black;
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                var s = board[x, y];
                if (s == Stone.Empty) continue;
                int p = Index(x, y);
                _cell[p] = (byte)s;
                StoneCount++;
                Hash ^= _zobrist[(int)s][p];
                AddNear(p, 1);
            }
        if (ToMove == White) Hash ^= _zobristSide;
        RebuildDerived();
    }

    public GameRules Rules { get; }
    public int N { get; }
    /// <summary>1 行の幅（壁の列を含む）。</summary>
    public int W { get; }
    public int CellArraySize { get; }
    /// <summary>4 方向のずれ（横・縦・右下・左下）。</summary>
    public int[] Dir { get; }
    /// <summary>盤内の全セル（配列の添字）。</summary>
    public int[] Cells { get; }
    public byte ToMove { get; private set; }
    public int StoneCount { get; private set; }
    public ulong Hash { get; private set; }
    public int Ply => _sp;
    public int Center => Index(N / 2, N / 2);
    public bool IsFull => StoneCount == N * N;

    public int Index(int x, int y) => (y + 1) * W + x + 1;
    public int X(int p) => (p - 1) % W;
    public int Y(int p) => (p - 1) / W - 1;
    public Move ToMoveStruct(int p) => new(X(p), Y(p));
    public int Index(Move m) => Index(m.X, m.Y);

    public byte this[int p] => _cell[p];
    public bool IsEmpty(int p) => _cell[p] == Empty;
    public bool IsNear(int p) => _near[p] > 0;
    public static byte Opp(byte c) => (byte)(3 - c);

    /// <summary>空点 p に color を置いたときの判定（StNeutral / StWin / StLose）。盤が埋まる引き分けは含まない。</summary>
    public byte Status(int p, byte color) => _status[color][p];
    public int WinCount(byte color) => _winCount[color];

    /// <summary>color から見た静的評価（窓の点の差）。</summary>
    public int Evaluate(byte color) => _total[color] - _total[Opp(color)];

    public int TotalWindowScore(byte color) => _total[color];

    /// <summary>color だけが安全に置ける空点の数（相手が置くと負けになり、自分は負けにならない点）。</summary>
    public int PrivateSafe(byte color) => _loseCount[Opp(color)] - _bothLose;

    /// <summary>両者とも安全に置ける空点の数。</summary>
    public int SharedSafe => N * N - StoneCount - _loseCount[Black] - _loseCount[White] + _bothLose;

    /// <summary>
    /// 窓の形の評価に「自分だけの安全点」の差を足した評価。強い者同士の対局は盤が埋まるまで続き、
    /// 安全な空点を先に使い切った側が自滅するので、終盤ほどこの差が効く。
    /// </summary>
    public int EvaluateWithTerritory(byte color, int weight) =>
        Evaluate(color) + weight * (PrivateSafe(color) - PrivateSafe(Opp(color)));

    /// <summary>手番の石を p に置き、手番を渡す。</summary>
    public void Make(int p)
    {
        byte s = ToMove;
        _changed.Clear();
        SetStatus(p, Black, StNeutral);
        SetStatus(p, White, StNeutral);
        _cell[p] = s;
        StoneCount++;
        Hash ^= _zobrist[s][p] ^ _zobristSide;
        AddNear(p, 1);
        UpdateRunEnds(p, s);
        CollectAffected(p);
        RemoveStoneWindowTerms();
        for (int i = _cellWinStart[p]; i < _cellWinStart[p + 1]; i++)
        {
            int e = _cellWinList[i];
            _mask[s][e >> 3] |= 1 << (e & 7);
        }
        RescoreAffected();
        _stack[_sp++] = p;
        ToMove = Opp(s);
    }

    public void Unmake()
    {
        int p = _stack[--_sp];
        byte s = _cell[p];
        _changed.Clear();
        _cell[p] = Empty;
        StoneCount--;
        Hash ^= _zobrist[s][p] ^ _zobristSide;
        AddNear(p, -1);
        SetStatus(p, Black, Compute(p, Black));
        SetStatus(p, White, Compute(p, White));
        UpdateRunEnds(p, s);
        CollectAffected(p);
        RemoveStoneWindowTerms();
        for (int i = _cellWinStart[p]; i < _cellWinStart[p + 1]; i++)
        {
            int e = _cellWinList[i];
            _mask[s][e >> 3] &= ~(1 << (e & 7));
        }
        RescoreAffected();
        ToMove = s;
    }

    /// <summary>手番を相手に渡すだけ（脅威の下見用）。2 回呼べば元に戻る。</summary>
    public void PassTurn()
    {
        ToMove = Opp(ToMove);
        Hash ^= _zobristSide;
    }

    /// <summary>近くの空点（候補手）を集める。空の盤なら中央。</summary>
    public void Candidates(List<int> list)
    {
        list.Clear();
        if (StoneCount == 0)
        {
            list.Add(Center);
            return;
        }
        foreach (var p in Cells)
            if (_near[p] > 0 && _cell[p] == Empty) list.Add(p);
    }

    /// <summary>石から離れた所も含め、color が置いても負けにならない空点を全部集める（近くに無いときの逃げ場）。</summary>
    public void FarSafeCells(byte color, List<int> list)
    {
        list.Clear();
        foreach (var p in Cells)
            if (_cell[p] == Empty && _status[color][p] != StLose) list.Add(p);
    }

    /// <summary>color の勝ち点を最大 2 つ探す（勝ち点は必ず石の隣にある）。</summary>
    public int FindWinCells(byte color, out int first, out int second)
    {
        first = second = -1;
        if (_winCount[color] == 0) return 0;
        int n = 0;
        foreach (var p in Cells)
        {
            if (_status[color][p] != StWin || _cell[p] != Empty) continue;
            if (n == 0) { first = p; n = 1; }
            else { second = p; return 2; }
        }
        return n;
    }

    /// <summary>p を通る線（±5）の上で color の勝ち点を最大 2 つ探す。直前の手で増えた勝ち点を見るのに使う。</summary>
    public int FindWinCellsNear(int p, byte color, out int first, out int second)
    {
        first = second = -1;
        int n = 0;
        for (int d = 0; d < 8; d++)
        {
            int off = d < 4 ? Dir[d] : -Dir[d - 4];
            int q = p;
            for (int k = 1; k <= 5; k++)
            {
                q += off;
                if (_cell[q] == Wall) break;
                if (_cell[q] != Empty || _status[color][q] != StWin) continue;
                if (n == 0) { first = q; n = 1; }
                else if (q != first) { second = q; return 2; }
            }
        }
        return n;
    }

    /// <summary>空点 p に color を置くと「内側空点の四」の窓ができるか（脅威の候補か）。</summary>
    public bool CouldMakeThreat(int p, byte color)
    {
        byte o = Opp(color);
        for (int i = _cellWinStart[p]; i < _cellWinStart[p + 1]; i++)
        {
            int e = _cellWinList[i];
            int id = e >> 3;
            if (_mask[o][id] != 0) continue;
            if (Patterns.IsSplitFour(_mask[color][id] | 1 << (e & 7))) return true;
        }
        return false;
    }

    /// <summary>
    /// 手の並べ替え用の点：自分の窓の伸び＋相手の窓を潰す分＋脅威になるなら加点。
    /// p を含む窓が変わるまで覚えておく（プレイアウトと並べ替えで何度も引くため）。
    /// </summary>
    public int MoveScore(int p, byte color) => _track
        ? _moveScore[color][p] + (_threatWindows[color][p] > 0 ? Patterns.ThreatMoveBonus : 0)
        : ComputeMoveScore(p, color);

    private int ComputeMoveScore(int p, byte color)
    {
        byte o = Opp(color);
        int attack = 0, defense = 0;
        bool threat = false;
        for (int i = _cellWinStart[p]; i < _cellWinStart[p + 1]; i++)
        {
            int e = _cellWinList[i];
            int id = e >> 3;
            int own = _mask[color][id];
            if (_mask[o][id] == 0)
            {
                int after = own | 1 << (e & 7);
                attack += BaseTable[after] - BaseTable[own];
                if (Patterns.IsSplitFour(after)) threat = true;
            }
            else if (own == 0)
            {
                defense += _contrib[o][id];
            }
        }
        return attack + defense + (threat ? Patterns.ThreatMoveBonus : 0);
    }

    // ───────── 内部 ─────────

    private byte Compute(int p, byte s)
    {
        bool win = false, lose = false;
        for (int d = 0; d < 4; d++)
        {
            int off = Dir[d];
            int n = 1;
            int q = p + off;
            while (_cell[q] == s) { n++; q += off; }
            q = p - off;
            while (_cell[q] == s) { n++; q -= off; }
            if (n == 4) lose = true;
            else if (n == 5) win = true;
            else if (n >= 6)
            {
                if (Rules.Overline == OverlineRule.Win) win = true;
                else if (Rules.Overline == OverlineRule.Lose) lose = true;
            }
        }
        if (win && (!lose || Rules.FiveBeatsFour)) return StWin;
        return lose ? StLose : StNeutral;
    }

    private void SetStatus(int p, byte color, byte st)
    {
        byte old = _status[color][p];
        if (old == st) return;
        if (old == StWin) _winCount[color]--;
        if (st == StWin) _winCount[color]++;
        bool otherLose = _status[Opp(color)][p] == StLose;
        if (old == StLose)
        {
            _loseCount[color]--;
            if (otherLose) _bothLose--;
        }
        if (st == StLose)
        {
            _loseCount[color]++;
            if (otherLose) _bothLose++;
        }
        _status[color][p] = st;
        _changed.Add(p);
    }

    /// <summary>p を通る s の連の両端の先にある空点の判定を作り直す。</summary>
    private void UpdateRunEnds(int p, byte s)
    {
        for (int d = 0; d < 4; d++)
        {
            int off = Dir[d];
            int q = p + off;
            while (_cell[q] == s) q += off;
            if (_cell[q] == Empty) SetStatus(q, s, Compute(q, s));
            q = p - off;
            while (_cell[q] == s) q -= off;
            if (_cell[q] == Empty) SetStatus(q, s, Compute(q, s));
        }
    }

    /// <summary>変わり得る窓（p を含む窓と、判定が変わった空点を含む窓）を重複なく集める。</summary>
    private void CollectAffected(int p)
    {
        _stamp++;
        if (_stamp == int.MaxValue)
        {
            Array.Clear(_windowStamp);
            _stamp = 1;
        }
        _affected.Clear();
        AddAffected(p);
        _affectedWithStone = _affected.Count;
        foreach (var q in _changed) AddAffected(q);
    }

    /// <summary>石の並びが変わる窓（p を含む窓）の古い寄与を引く。他の窓は点が変わったときだけ守りの分を直す。</summary>
    private void RemoveStoneWindowTerms()
    {
        if (!_track) return;
        for (int i = 0; i < _affectedWithStone; i++) Terms(_affected[i], -1);
    }

    private void AddAffected(int p)
    {
        for (int i = _cellWinStart[p]; i < _cellWinStart[p + 1]; i++)
        {
            int id = _cellWinList[i] >> 3;
            if (_windowStamp[id] == _stamp) continue;
            _windowStamp[id] = _stamp;
            _affected.Add(id);
        }
    }

    /// <summary>集めた窓の点を作り直し、手の点へ新しい寄与を足す（古い寄与は呼ぶ前に引いておく）。</summary>
    private void RescoreAffected()
    {
        if (!_track)
        {
            foreach (var id in _affected)
            {
                RescoreWindow(id, Black);
                RescoreWindow(id, White);
            }
            return;
        }
        for (int i = 0; i < _affected.Count; i++)
        {
            int id = _affected[i];
            if (i < _affectedWithStone)
            {
                RescoreWindow(id, Black);
                RescoreWindow(id, White);
                Terms(id, 1);
                continue;
            }
            // 石の並びは同じ。窓の点（相手から見た守りの価値）が変わった分だけ直す。
            int ob = _contrib[Black][id], ow = _contrib[White][id];
            bool cb = RescoreWindow(id, Black), cw = RescoreWindow(id, White);
            if (!cb && !cw) continue;
            int mb = _mask[Black][id], mw = _mask[White][id];
            int b = id * 5;
            if (cw && mb == 0 && mw != 0)
            {
                int d = _contrib[White][id] - ow;
                for (int k = 0; k < 5; k++) _moveScore[Black][_windowCells[b + k]] += d;
            }
            if (cb && mw == 0 && mb != 0)
            {
                int d = _contrib[Black][id] - ob;
                for (int k = 0; k < 5; k++) _moveScore[White][_windowCells[b + k]] += d;
            }
        }
    }

    /// <summary>窓 id がその 5 セルの手の点へ与える寄与を、sign 倍して足す。</summary>
    private void Terms(int id, int sign)
    {
        int b = id * 5;
        int mb = _mask[Black][id], mw = _mask[White][id];
        int cb = _contrib[Black][id], cw = _contrib[White][id];
        var sB = _moveScore[Black];
        var sW = _moveScore[White];
        for (int k = 0; k < 5; k++)
        {
            int q = _windowCells[b + k], bit = 1 << k;
            if (mw == 0)
            {
                int after = mb | bit;
                sB[q] += sign * (BaseTable[after] - BaseTable[mb]);
                if (SplitFour[after]) _threatWindows[Black][q] += sign;
            }
            else if (mb == 0) sB[q] += sign * cw;
            if (mb == 0)
            {
                int after = mw | bit;
                sW[q] += sign * (BaseTable[after] - BaseTable[mw]);
                if (SplitFour[after]) _threatWindows[White][q] += sign;
            }
            else if (mw == 0) sW[q] += sign * cb;
        }
    }

    /// <summary>窓の点を作り直す。変わったら true。</summary>
    private bool RescoreWindow(int id, byte color)
    {
        int v = 0;
        if (_mask[Opp(color)][id] == 0)
        {
            int own = _mask[color][id];
            if (own != 0)
            {
                int dead = 0, win = 0, b = id * 5;
                for (int k = 0; k < 5; k++)
                {
                    if ((own >> k & 1) != 0) continue;
                    byte st = _status[color][_windowCells[b + k]];
                    if (st == StLose) dead |= 1 << k;
                    else if (st == StWin) win |= 1 << k;
                }
                v = WindowTable[own << 10 | dead << 5 | win];
            }
        }
        int old = _contrib[color][id];
        if (old == v) return false;
        _total[color] += v - old;
        _contrib[color][id] = v;
        return true;
    }

    private void AddNear(int p, int delta)
    {
        int x0 = X(p), y0 = Y(p);
        for (int dy = -NearRadius; dy <= NearRadius; dy++)
        {
            int y = y0 + dy;
            if ((uint)y >= (uint)N) continue;
            for (int dx = -NearRadius; dx <= NearRadius; dx++)
            {
                int x = x0 + dx;
                if ((uint)x >= (uint)N) continue;
                _near[Index(x, y)] += delta;
            }
        }
    }

    private void RebuildDerived()
    {
        Array.Clear(_winCount);
        Array.Clear(_loseCount);
        _bothLose = 0;
        Array.Clear(_total);
        foreach (var p in Cells)
        {
            for (byte c = 1; c <= 2; c++)
            {
                byte st = _cell[p] == Empty ? Compute(p, c) : StNeutral;
                _status[c][p] = st;
                if (st == StWin) _winCount[c]++;
                if (st == StLose) _loseCount[c]++;
            }
            if (_status[Black][p] == StLose && _status[White][p] == StLose) _bothLose++;
        }
        for (int id = 0; id < _windowCount; id++)
        {
            for (byte c = 1; c <= 2; c++)
            {
                int m = 0;
                for (int k = 0; k < 5; k++)
                    if (_cell[_windowCells[id * 5 + k]] == c) m |= 1 << k;
                _mask[c][id] = m;
                _contrib[c][id] = 0;
            }
        }
        for (int c = 1; c <= 2; c++)
        {
            Array.Clear(_moveScore[c]);
            Array.Clear(_threatWindows[c]);
        }
        for (int id = 0; id < _windowCount; id++)
        {
            RescoreWindow(id, Black);
            RescoreWindow(id, White);
            if (_track) Terms(id, 1);
        }
    }

    /// <summary>差分で保っている値を、一から作り直した値と比べる（テスト用）。食い違いの説明を返す。</summary>
    internal string? Validate()
    {
        foreach (var p in Cells)
            for (byte c = 1; c <= 2; c++)
            {
                byte want = _cell[p] == Empty ? Compute(p, c) : StNeutral;
                if (_status[c][p] != want) return $"status {ToMoveStruct(p)} color {c}: {_status[c][p]} != {want}";
            }
        for (byte c = 1; c <= 2; c++)
        {
            int wins = Cells.Count(p => _status[c][p] == StWin);
            if (wins != _winCount[c]) return $"winCount {c}: {_winCount[c]} != {wins}";
            int loses = Cells.Count(p => _status[c][p] == StLose);
            if (loses != _loseCount[c]) return $"loseCount {c}: {_loseCount[c]} != {loses}";
        }
        int both = Cells.Count(p => _status[Black][p] == StLose && _status[White][p] == StLose);
        if (both != _bothLose) return $"bothLose: {_bothLose} != {both}";
        var totals = new int[3];
        for (int id = 0; id < _windowCount; id++)
            for (byte c = 1; c <= 2; c++)
            {
                int m = 0;
                for (int k = 0; k < 5; k++)
                    if (_cell[_windowCells[id * 5 + k]] == c) m |= 1 << k;
                if (m != _mask[c][id]) return $"mask window {id} color {c}";
                int saved = _contrib[c][id];
                int before = _total[c];
                RescoreWindow(id, c);
                if (_contrib[c][id] != saved) return $"contrib window {id} color {c}: {saved} != {_contrib[c][id]}";
                _total[c] = before;
                totals[c] += saved;
            }
        for (byte c = 1; c <= 2; c++)
            if (totals[c] != _total[c]) return $"total {c}: {_total[c]} != {totals[c]}";
        foreach (var p in Cells)
        {
            if (_cell[p] != Empty) continue;
            for (byte c = 1; c <= 2; c++)
                if (MoveScore(p, c) != ComputeMoveScore(p, c)) return $"move score {ToMoveStruct(p)} color {c}: {MoveScore(p, c)} != {ComputeMoveScore(p, c)}";
        }
        return null;
    }

    // ───────── 窓の点の表 ─────────

    /// <summary>
    /// 窓の点。own = 自分の石、dead = 自分が置くと負けになる空点、win = 自分の勝ち点（空点のみ）。
    /// 3 石の窓は「自滅点でない空点を 1 つ埋めて内側空点の四になれる」埋め方の数で点を付ける。
    /// </summary>
    private static int WindowScore(int own, int dead, int win)
    {
        int c = BitOperations.PopCount((uint)own);
        switch (c)
        {
            case 1: return 1;
            case 2:
                {
                    int v = 2;
                    for (int i = 0; i < 5; i++)
                        if ((own >> i & 1) == 0 && (dead >> i & 1) == 0 && Good3(own | 1 << i, dead) > 0) v += 3;
                    return v;
                }
            case 3:
                {
                    int g = Good3(own, dead);
                    return g == 0 ? 3 : 10 + 30 * g;
                }
            case 4:
                {
                    if (!Patterns.IsSplitFour(own)) return 0;
                    int gap = ~own & 31;
                    return (win & gap) != 0 ? ThreatWindowScore : 6;
                }
            default: return 0;
        }
    }

    private static int Good3(int own, int dead)
    {
        int g = 0;
        for (int i = 0; i < 5; i++)
            if ((own >> i & 1) == 0 && (dead >> i & 1) == 0 && Patterns.IsSplitFour(own | 1 << i)) g++;
        return g;
    }

    private static int[] BuildWindowTable()
    {
        var t = new int[1 << 15];
        for (int own = 0; own < 32; own++)
            for (int dead = 0; dead < 32; dead++)
            {
                if ((dead & own) != 0) continue;
                for (int win = 0; win < 32; win++)
                {
                    if ((win & (own | dead)) != 0) continue;
                    t[own << 10 | dead << 5 | win] = WindowScore(own, dead, win);
                }
            }
        return t;
    }

    private static int[] BuildBaseTable()
    {
        var t = new int[32];
        for (int m = 0; m < 32; m++) t[m] = WindowScore(m, 0, 0);
        return t;
    }
}
