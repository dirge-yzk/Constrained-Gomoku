using ConstrainedGomoku.AI;

namespace ConstrainedGomoku.Tests;

public class AiTests
{
    private static readonly GameRules R = GameRules.Default;

    private static Game Position(string board, Stone toMove) => new(R, Board.Parse(board, R.BoardSize), toMove);

    /// <summary>探索する AI（名前 → 持ち時間を受けて作る）。</summary>
    private static IPlayer MakeSearcher(string kind, int ms) => kind switch
    {
        "v1" => new SearchAi(new SearchAiOptions { TimeLimit = TimeSpan.FromMilliseconds(ms) }),
        "ab" => new AlphaBetaAi(new AlphaBetaOptions { TimeLimit = TimeSpan.FromMilliseconds(ms) }),
        "mcts" => new MctsAi(new MctsOptions { TimeLimit = TimeSpan.FromMilliseconds(ms), Seed = 1 }),
        "cpu" => new HeuristicCpu(seed: 1, noise: 0),
        _ => throw new ArgumentException(kind),
    };

    private static string? Reason(IPlayer p) => p switch
    {
        SearchAi s => s.LastReport?.Reason,
        AlphaBetaAi s => s.LastReport?.Reason,
        MctsAi s => s.LastReport?.Reason,
        _ => null,
    };

    public static IEnumerable<object[]> AllPlayers() => [["v1"], ["ab"], ["mcts"], ["cpu"]];
    public static IEnumerable<object[]> Searchers() => [["v1"], ["ab"], ["mcts"]];

    [Theory]
    [MemberData(nameof(AllPlayers))]
    public void TakesImmediateWin_EvenWhenOpponentThreatens(string kind)
    {
        // 黒は (4,5) を埋めれば五。白も (4,9) に勝ち点を持つが、先に勝てばよい。
        const string board = """
            ...............
            ...............
            ...............
            ...............
            ...............
            ..XX.XX........
            ...O...........
            .....O.........
            ...............
            ..OO.OO........
            """;
        var g = Position(board, Stone.Black);
        Assert.Equal(new Move(4, 5), MakeSearcher(kind, 300).ChooseMove(g));
    }

    [Theory]
    [MemberData(nameof(AllPlayers))]
    public void BlocksTheOpponentsGap(string kind)
    {
        const string board = """
            ...............
            ...............
            ...............
            ...............
            ...............
            ..OO.OO........
            ...............
            ...X...........
            ......X........
            .........X.....
            """;
        var g = Position(board, Stone.Black);
        Assert.Equal(new Move(4, 5), MakeSearcher(kind, 300).ChooseMove(g));
    }

    [Theory]
    [MemberData(nameof(AllPlayers))]
    public void DoesNotExtendThreeIntoFour(string kind)
    {
        const string board = """
            ...............
            ...............
            ...............
            ...............
            ...............
            ...............
            ......O........
            .....XXX.......
            ......O........
            """;
        var g = Position(board, Stone.Black);
        var m = MakeSearcher(kind, 300).ChooseMove(g);
        Assert.NotEqual(MoveOutcome.Lose, Referee.Preview(g.Board.Clone(), R, m.X, m.Y, Stone.Black));
    }

    [Theory]
    [MemberData(nameof(Searchers))]
    public void WinsByThreatWhoseBlockIsSuicideForTheDefender(string kind)
    {
        // 黒 E1 で XX_XX。白が C1 で塞ぐと白の縦 C1〜C4 が四で白の負け。
        const string board = """
            XX.X...........
            ..O............
            ..O............
            ..O............
            """;
        var g = Position(board, Stone.Black);
        var ai = MakeSearcher(kind, 2000); // VCF は見つかり次第返るので、長い持ち時間でも遅くならない
        var m = ai.ChooseMove(g);
        Assert.Equal(new Move(4, 0), m);
        Assert.Equal("vcf", Reason(ai));
        PlayOutAndAssertWinner(g, Stone.Black, maxMoves: 4, kind);
    }

    [Theory]
    [MemberData(nameof(Searchers))]
    public void FindsDoubleThreat(string kind)
    {
        // 黒 I6 で 横 XX_XX（H6）と 縦 XXX_X（I9）の勝ち点が同時にできる
        const string board = """
            ...............
            .O.............
            ...............
            ...............
            ...............
            .....XX..X.....
            ........X......
            ........X......
            ...............
            ........X......
            ............O..
            ...............
            ...............
            .O.............
            """;
        var g = Position(board, Stone.Black);
        var ai = MakeSearcher(kind, 2000);
        ai.ChooseMove(g);
        Assert.Equal("vcf", Reason(ai));
        PlayOutAndAssertWinner(g, Stone.Black, maxMoves: 12, kind);
    }

