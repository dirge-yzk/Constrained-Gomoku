using System.Collections.Concurrent;
using System.Numerics;

namespace ConstrainedGomoku.AI;

/// <summary>
/// 5 マス窓の形の点数。窓の点はこの重みの一次式なので、棋譜から重みを合わせられる（Texel tuning）。
/// 「良い埋め」＝自滅点でない空点で、埋めると間の空いた四（勝ち点を作る形）になる点。
/// </summary>
public sealed record EvalWeights
{
    public const int Count = 8;

    /// <summary>石 1 つ。</summary>
    public int One { get; init; } = 1;
    /// <summary>石 2 つの基本点。</summary>
    public int TwoBase { get; init; } = 2;
    /// <summary>石 2 つで、埋めると良い 3 になる点 1 つあたり。</summary>
    public int TwoPerGood { get; init; } = 3;
    /// <summary>石 3 つで良い埋めが無い（死んだ 3）。</summary>
    public int ThreeDead { get; init; } = 3;
    /// <summary>石 3 つで良い埋めがある：基本点。</summary>
    public int ThreeBase { get; init; } = 10;
    /// <summary>石 3 つ：良い埋め 1 つあたり。</summary>
    public int ThreePerGood { get; init; } = 30;
    /// <summary>間の空いた四で、空点が勝ち点（脅威）。</summary>
    public int FourThreat { get; init; } = 300;
    /// <summary>間の空いた四で、空点が勝ち点でない（自分が先に置けない等）。</summary>
    public int FourOther { get; init; } = 6;

    /// <summary>これまで手で決めていた値。</summary>
    public static readonly EvalWeights Legacy = new();
    /// <summary>既定。</summary>
    public static EvalWeights Default { get; } = Legacy;
    /// <summary>
    /// ab:50 の自己対戦 3000 局から Texel tuning で合わせた値（陣地の重みは 49）。
    /// 予測の損失は 0.6587 → 0.6528 と下がったが、ab:300 の対局では 200 局で 50.0% と差が出なかったので既定にはしていない。
    /// </summary>
    public static EvalWeights Tuned { get; } = new()
    {
        One = 3, TwoBase = 5, TwoPerGood = 1, ThreeDead = 11,
        ThreeBase = 60, ThreePerGood = -10, FourThreat = 274, FourOther = 5,
    };

    public int[] ToArray() => [One, TwoBase, TwoPerGood, ThreeDead, ThreeBase, ThreePerGood, FourThreat, FourOther];

    public static EvalWeights FromArray(IReadOnlyList<int> a) => new()
    {
        One = a[0], TwoBase = a[1], TwoPerGood = a[2], ThreeDead = a[3],
        ThreeBase = a[4], ThreePerGood = a[5], FourThreat = a[6], FourOther = a[7],
    };

    /// <summary>窓 1 つの特徴量を f に sign 倍で足す（点数 = 重み・特徴量）。</summary>
    public static void AddFeatures(int own, int dead, int win, double[] f, double sign)
    {
        switch (BitOperations.PopCount((uint)own))
        {
            case 1: f[0] += sign; break;
            case 2:
                f[1] += sign;
                for (int i = 0; i < 5; i++)
                    if ((own >> i & 1) == 0 && (dead >> i & 1) == 0 && Good3(own | 1 << i, dead) > 0) f[2] += sign;
                break;
            case 3:
                {
                    int g = Good3(own, dead);
                    if (g == 0) f[3] += sign;
                    else { f[4] += sign; f[5] += sign * g; }
                    break;
                }
            case 4:
                if (!Patterns.IsSplitFour(own)) break;
                if ((win & ~own & 31) != 0) f[6] += sign; else f[7] += sign;
                break;
        }
    }

    public int Score(int own, int dead, int win)
    {
        var f = new double[Count];
        AddFeatures(own, dead, win, f, 1);
        var w = ToArray();
        double s = 0;
        for (int i = 0; i < Count; i++) s += w[i] * f[i];
        return (int)s;
    }

    internal static int Good3(int own, int dead)
    {
        int g = 0;
        for (int i = 0; i < 5; i++)
            if ((own >> i & 1) == 0 && (dead >> i & 1) == 0 && Patterns.IsSplitFour(own | 1 << i)) g++;
        return g;
    }

    private static readonly ConcurrentDictionary<EvalWeights, (int[] Window, int[] Base)> Tables = new();

    /// <summary>(own, dead, win) → 点 の表と、own → 点（自滅点・勝ち点を見ない）の表。</summary>
    internal (int[] Window, int[] Base) GetTables() => Tables.GetOrAdd(this, w =>
    {
        var t = new int[1 << 15];
        for (int own = 0; own < 32; own++)
            for (int dead = 0; dead < 32; dead++)
            {
                if ((dead & own) != 0) continue;
                for (int win = 0; win < 32; win++)
                {
                    if ((win & (own | dead)) != 0) continue;
                    t[own << 10 | dead << 5 | win] = w.Score(own, dead, win);
                }
            }
        var b = new int[32];
        for (int m = 0; m < 32; m++) b[m] = w.Score(m, 0, 0);
        return (t, b);
    });
}
