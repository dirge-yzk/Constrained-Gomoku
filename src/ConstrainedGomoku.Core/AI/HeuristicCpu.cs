namespace ConstrainedGomoku.AI;

/// <summary>
/// 簡易 CPU（先読みなし、1 手の形の点で選ぶ）。
/// 順に：勝てるなら勝つ → 相手の勝ち点を塞ぐ → 自滅（ちょうど四）を避けつつ点の高い手。
/// Noise で手のばらつき、MissBlockRate で「塞ぎ忘れ」を入れて弱くできる。
/// </summary>
public sealed class HeuristicCpu : IPlayer
{
    private readonly Random _rng;

    public HeuristicCpu(int? seed = null, int noise = 8, double missBlockRate = 0.0)
    {
        _rng = seed is { } s ? new Random(s) : new Random();
        Noise = noise;
        MissBlockRate = missBlockRate;
    }

    public string Name => "HeuristicCpu";

    /// <summary>各手の点に足す乱数の幅（0 なら決定的）。</summary>
    public int Noise { get; }

    /// <summary>相手の勝ち点を見落とす確率（弱いレベル用）。</summary>
    public double MissBlockRate { get; }

    public Move ChooseMove(Game game)
    {
        if (game.Status != GameStatus.Ongoing) throw new InvalidOperationException("対局は終わっている。");
        var st = new SearchState(game.Board, game.Rules, game.ToMove);
        var me = st.ToMove;
        var opp = me.Opponent();
        var cands = new List<int>();
        st.Candidates(cands);

        var outcome = new Dictionary<int, MoveOutcome>(cands.Count);
        foreach (var c in cands) outcome[c] = st.Preview(c, me);

        foreach (var c in cands)
            if (outcome[c] == MoveOutcome.Win) return st.ToMoveStruct(c);

        if (_rng.NextDouble() >= MissBlockRate)
        {
            foreach (var c in cands)
                if (outcome[c] != MoveOutcome.Lose && st.Preview(c, opp) == MoveOutcome.Win)
                    return st.ToMoveStruct(c);
        }

        int best = -1;
        int bestScore = int.MinValue;
        foreach (var c in cands)
        {
            if (outcome[c] == MoveOutcome.Lose) continue;
            int score = st.MoveScore(c, me) + (Noise > 0 ? _rng.Next(Noise + 1) : 0);
            if (score > bestScore)
            {
                bestScore = score;
                best = c;
            }
        }
        // 全部が自滅手なら負けは避けられない
        if (best < 0) best = cands[0];
        return st.ToMoveStruct(best);
    }
}
