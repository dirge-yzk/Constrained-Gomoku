using System.Numerics;

namespace ConstrainedGomoku.AI;

/// <summary>
/// 5 マス窓の形の点数。このルールでは「連を伸ばす」ほど危ない（3 連の両端は自分にとって毒）ので、
/// 普通の五目並べの評価は使えない。点を付けるのは「1 マス埋めると、内側に空点が 1 つある四
/// （XX_XX・X_XXX・XXX_X ＝ 勝ちの空点を持つ形）になれる」かどうか。
/// </summary>
internal static class Patterns
{
    /// <summary>空点 1 つで勝てる形（窓の中に 4 石、空点が内側）。</summary>
    public const int ThreatMoveBonus = 400;

    private static readonly int[] Table = BuildTable();

    /// <summary>自分の石だけの窓（相手の石が無い窓）の点。mask の bit k = 窓の k 番目に自石。</summary>
    public static int Score(int mask) => Table[mask];

    /// <summary>窓の 4 石が「内側に空点 1 つ」の形か（埋めれば五）。端が空いた 4 連は既に負けの形。</summary>
    public static bool IsSplitFour(int mask)
    {
        if (BitOperations.PopCount((uint)mask) != 4) return false;
        int gap = BitOperations.TrailingZeroCount(~mask & 31);
        return gap is >= 1 and <= 3;
    }

    private static int[] BuildTable()
    {
        var t = new int[32];
        // 3 石 → 何通りの埋め方で「内側空点の四」になれるか
        for (int m = 0; m < 32; m++)
        {
            if (BitOperations.PopCount((uint)m) == 3) t[m] = 8 + 30 * GoodCompletions(m);
        }
        for (int m = 0; m < 32; m++)
        {
            switch (BitOperations.PopCount((uint)m))
            {
                case 1: t[m] = 1; break;
                case 2:
                    {
                        int v = 2;
                        for (int i = 0; i < 5; i++)
                            if ((m >> i & 1) == 0 && GoodCompletions(m | 1 << i) > 0) v += 2;
                        t[m] = v;
                        break;
                    }
                // 4 石の窓：葉では生きた脅威は残らない（探索側が処理する）ので、ここに来るのは
                // 空点が毒になって死んだ形。少しだけ点を付ける。
                case 4: t[m] = IsSplitFour(m) ? 15 : 0; break;
            }
        }
        return t;
    }

    private static int GoodCompletions(int m)
    {
        int g = 0;
        for (int i = 0; i < 5; i++)
            if ((m >> i & 1) == 0 && IsSplitFour(m | 1 << i)) g++;
        return g;
    }

    /// <summary>盤全体の静的評価（me から見た点）。</summary>
    public static int Evaluate(Board b, Stone me)
    {
        int mine = 0, theirs = 0, n = b.Size;
        foreach (var (dx, dy) in Referee.Directions)
        {
            for (int y = 0; y < n; y++)
            {
                int ey = y + 4 * dy;
                if ((uint)ey >= (uint)n) continue;
                for (int x = 0; x < n - 4 * dx; x++)
                {
                    int mm = 0, om = 0;
                    for (int k = 0; k < 5; k++)
                    {
                        var s = b[x + k * dx, y + k * dy];
                        if (s == me) mm |= 1 << k;
                        else if (s != Stone.Empty) om |= 1 << k;
                    }
                    if (om == 0) mine += Table[mm];
                    else if (mm == 0) theirs += Table[om];
                }
            }
        }
        return mine - theirs;
    }

    /// <summary>
    /// 空点 (x,y) に me を置く手の点（並べ替え・簡易 CPU 用）。攻め＝自分の窓の伸び、守り＝相手の窓を潰す分。
    /// 置けば負け／勝ちかは呼ぶ側が Referee で別に調べる。
    /// </summary>
    public static int MoveScore(Board b, int x, int y, Stone me)
    {
        int attack = 0, defense = 0, n = b.Size;
        bool threat = false;
        foreach (var (dx, dy) in Referee.Directions)
        {
            for (int off = 0; off < 5; off++)
            {
                int sx = x - off * dx, sy = y - off * dy;
                int ex = sx + 4 * dx, ey = sy + 4 * dy;
                if ((uint)sx >= (uint)n || (uint)sy >= (uint)n || (uint)ex >= (uint)n || (uint)ey >= (uint)n) continue;
                int mm = 0, om = 0;
                for (int k = 0; k < 5; k++)
                {
                    var s = b[sx + k * dx, sy + k * dy];
                    if (s == me) mm |= 1 << k;
                    else if (s != Stone.Empty) om |= 1 << k;
                }
                int bit = 1 << off;
                if (om == 0)
                {
                    attack += Table[mm | bit] - Table[mm];
                    if (IsSplitFour(mm | bit)) threat = true;
                }
                if (mm == 0) defense += Table[om];
            }
        }
        return attack + defense + (threat ? ThreatMoveBonus : 0);
    }

    /// <summary>(x,y) に att を置くと「内側空点の四」の窓ができるか（脅威になり得るか）の速い下見。</summary>
    public static bool CouldMakeThreat(Board b, int x, int y, Stone att)
    {
        int n = b.Size;
        foreach (var (dx, dy) in Referee.Directions)
        {
            for (int off = 0; off < 5; off++)
            {
                int sx = x - off * dx, sy = y - off * dy;
                int ex = sx + 4 * dx, ey = sy + 4 * dy;
                if ((uint)sx >= (uint)n || (uint)sy >= (uint)n || (uint)ex >= (uint)n || (uint)ey >= (uint)n) continue;
                int mm = 0;
                bool blocked = false;
                for (int k = 0; k < 5; k++)
                {
                    var s = b[sx + k * dx, sy + k * dy];
                    if (s == att) mm |= 1 << k;
                    else if (s != Stone.Empty) { blocked = true; break; }
                }
                if (!blocked && IsSplitFour(mm | 1 << off)) return true;
            }
        }
        return false;
    }
}
