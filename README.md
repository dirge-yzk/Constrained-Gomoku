# Constrained Gomoku（四で負けの五目並べ）

五目並べに「**ちょうど 4 つ並べたら負け**」を足した変種。
4 連を経て 5 連にはできないので、五を作れるのは **間を 1 つ空けた形の空点を埋めたときだけ**。

| 形 | 埋める点 | 結果 |
|---|---|---|
| `XX_XX`（2-2） | 真ん中 | 五で勝ち |
| `X_XXX` / `XXX_X`（1-3 / 3-1） | 空点 | 五で勝ち |
| `XXX_` / `XX_X` など | 空点 | ちょうど四で **負け** |

## ルールの細目

- 4 連は向き・盤端・相手の石で塞がれているかに関係なく負け。数えるのは置いた側の石だけ。
- 負けになる手も合法手（指せば即負け）。
- 盤が埋まったら引き分け。
- 解釈が分かれる点は `GameRules` で切り替えられる：

| 設定 | 既定 | 意味 |
|---|---|---|
| `BoardSize` | 15 | 盤の一辺 |
| `FiveBeatsFour` | `true` | 1 手で五と四（負けの形）を同時に作ったら勝ちを優先。`false` なら負け |
| `Overline` | `Win` | 6 連以上（`XX_XXX` を埋める等）。`Win` / `Neutral`（続行）/ `Lose` |

## 構成

```
src/ConstrainedGomoku.Core     ルールと AI（UI 非依存のクラスライブラリ）
  Board / Referee / Game        盤・勝敗判定・対局進行（待った付き）
  AI/HeuristicCpu               簡易 CPU：勝つ → 塞ぐ → 自滅を避けて形の点で選ぶ（先読みなし）
  AI/SearchAi                   探索 AI：VCF（連続脅威）＋ 反復深化 αβ
src/ConstrainedGomoku.Runner   コンソール（対戦の確認用。UI ができるまでの仮）
tests/ConstrainedGomoku.Tests  xUnit
```

UI からは `Game`（`Play` / `Undo` / `Status`）と `IPlayer.ChooseMove(game)` だけを使えばよい。

### AI の考え方

普通の五目並べの評価（連を伸ばすほど良い）はこのルールでは逆効果で、3 連の両端は自分の毒になる。
そこで「1 手で内側空点の四（勝ち点）になれる窓」に点を付ける。

このルール特有の詰み筋：脅威を作ると相手はその 1 点を塞ぐしかないが、**塞ぐ点が相手にとって
ちょうど四になるなら塞げない**。`SearchAi` の VCF 探索はこれを読む。

## 使い方

```powershell
dotnet test
dotnet run -c Release --project src/ConstrainedGomoku.Runner -- arena --games 20 --time 300
dotnet run -c Release --project src/ConstrainedGomoku.Runner -- play --time 1000
```

`play` は `H8` のように入力（`undo` で 2 手戻す、`quit` で終了）。
ルールの切り替えは `--overline win|neutral|lose`、`--four-first`（五と四の同時は負け）。
