namespace ConstrainedGomoku;

/// <summary>石の色。Empty は空点。</summary>
public enum Stone : byte
{
    Empty = 0,
    Black = 1,
    White = 2,
}

public static class StoneExtensions
{
    public static Stone Opponent(this Stone s) => s switch
    {
        Stone.Black => Stone.White,
        Stone.White => Stone.Black,
        _ => Stone.Empty,
    };
}

/// <summary>着手。X は列（0 起点、表記は A..）、Y は行（0 起点、表記は 1..）。</summary>
public readonly record struct Move(int X, int Y)
{
    public override string ToString() => $"{(char)('A' + X)}{Y + 1}";

    /// <summary>"H8" 形式を読む。大文字小文字は問わない。</summary>
    public static bool TryParse(string? text, int boardSize, out Move move)
    {
        move = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim().ToUpperInvariant();
        if (text.Length < 2) return false;
        int x = text[0] - 'A';
        if (!int.TryParse(text.AsSpan(1), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out int row)) return false;
        int y = row - 1;
        if ((uint)x >= (uint)boardSize || (uint)y >= (uint)boardSize) return false;
        move = new Move(x, y);
        return true;
    }
}

/// <summary>1 手を置いた直後の判定。</summary>
public enum MoveOutcome
{
    /// <summary>対局続行。</summary>
    Continue,
    /// <summary>置いた側の勝ち（五を作った）。</summary>
    Win,
    /// <summary>置いた側の負け（ちょうど四を作った等）。</summary>
    Lose,
    /// <summary>盤が埋まって引き分け。</summary>
    Draw,
}

/// <summary>6 個以上の連（長連）の扱い。</summary>
public enum OverlineRule
{
    /// <summary>長連も五と同じく勝ち。</summary>
    Win,
    /// <summary>長連は勝ちでも負けでもない（続行）。</summary>
    Neutral,
    /// <summary>長連は負け。</summary>
    Lose,
}

/// <summary>
/// 対局ルール。核のルール（ちょうど 4 連を作ったら負け／5 連で勝ち）は固定で、
/// 解釈の分かれる部分だけをここで切り替える。
/// </summary>
public sealed record GameRules
{
    public static GameRules Default { get; } = new();

    /// <summary>盤の一辺（5〜26）。</summary>
    public int BoardSize { get; init; } = 15;

    /// <summary>
    /// 1 手で「五（または勝ちになる長連）」と「負けの形（ちょうど四・負けの長連）」を同時に作ったとき、
    /// true なら勝ちを優先、false なら負けを優先。
    /// </summary>
    public bool FiveBeatsFour { get; init; } = true;

    /// <summary>6 個以上の連の扱い（例：XX_XXX の空点を埋める）。</summary>
    public OverlineRule Overline { get; init; } = OverlineRule.Win;

    /// <summary>
    /// true なら、2 手目以降は既にある石（色は問わない）の周囲 8 マスにしか置けない。
    /// 遠くの空点へ逃げられなくなり、「自滅しない置き場所が尽きる」局面が早く・局所的に来る。
    /// </summary>
    public bool AdjacentOnly { get; init; }
}

public enum GameStatus
{
    Ongoing,
    BlackWon,
    WhiteWon,
    Draw,
}
