namespace ConstrainedGomoku;

/// <summary>
/// 勝敗判定。置いた石を通る 4 方向の連だけを見る（他の場所の形は 1 手では変わらないため）。
/// <list type="bullet">
/// <item>ちょうど 4 連 → 置いた側の負け（両端が塞がっていても、盤端でも負け）。</item>
/// <item>ちょうど 5 連 → 置いた側の勝ち。</item>
/// <item>6 連以上 → <see cref="GameRules.Overline"/> に従う。</item>
/// <item>勝ちと負けを同時に作ったら <see cref="GameRules.FiveBeatsFour"/> に従う。</item>
/// </list>
/// 4 連を経ずに 5 連へ届くのは、間を 1 つ空けた形（XX_XX・X_XXX・XXX_X）の空点を埋めたときだけ。
/// </summary>
public static class Referee
{
    private static readonly (int Dx, int Dy)[] Dirs = [(1, 0), (0, 1), (1, 1), (1, -1)];

    /// <summary>連を見る 4 方向（横・縦・右下がり・右上がり）。</summary>
    public static IReadOnlyList<(int Dx, int Dy)> Directions => Dirs;

    /// <summary>(x,y) に置かれたばかりの石について判定する。</summary>
    public static MoveOutcome Judge(Board board, GameRules rules, int x, int y)
    {
        var s = board[x, y];
        if (s == Stone.Empty) throw new InvalidOperationException($"{new Move(x, y)} に石が無い。");

        bool win = false, lose = false;
        foreach (var (dx, dy) in Dirs)
        {
            int n = 1 + board.CountDirection(x, y, dx, dy, s) + board.CountDirection(x, y, -dx, -dy, s);
            if (n == 4) lose = true;
            else if (n == 5) win = true;
            else if (n >= 6)
            {
                if (rules.Overline == OverlineRule.Win) win = true;
                else if (rules.Overline == OverlineRule.Lose) lose = true;
            }
        }

        if (win && (!lose || rules.FiveBeatsFour)) return MoveOutcome.Win;
        if (lose) return MoveOutcome.Lose;
        return board.IsFull ? MoveOutcome.Draw : MoveOutcome.Continue;
    }

    /// <summary>空点 (x,y) に stone を置いたらどうなるかを、盤を変えずに調べる。</summary>
    public static MoveOutcome Preview(Board board, GameRules rules, int x, int y, Stone stone)
    {
        board.Place(x, y, stone);
        try
        {
            return Judge(board, rules, x, y);
        }
        finally
        {
            board.Remove(x, y);
        }
    }
}
