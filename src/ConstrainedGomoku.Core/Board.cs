using System.Text;

namespace ConstrainedGomoku;

/// <summary>盤面。合法性の確認（手番・終局）は Game が受け持ち、ここは石の出し入れだけをする。</summary>
public sealed class Board
{
    private readonly Stone[] _cells;

    public Board(int size)
    {
        if (size < 5 || size > 26) throw new ArgumentOutOfRangeException(nameof(size), size, "盤の一辺は 5〜26。");
        Size = size;
        _cells = new Stone[size * size];
    }

    private Board(Board other)
    {
        Size = other.Size;
        _cells = (Stone[])other._cells.Clone();
        StoneCount = other.StoneCount;
    }

    public int Size { get; }
    public int StoneCount { get; private set; }
    public int CellCount => _cells.Length;
    public bool IsFull => StoneCount == _cells.Length;

    public Stone this[int x, int y] => _cells[y * Size + x];
    public Stone this[Move m] => _cells[m.Y * Size + m.X];
    public Stone At(int index) => _cells[index];

    public bool InBounds(int x, int y) => (uint)x < (uint)Size && (uint)y < (uint)Size;

    /// <summary>(x,y) の周囲 8 マスに石（色は問わない）があるか。</summary>
    public bool HasNeighbor(int x, int y)
    {
        for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
                if ((dx | dy) != 0 && InBounds(x + dx, y + dy) && this[x + dx, y + dy] != Stone.Empty) return true;
        return false;
    }

    public void Place(int x, int y, Stone stone)
    {
        if (stone == Stone.Empty) throw new ArgumentException("空石は置けない。", nameof(stone));
        if (!InBounds(x, y)) throw new ArgumentOutOfRangeException(nameof(x), $"盤外: ({x},{y})");
        int i = y * Size + x;
        if (_cells[i] != Stone.Empty) throw new InvalidOperationException($"既に石がある: {new Move(x, y)}");
        _cells[i] = stone;
        StoneCount++;
    }

    public void Remove(int x, int y)
    {
        int i = y * Size + x;
        if (_cells[i] == Stone.Empty) throw new InvalidOperationException($"石が無い: {new Move(x, y)}");
        _cells[i] = Stone.Empty;
        StoneCount--;
    }

    /// <summary>(x,y) の隣から (dx,dy) 方向へ、stone が何個続くか（(x,y) 自身は数えない）。</summary>
    public int CountDirection(int x, int y, int dx, int dy, Stone stone)
    {
        int n = 0;
        x += dx;
        y += dy;
        while ((uint)x < (uint)Size && (uint)y < (uint)Size && _cells[y * Size + x] == stone)
        {
            n++;
            x += dx;
            y += dy;
        }
        return n;
    }

    public Board Clone() => new(this);

    /// <summary>
    /// 文字列から盤を作る（テスト・問題用）。'X'/'B' = 黒、'O'/'W' = 白、'.'/'+'/'_' = 空。空白は無視。
    /// 行は上から y = 0,1,… 。size を省くと行数を一辺とし、指定すると左上に詰めて置く。
    /// </summary>
    public static Board Parse(string text, int size = -1)
    {
        var rows = text.Replace("\r", "").Split('\n')
            .Select(r => new string(r.Where(c => !char.IsWhiteSpace(c)).ToArray()))
            .Where(r => r.Length > 0)
            .ToList();
        if (size < 0) size = rows.Count;
        var b = new Board(size);
        if (rows.Count > size) throw new ArgumentException("行が盤より多い。", nameof(text));
        for (int y = 0; y < rows.Count; y++)
        {
            if (rows[y].Length > size) throw new ArgumentException($"{y} 行目が盤より長い。", nameof(text));
            for (int x = 0; x < rows[y].Length; x++)
            {
                switch (char.ToUpperInvariant(rows[y][x]))
                {
                    case 'X': case 'B': b.Place(x, y, Stone.Black); break;
                    case 'O': case 'W': b.Place(x, y, Stone.White); break;
                    case '.': case '+': case '_': break;
                    default: throw new ArgumentException($"読めない文字 '{rows[y][x]}'", nameof(text));
                }
            }
        }
        return b;
    }

    /// <summary>表示用の文字列（X = 黒、O = 白、直前の手は小文字）。UI が無い間の確認用。</summary>
    public string Render(Move? last = null)
    {
        var sb = new StringBuilder();
        sb.Append("    ");
        for (int x = 0; x < Size; x++) sb.Append((char)('A' + x)).Append(' ');
        sb.AppendLine();
        for (int y = 0; y < Size; y++)
        {
            sb.Append((y + 1).ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(3)).Append(' ');
            for (int x = 0; x < Size; x++)
            {
                bool isLast = last is { } m && m.X == x && m.Y == y;
                char c = this[x, y] switch
                {
                    Stone.Black => isLast ? 'x' : 'X',
                    Stone.White => isLast ? 'o' : 'O',
                    _ => '.',
                };
                sb.Append(c).Append(' ');
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    public override string ToString() => Render();
}
