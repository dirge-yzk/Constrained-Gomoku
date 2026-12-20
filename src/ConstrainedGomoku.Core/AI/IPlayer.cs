namespace ConstrainedGomoku.AI;

/// <summary>手を選ぶ者（CPU・AI・将来の人間入力）。game は読むだけで変えない。</summary>
public interface IPlayer
{
    string Name { get; }

    /// <summary>game.ToMove の手を選ぶ。対局中のときだけ呼ぶ。</summary>
    Move ChooseMove(Game game);
}
