namespace ConstrainedGomoku.AI;

/// <summary>探索用の作業盤。候補点（石から 2 マス以内の空点）を増分で保つ。</summary>
internal sealed class SearchState
{
    private const int Radius = 2;
    private readonly int[] _near;

    public SearchState(Board board, GameRules rules, Stone toMove)
    {
        Board = board.Clone();
        Rules = rules;
        Size = board.Size;
        ToMove = toMove;
        _near = new int[Size * Size];
        for (int i = 0; i < _near.Length; i++)
            if (Board.At(i) != Stone.Empty) AddNear(i, 1);
    }

    public Board Board { get; }
    public GameRules Rules { get; }
    public int Size { get; }
    public Stone ToMove { get; set; }
    public int Center => (Size / 2) * Size + Size / 2;

    public int X(int idx) => idx % Size;
    public int Y(int idx) => idx / Size;
    public Move ToMoveStruct(int idx) => new(idx % Size, idx / Size);
    public int Index(Move m) => m.Y * Size + m.X;

    private void AddNear(int idx, int delta)
    {
        int x = idx % Size, y = idx / Size;
        for (int dy = -Radius; dy <= Radius; dy++)
        {
            int ny = y + dy;
            if ((uint)ny >= (uint)Size) continue;
            for (int dx = -Radius; dx <= Radius; dx++)
            {
                int nx = x + dx;
                if ((uint)nx >= (uint)Size) continue;
                _near[ny * Size + nx] += delta;
            }
        }
    }

    /// <summary>手番の石を置いて手番を渡す。</summary>
    public void Make(int idx)
    {
        Board.Place(idx % Size, idx / Size, ToMove);
        AddNear(idx, 1);
        ToMove = ToMove.Opponent();
    }

    public void Unmake(int idx)
    {
        Board.Remove(idx % Size, idx / Size);
        AddNear(idx, -1);
        ToMove = ToMove.Opponent();
    }

    public void Candidates(List<int> list)
    {
        list.Clear();
        if (Board.StoneCount == 0)
        {
            list.Add(Center);
            return;
        }
        for (int i = 0; i < _near.Length; i++)
            if (_near[i] > 0 && Board.At(i) == Stone.Empty
                && (!Rules.AdjacentOnly || Board.HasNeighbor(i % Size, i / Size))) list.Add(i);
    }

    public MoveOutcome Preview(int idx, Stone s) => Referee.Preview(Board, Rules, idx % Size, idx / Size, s);

    public int MoveScore(int idx, Stone s) => Patterns.MoveScore(Board, idx % Size, idx / Size, s);

    public bool CouldMakeThreat(int idx, Stone s) => Patterns.CouldMakeThreat(Board, idx % Size, idx / Size, s);

    /// <summary>s が次に置けば勝つ空点（候補の中から）を最大 limit 個集める。</summary>
    public int WinCells(List<int> candidates, Stone s, List<int>? output, int limit = int.MaxValue)
    {
        output?.Clear();
        int n = 0;
        foreach (var c in candidates)
        {
            if (Preview(c, s) != MoveOutcome.Win) continue;
            output?.Add(c);
            if (++n >= limit) break;
        }
        return n;
    }

    /// <summary>
    /// idx を通る 4 本の線上（±4 マス）で、s が置けば勝つ空点を数える（最大 2）。
    /// 直前に idx へ石を置いた側の「新しくできた勝ち点」を調べるのに使う。
    /// </summary>
    public int LineWinCells(int idx, Stone s, out int first, out int second)
    {
        first = second = -1;
        int n = 0, x0 = idx % Size, y0 = idx / Size;
        foreach (var (dx, dy) in Referee.Directions)
        {
            for (int k = -4; k <= 4; k++)
            {
                if (k == 0) continue;
                int x = x0 + k * dx, y = y0 + k * dy;
                if (!Board.InBounds(x, y) || Board[x, y] != Stone.Empty) continue;
                if (Referee.Preview(Board, Rules, x, y, s) != MoveOutcome.Win) continue;
                int c = y * Size + x;
                if (n == 0) { first = c; n = 1; }
                else if (c != first) { second = c; return 2; }
            }
        }
        return n;
    }
}
