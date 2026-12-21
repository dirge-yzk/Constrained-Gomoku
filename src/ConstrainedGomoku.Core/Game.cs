namespace ConstrainedGomoku;

/// <summary>1 局の進行（手番・履歴・終局・待った）。UI からはこれだけ触ればよい。</summary>
public sealed class Game
{
    private readonly List<Move> _history = [];

    public Game(GameRules? rules = null)
    {
        Rules = rules ?? GameRules.Default;
        Board = new Board(Rules.BoardSize);
    }

    /// <summary>途中局面から始める（問題・テスト用）。盤は複製して使う。</summary>
    public Game(GameRules rules, Board board, Stone toMove)
    {
        if (board.Size != rules.BoardSize) throw new ArgumentException("盤の大きさがルールと違う。", nameof(board));
        if (toMove == Stone.Empty) throw new ArgumentException("手番が空。", nameof(toMove));
        Rules = rules;
        Board = board.Clone();
        ToMove = toMove;
    }

    public GameRules Rules { get; }
    public Board Board { get; }
    public Stone ToMove { get; private set; } = Stone.Black;
    public GameStatus Status { get; private set; } = GameStatus.Ongoing;
    public MoveOutcome LastOutcome { get; private set; } = MoveOutcome.Continue;
    public IReadOnlyList<Move> History => _history;
    public Move? LastMove => _history.Count > 0 ? _history[^1] : null;

    public Stone Winner => Status switch
    {
        GameStatus.BlackWon => Stone.Black,
        GameStatus.WhiteWon => Stone.White,
        _ => Stone.Empty,
    };

    public bool IsLegal(Move m) =>
        Status == GameStatus.Ongoing && Board.InBounds(m.X, m.Y) && Board[m] == Stone.Empty
        && (!Rules.AdjacentOnly || Board.StoneCount == 0 || Board.HasNeighbor(m.X, m.Y));

    /// <summary>手番の石を置く。負けになる手（ちょうど四）も合法手で、指せば即負け。</summary>
    public MoveOutcome Play(Move m)
    {
        if (Status != GameStatus.Ongoing) throw new InvalidOperationException("対局は終わっている。");
        if (!Board.InBounds(m.X, m.Y)) throw new ArgumentOutOfRangeException(nameof(m), $"盤外: {m}");
        if (Board[m] != Stone.Empty) throw new InvalidOperationException($"既に石がある: {m}");
        if (!IsLegal(m)) throw new InvalidOperationException($"石の隣ではない: {m}");

        var s = ToMove;
        Board.Place(m.X, m.Y, s);
        _history.Add(m);
        var o = Referee.Judge(Board, Rules, m.X, m.Y);
        LastOutcome = o;
        Status = o switch
        {
            MoveOutcome.Win => s == Stone.Black ? GameStatus.BlackWon : GameStatus.WhiteWon,
            MoveOutcome.Lose => s == Stone.Black ? GameStatus.WhiteWon : GameStatus.BlackWon,
            MoveOutcome.Draw => GameStatus.Draw,
            _ => GameStatus.Ongoing,
        };
        ToMove = s.Opponent();
        return o;
    }

    /// <summary>直前の 1 手を戻す（終局も取り消す）。</summary>
    public void Undo()
    {
        if (_history.Count == 0) throw new InvalidOperationException("戻す手が無い。");
        var m = _history[^1];
        var s = Board[m];
        Board.Remove(m.X, m.Y);
        _history.RemoveAt(_history.Count - 1);
        ToMove = s;
        Status = GameStatus.Ongoing;
        LastOutcome = MoveOutcome.Continue;
    }
}
