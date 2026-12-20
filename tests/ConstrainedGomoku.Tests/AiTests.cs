using ConstrainedGomoku.AI;

namespace ConstrainedGomoku.Tests;

public class AiTests
{
    private static readonly GameRules R = GameRules.Default;

    private static SearchAi Ai(int ms = 300) => new(new SearchAiOptions { TimeLimit = TimeSpan.FromMilliseconds(ms) });

    private static Game Position(string board, Stone toMove) => new(R, Board.Parse(board, R.BoardSize), toMove);

    public static IEnumerable<object[]> Players() =>
    [
        [new Func<IPlayer>(() => Ai())],
        [new Func<IPlayer>(() => new HeuristicCpu(seed: 1, noise: 0))],
    ];

    [Theory]
    [MemberData(nameof(Players))]
    public void TakesImmediateWin_EvenWhenOpponentThreatens(Func<IPlayer> make)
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
        Assert.Equal(new Move(4, 5), make().ChooseMove(g));
    }

    [Theory]
    [MemberData(nameof(Players))]
    public void BlocksTheOpponentsGap(Func<IPlayer> make)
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
        Assert.Equal(new Move(4, 5), make().ChooseMove(g));
    }

    [Theory]
    [MemberData(nameof(Players))]
    public void DoesNotExtendThreeIntoFour(Func<IPlayer> make)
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
        var m = make().ChooseMove(g);
        Assert.NotEqual(MoveOutcome.Lose, Referee.Preview(g.Board.Clone(), R, m.X, m.Y, Stone.Black));
    }

    [Fact]
    public void WinsByThreatWhoseBlockIsSuicideForTheDefender()
    {
        // 黒 E1 で XX_XX。白が C1 で塞ぐと白の縦 C1〜C4 が四で白の負け。
        const string board = """
            XX.X...........
            ..O............
            ..O............
            ..O............
            """;
        var g = Position(board, Stone.Black);
        var ai = Ai(2000); // VCF は見つかり次第返るので、長い持ち時間でも遅くならない
        var m = ai.ChooseMove(g);
        Assert.Equal(new Move(4, 0), m);
        Assert.Equal("vcf", ai.LastReport!.Reason);
        PlayOutAndAssertWinner(g, Stone.Black, maxMoves: 4);
    }

    [Fact]
    public void FindsDoubleThreat()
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
        var ai = Ai(2000); // VCF は見つかり次第返るので、長い持ち時間でも遅くならない
        ai.ChooseMove(g);
        Assert.Equal("vcf", ai.LastReport!.Reason);
        PlayOutAndAssertWinner(g, Stone.Black, maxMoves: 12);
    }

    [Fact]
    public void DefenderSeesThreatSequence()
    {
        // 白番。黒は E1 で詰み（白の C1 塞ぎが自滅）。白は先に E1 か C1 以外で筋を消す必要がある。
        const string board = """
            XX.X...........
            ..O............
            ..O............
            ..O............
            ...............
            .........O.....
            """;
        var g = Position(board, Stone.White);
        var ai = Ai(2000); // VCF は見つかり次第返るので、長い持ち時間でも遅くならない
        var m = ai.ChooseMove(g);
        g.Play(m);
        Assert.Equal(GameStatus.Ongoing, g.Status);
        // 白の手のあと、黒の探索 AI が勝ち筋を見つけられないこと
        var black = Ai(2000);
        black.ChooseMove(g);
        Assert.NotEqual("vcf", black.LastReport!.Reason);
    }

    [Theory]
    [InlineData(11)]
    [InlineData(22)]
    [InlineData(33)]
    [InlineData(44)]
    [InlineData(55)]
    public void NeverSuicidesWhenASafeMoveExists_RandomPositions(int seed)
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

        var m = Ai(150).ChooseMove(g);
        var chosen = Referee.Preview(b, R, m.X, m.Y, me);
        if (anyWin) Assert.Equal(MoveOutcome.Win, chosen);
        else if (anySafe) Assert.NotEqual(MoveOutcome.Lose, chosen);
    }

    [Fact]
    public void ChoosesCenterOnEmptyBoard()
    {
        Assert.Equal(new Move(7, 7), Ai().ChooseMove(new Game(R)));
    }

    /// <summary>両者 SearchAi で最後まで指し、winner が maxMoves 手以内に勝つこと。</summary>
    private static void PlayOutAndAssertWinner(Game g, Stone winner, int maxMoves)
    {
        var a = Ai(2000);
        var b = Ai(2000);
        for (int i = 0; i < maxMoves && g.Status == GameStatus.Ongoing; i++)
        {
            var p = g.ToMove == winner ? a : b;
            g.Play(p.ChooseMove(g));
        }
        Assert.Equal(winner, g.Winner);
    }
}