    [Theory]
    [MemberData(nameof(Searchers))]
    public void DefenderSeesThreatSequence(string kind)
    {
        // 白番。黒は E1 で詰み（白の C1 塞ぎが自滅）。白は先に筋を消す必要がある。
        const string board = """
            XX.X...........
            ..O............
            ..O............
            ..O............
            ...............
            .........O.....
            """;
        var g = Position(board, Stone.White);
        var m = MakeSearcher(kind, 1000).ChooseMove(g);
        g.Play(m);
        Assert.Equal(GameStatus.Ongoing, g.Status);
        // 白の手のあと、黒の AI が連続脅威の勝ちを見つけられないこと
        var black = MakeSearcher("ab", 2000);
        black.ChooseMove(g);
        Assert.NotEqual("vcf", Reason(black));
    }

    [Theory]
    [InlineData("v1", 11)]
    [InlineData("ab", 22)]
    [InlineData("ab", 33)]
    [InlineData("mcts", 44)]
    [InlineData("mcts", 55)]
    public void NeverSuicidesWhenASafeMoveExists_RandomPositions(string kind, int seed)
    {
        var g = new Game(R);
        var cpu = new HeuristicCpu(seed, noise: 40);
        for (int i = 0; i < 24 && g.Status == GameStatus.Ongoing; i++) g.Play(cpu.ChooseMove(g));
        if (g.Status != GameStatus.Ongoing) return;

        var me = g.ToMove;
        var b = g.Board.Clone();
        bool anyWin = false, anySafe = false;
        for (int y = 0; y < b.Size; y++)
            for (int x = 0; x < b.Size; x++)
            {
                if (b[x, y] != Stone.Empty) continue;
                var o = Referee.Preview(b, R, x, y, me);
                anyWin |= o == MoveOutcome.Win;
                anySafe |= o is MoveOutcome.Continue or MoveOutcome.Draw;
            }

        var m = MakeSearcher(kind, 150).ChooseMove(g);
        var chosen = Referee.Preview(b, R, m.X, m.Y, me);
        if (anyWin) Assert.Equal(MoveOutcome.Win, chosen);
        else if (anySafe) Assert.NotEqual(MoveOutcome.Lose, chosen);
    }

    [Theory]
    [MemberData(nameof(Searchers))]
    public void ChoosesCenterOnEmptyBoard(string kind)
    {
        Assert.Equal(new Move(7, 7), MakeSearcher(kind, 300).ChooseMove(new Game(R)));
    }

    [Theory]
    [MemberData(nameof(Searchers))]
    public void PlaysAFullGameOnSmallBoardWithoutIllegalMoves(string kind)
    {
        var rules = R with { BoardSize = 7 };
        var g = new Game(rules);
        var a = MakeSearcher(kind, 30);
        var b = new HeuristicCpu(3);
        while (g.Status == GameStatus.Ongoing)
        {
            var m = (g.ToMove == Stone.Black ? a : b).ChooseMove(g);
            Assert.True(g.IsLegal(m));
            g.Play(m);
        }
    }

    [Theory]
    [MemberData(nameof(Searchers))]
    public void PlaysOnlyAdjacentMovesUnderAdjacentRule(string kind)
    {
        // 9 路で最後まで指す。盤が埋まりかけて「隣に自滅しない手が無い」局面も通る。
        var rules = R with { BoardSize = 9, AdjacentOnly = true };
        for (int seed = 0; seed < 3; seed++)
        {
            var g = new Game(rules);
            var a = MakeSearcher(kind, 20);
            var b = new HeuristicCpu(seed);
            while (g.Status == GameStatus.Ongoing)
            {
                var m = (g.ToMove == Stone.Black ? a : b).ChooseMove(g);
                Assert.True(g.IsLegal(m), $"{kind} の {g.History.Count + 1} 手目 {m} は隣接ルールで非合法");
                g.Play(m);
            }
        }
    }

    /// <summary>両者同じ種類の AI で最後まで指し、winner が maxMoves 手以内に勝つこと。</summary>
    private static void PlayOutAndAssertWinner(Game g, Stone winner, int maxMoves, string kind)
    {
        var a = MakeSearcher(kind, 2000);
        var b = MakeSearcher(kind, 2000);
        for (int i = 0; i < maxMoves && g.Status == GameStatus.Ongoing; i++)
        {
            var p = g.ToMove == winner ? a : b;
            g.Play(p.ChooseMove(g));
        }
        Assert.Equal(winner, g.Winner);
    }
}
