namespace ConstrainedGomoku.Tests;

public class RulesTests
{
    private static readonly GameRules R = GameRules.Default;

    private static MoveOutcome PlayBlack(string board, int x, int y, GameRules? rules = null)
    {
        var r = rules ?? R;
        var b = Board.Parse(board, r.BoardSize);
        return Referee.Preview(b, r, x, y, Stone.Black);
    }

    /// <summary>pattern を (sx,sy) から (dx,dy) 方向に並べ、'.' の位置に黒を置いた結果。</summary>
    private static MoveOutcome FillAlong(string pattern, int dx, int dy, GameRules? rules = null)
    {
        var r = rules ?? R;
        var b = new Board(r.BoardSize);
        int sx = 5, sy = 7, gx = -1, gy = -1;
        for (int k = 0; k < pattern.Length; k++)
        {
            int x = sx + k * dx, y = sy + k * dy;
            if (pattern[k] == 'X') b.Place(x, y, Stone.Black);
            else if (pattern[k] == 'O') b.Place(x, y, Stone.White);
            else if (pattern[k] == '.') { gx = x; gy = y; }
        }
        return Referee.Preview(b, r, gx, gy, Stone.Black);
    }

    [Theory]
    [InlineData("XXX.", 1, 0)]
    [InlineData("XXX.", 0, 1)]
    [InlineData("XXX.", 1, 1)]
    [InlineData("XXX.", 1, -1)]
    [InlineData(".XXX", 1, 0)]
    [InlineData("XX.X", 0, 1)]
    [InlineData("X.XX", 1, 1)]
    [InlineData("OXXX.", 1, 0)]   // 片側が塞がっていても四は四
    [InlineData("OXXX.O", 1, -1)] // 両側が塞がっていても負け
    public void ExactFourLoses(string pattern, int dx, int dy)
    {
        Assert.Equal(MoveOutcome.Lose, FillAlong(pattern, dx, dy));
    }

    [Theory]
    [InlineData("XX.XX", 1, 0)]
    [InlineData("XX.XX", 0, 1)]
    [InlineData("XX.XX", 1, 1)]
    [InlineData("XX.XX", 1, -1)]
    [InlineData("X.XXX", 1, 0)]
    [InlineData("XXX.X", 0, 1)]
    [InlineData("X.XXX", 1, -1)]
    [InlineData("OXX.XXO", 1, 1)] // 両端が塞がった五でも勝ち
    public void FillingTheGapMakesFive(string pattern, int dx, int dy)
    {
        Assert.Equal(MoveOutcome.Win, FillAlong(pattern, dx, dy));
    }

    [Theory]
    [InlineData("XX.", 1, 0)]
    [InlineData("X.X", 0, 1)]
    [InlineData("XX.O", 1, 1)]
    [InlineData("XXO.X", 1, 0)] // 相手の石で切れている
    public void ShorterRunsContinue(string pattern, int dx, int dy)
    {
        Assert.Equal(MoveOutcome.Continue, FillAlong(pattern, dx, dy));
    }

    [Fact]
    public void FourAtBoardEdgeAndCornerLoses()
    {
        Assert.Equal(MoveOutcome.Lose, PlayBlack(".XXX", 0, 0));
        var b = new Board(15);
        b.Place(11, 11, Stone.Black);
        b.Place(12, 12, Stone.Black);
        b.Place(13, 13, Stone.Black);
        Assert.Equal(MoveOutcome.Lose, Referee.Preview(b, R, 14, 14, Stone.Black));
    }

    [Fact]
    public void OnlyTheMoversStonesCount()
    {
        // 白の 3 連の端に黒を置いても黒は何も起きない
        Assert.Equal(MoveOutcome.Continue, PlayBlack("OOO.", 3, 0));
    }

    [Theory]
    [InlineData(OverlineRule.Win, MoveOutcome.Win)]
    [InlineData(OverlineRule.Neutral, MoveOutcome.Continue)]
    [InlineData(OverlineRule.Lose, MoveOutcome.Lose)]
    public void OverlineFollowsTheRule(OverlineRule rule, MoveOutcome expected)
    {
        var rules = R with { Overline = rule };
        Assert.Equal(expected, PlayBlack("XX.XXX", 2, 0, rules));
        Assert.Equal(expected, FillAlong("XXX.XXX", 0, 1, rules));
    }

    [Theory]
    [InlineData(true, MoveOutcome.Win)]
    [InlineData(false, MoveOutcome.Lose)]
    public void FiveAndFourAtOnceFollowsPrecedence(bool fiveBeatsFour, MoveOutcome expected)
    {
        // (2,5) を埋めると 横に五、縦 (2,2)〜(2,5) に四
        const string board = """
            ...
            ...
            ..X
            ..X
            ..X
            XX.XX
            """;
        Assert.Equal(expected, PlayBlack(board, 2, 5, R with { FiveBeatsFour = fiveBeatsFour }));
    }

