using ConstrainedGomoku.AI;

namespace ConstrainedGomoku.Tests;

/// <summary>高速盤面の差分更新が、毎回一から計算した値と一致することを乱数の対局で確かめる。</summary>
public class PositionTests
{
    public static IEnumerable<object[]> Variants() =>
    [
        [new GameRules()],
        [new GameRules { Overline = OverlineRule.Neutral, FiveBeatsFour = false }],
        [new GameRules { Overline = OverlineRule.Lose }],
        [new GameRules { BoardSize = 9 }],
    ];

    [Theory]
    [MemberData(nameof(Variants))]
    public void IncrementalStateMatchesFromScratch(GameRules rules)
    {
        for (int seed = 0; seed < 12; seed++)
        {
            var rng = new Random(seed);
            var board = new Board(rules.BoardSize);
            var pos = new Position(board, rules, Stone.Black);
            ulong startHash = pos.Hash;
            var stone = Stone.Black;
            var hashes = new List<ulong>();
            int c = rules.BoardSize / 2;
            for (int ply = 0; ply < 70; ply++)
            {
                // 中央寄りに置いて連ができやすくする（終局しても続けて、負けの形も混ぜる）
                int x, y;
                do
                {
                    x = Math.Clamp(c + (int)Math.Round(rng.NextDouble() * 8 - 4), 0, rules.BoardSize - 1);
                    y = Math.Clamp(c + (int)Math.Round(rng.NextDouble() * 8 - 4), 0, rules.BoardSize - 1);
                    if (board.StoneCount > rules.BoardSize * rules.BoardSize - 5) { x = rng.Next(rules.BoardSize); y = rng.Next(rules.BoardSize); }
                } while (board[x, y] != Stone.Empty);
                if (board.IsFull) break;

                hashes.Add(pos.Hash);
                board.Place(x, y, stone);
                pos.Make(pos.Index(x, y));
                stone = stone.Opponent();
                CheckAgainstReferee(board, rules, pos);
                // 手の点の覚えを埋めておき、次の手のあとで食い違いが無いかを Validate が見る
                foreach (var p in pos.Cells)
                    if (pos.IsEmpty(p) && rng.Next(3) == 0) pos.MoveScore(p, Position.Black);
                if (board.StoneCount == rules.BoardSize * rules.BoardSize) break;
            }
            // 全部戻すと、途中のハッシュも元通り
            for (int i = hashes.Count - 1; i >= 0; i--)
            {
                pos.Unmake();
                Assert.Equal(hashes[i], pos.Hash);
                if (i % 7 == 0) Assert.Null(pos.Validate());
            }
            Assert.Equal(startHash, pos.Hash);
            Assert.Equal(0, pos.StoneCount);
            Assert.Null(pos.Validate());
        }
    }

    [Fact]
    public void ConstructedFromBoardMatchesIncremental()
    {
        var rules = GameRules.Default;
        var board = Board.Parse("""
            ...............
            ..XX.XX........
            ...O...........
            ..OOO.X........
            ......X........
            """, 15);
        var pos = new Position(board, rules, Stone.Black);
        Assert.Null(pos.Validate());
        CheckAgainstReferee(board, rules, pos);
        Assert.Equal(1, pos.WinCount(Position.Black));
        Assert.Equal(pos.Index(4, 1), pos.FindWinCells(Position.Black, out _, out _) == 1 ? FirstWin(pos) : -1);
    }

    private static int FirstWin(Position pos)
    {
        pos.FindWinCells(Position.Black, out int f, out _);
        return f;
    }

    private static void CheckAgainstReferee(Board board, GameRules rules, Position pos)
    {
        for (int y = 0; y < board.Size; y++)
            for (int x = 0; x < board.Size; x++)
            {
                if (board[x, y] != Stone.Empty) continue;
                foreach (var s in new[] { Stone.Black, Stone.White })
                {
                    var o = Referee.Preview(board, rules, x, y, s);
                    byte want = o switch
                    {
                        MoveOutcome.Win => Position.StWin,
                        MoveOutcome.Lose => Position.StLose,
                        _ => Position.StNeutral,
                    };
                    Assert.True(want == pos.Status(pos.Index(x, y), (byte)s),
                        $"{new Move(x, y)} {s}: referee {o}, position {pos.Status(pos.Index(x, y), (byte)s)}\n{board}");
                }
            }
        Assert.Null(pos.Validate());
    }
}