    [Fact]
    public void FullBoardIsDraw()
    {
        // どの方向にも 3 連以上が無い 5×5 の模様。最後の 1 マスを埋めると引き分け。
        const string board = """
            XXOOX
            OOXXO
            XXOOX
            OOXXO
            XXOO.
            """;
        var rules = R with { BoardSize = 5 };
        Assert.Equal(MoveOutcome.Draw, PlayBlack(board, 4, 4, rules));
    }

    [Fact]
    public void ParseAndPreviewLeaveBoardUnchanged()
    {
        var b = Board.Parse("XX.XX", 15);
        Assert.Equal(4, b.StoneCount);
        Referee.Preview(b, R, 2, 0, Stone.Black);
        Assert.Equal(4, b.StoneCount);
        Assert.Equal(Stone.Empty, b[2, 0]);
    }
}

public class GameTests
{
    [Fact]
    public void PlayAlternatesAndUndoRestores()
    {
        var g = new Game();
        g.Play(new Move(7, 7));
        Assert.Equal(Stone.White, g.ToMove);
        g.Play(new Move(8, 8));
        Assert.Equal(Stone.Black, g.ToMove);
        g.Undo();
        Assert.Equal(Stone.White, g.ToMove);
        Assert.Equal(Stone.Empty, g.Board[8, 8]);
        Assert.Single(g.History);
    }

    [Fact]
    public void MakingFourLosesForTheMover()
    {
        var g = new Game();
        // 黒: A1 B1 C1 → D1 で四。白はその間に遠くへ。
        foreach (var (b, w) in new[] { ("A1", "H8"), ("B1", "J10"), ("C1", "L12") })
        {
            Play(g, b);
            Play(g, w);
        }
        var outcome = Play(g, "D1");
        Assert.Equal(MoveOutcome.Lose, outcome);
        Assert.Equal(GameStatus.WhiteWon, g.Status);
        Assert.Throws<InvalidOperationException>(() => Play(g, "O15"));

        g.Undo();
        Assert.Equal(GameStatus.Ongoing, g.Status);
        Assert.Equal(Stone.Black, g.ToMove);
    }

    [Fact]
    public void SplitFiveWins()
    {
        var g = new Game();
        foreach (var (b, w) in new[] { ("A1", "H8"), ("B1", "J10"), ("D1", "L12"), ("E1", "N14") })
        {
            Play(g, b);
            Play(g, w);
        }
        Assert.Equal(MoveOutcome.Win, Play(g, "C1"));
        Assert.Equal(GameStatus.BlackWon, g.Status);
        Assert.Equal(Stone.Black, g.Winner);
    }

    [Fact]
    public void OccupiedCellIsRejected()
    {
        var g = new Game();
        Play(g, "H8");
        Assert.False(g.IsLegal(new Move(7, 7)));
        Assert.Throws<InvalidOperationException>(() => g.Play(new Move(7, 7)));
    }

    [Theory]
    [InlineData("H8", 7, 7)]
    [InlineData("a1", 0, 0)]
    [InlineData("O15", 14, 14)]
    public void MoveNotationRoundTrips(string text, int x, int y)
    {
        Assert.True(Move.TryParse(text, 15, out var m));
        Assert.Equal(new Move(x, y), m);
        Assert.Equal(text.ToUpperInvariant(), m.ToString());
    }

    [Theory]
    [InlineData("P1")]
    [InlineData("A16")]
    [InlineData("A0")]
    [InlineData("8H")]
    [InlineData("")]
    public void BadNotationIsRejected(string text)
    {
        Assert.False(Move.TryParse(text, 15, out _));
    }

    [Fact]
    public void AdjacentOnly_AllowsFirstMoveAnywhereThenOnlyNextToStones()
    {
        var g = new Game(GameRules.Default with { AdjacentOnly = true });
        Assert.True(g.IsLegal(new Move(0, 0)));
        Play(g, "H8");
        Assert.True(g.IsLegal(new Move(8, 8)));   // 斜め隣
        Assert.True(g.IsLegal(new Move(6, 7)));   // 横隣
        Assert.False(g.IsLegal(new Move(9, 7)));  // 2 マス先
        Assert.Throws<InvalidOperationException>(() => g.Play(new Move(9, 7)));
        Play(g, "I8");
        Assert.True(g.IsLegal(new Move(9, 7)));   // 相手の石の隣でもよい
    }

    [Fact]
    public void AdjacentOnly_IsOffByDefault()
    {
        var g = new Game();
        Play(g, "H8");
        Assert.True(g.IsLegal(new Move(0, 0)));
    }

    private static MoveOutcome Play(Game g, string text)
    {
        Assert.True(Move.TryParse(text, g.Rules.BoardSize, out var m));
        return g.Play(m);
    }
}
