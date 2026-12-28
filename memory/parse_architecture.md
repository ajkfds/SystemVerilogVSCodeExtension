# Parse の構造 (parse_architecture)

このドキュメントは **RTL Hierarchy の parse がどこで決まり、どこで走り、
どうやって階層を辿るか**をまとめたもの。実装の経緯は `memory/state.md` と
`memory/history/` にあり、ここは**現在の構造**を説明する。

---

## 0. 三つの原則 (確定・最優先)

このプロジェクトの parse は、以下の 3 つを**破らない**ように設計されている。
個別の実装判断より優先する。

### 原則 1 — クライアントは UI のイベントトリガに徹する

`RtlEditorVscodeExtension/hierarchy.js` は **「ユーザーがどのノードを触ったか」を
サーバに伝えるだけ**で、parse に関する判断・状態を一切持たない。

- 持ってよいもの: 選択中のノード、展開済みノード (`expandedKeys`)、
  caret 位置 (`caretByKey`)、ノードの同一性 (`nodeKey`)
- **持ってはいけないもの**: 「parse 済み」フラグ、実行中 map、
  ファイル単位の直列化、文書 version の比較、再 parse の抑止判定

理由: **parse すべきかはデータ層の問い**であり、parse cache
(`ParsedDocument.KeyGenerator`)・プロジェクトの依存世代
(`TextChangeGeneration`)・文書 version はすべてサーバ側にある。
クライアントはそれらを見られないので、判断を複製すると必ず食い違う
（実際に食い違った: `memory/history/` の再 parse 関連の記録を参照）。

固定しているテスト:
`WebviewScriptTests.HierarchyClient_SendsTheClickAndKeepsNoParseState`
（`reparsedKeys` / `_reparseInFlight` / `_reparseChain` / `_documentVersion` が
**存在しないこと**を `DoesNotContain` で固定している）。

### 原則 2 — サーバは非同期に動作し、LSP 応答をロックしない

`initialize` / `shutdown` 以外の**リクエストは並行実行**される
(`LspServerHost`)。重い処理は**応答を返してから**走らせる。

- `rtl/reparse` は**即答**する。階層の parse は背景で走り、
  結果は `rtl/hierarchyInvalidated` の push で届く
- `rtl/hierarchy`（列挙）は**parse しない**。既に持っている結果だけを返し、
  足りない分は背景で parse して push する
- 通知（`didChange` など）は**順序が意味を持つ**のでインライン処理のまま

理由: 以前はハンドラを読み取りループ内で同期実行していたため、
**1 つの parse が終わるまで他のコマンドを受け付けなかった**。

### 原則 3 — parse 探索の投入はすべてサーバ側で制御する

**どのノードを、どの順序で、何回 parse するか**はサーバだけが決める。

- クライアントは座標（`uri` / `instancePathSegments` / `parentUri`）を送るだけ
- 重複の排除・キャッシュ・依存の無効化・打ち切りはすべてサーバ側
- クライアントは「もう parse したから送らない」という制御をしない
  （**送ってよい**。サーバが安く落とす）

---

## 1. 全体の流れ

```
[クライアント]                      [サーバ]                        [データ層]
     │                                  │                               │
  クリック ─────────────────────────►  rtl/reparse                      │
     │                                  │  ・即答（parse は背景）        │
     │                                  ├─ ReparseLevelInBackgroundFor ──► 対象レベルを parse
     │                                  ├─ StartHierarchyWalk ──────────► 下層を背景 walk
     │                                  │                               │
     │  ◄──── rtl/hierarchyInvalidated ─┤  (レベルが landed するたび)    │
     │                                  │                               │
  再取得 ─────────────────────────►  rtl/hierarchy                     │
     │  ◄──── ノード一覧 ───────────────┤  ・parse しない               │
     │                                  ├─ ScheduleLevelParse ─────────► 足りない分を背景 parse
```

**ポイント**: クライアントは「クリック → 再取得」を繰り返すだけで、
parse が何回走るかを知らないし、知る必要もない。

---

## 2. 二つの `ReparseRequested` (名前空間で区別する)

**同名だが無関係なフラグが 2 つある。** 混同すると設計を読み違える。

| | `VerilogItem.ReparseRequested` | `ParsedDocument.ReparseRequested` |
|---|---|---|
| 意味 | **このノードの parse 結果は古い可能性がある** | **この parse 結果には未解決参照が含まれる** |
| 既定 | `true`（未 parse のノードは古い） | `true` |
| 単位 | **アイテム**（＝階層のノード） | **parse 結果**（1 ファイル / 1 インスタンス） |
| 用途 | 階層 walk が「このノードを parse するか」を判断 | `ReparseUnresolved` が「再 parse するか」を判断 |
| 消去 | parse 成功時 (`ClearReparseRequest`) | 新しい parse 結果で置き換わる（明示的クリアは無い） |

### 2.1 `VerilogItem.ReparseRequested` — アイテムの鮮度

設定される場所:

| 契機 | 場所 | 範囲 |
|---|---|---|
| 編集 (`didChange`) | `InMemoryFile.SetText` → `RequestReparseForItems()` | **ファイル自身＋全子孫** |
| 編集で tree shape が変化 | `LspHandler.RefreshInstanceLevels` | 同上＋**他ファイルの該当インスタンス** |
| クリック | `MaterializeHierarchyLevel` | **そのノード 1 つ** |
| 編集されたファイルを宣言元とするインスタンス | `ReparseInstancesFromFile` | 他ファイルのノード（その場で parse） |

**「全子孫」の意味**: `VerilogItem.Items` を再帰的に辿った下位ノード。
インスタンスノードは**自分専用の parameter override 適用済み parse** を
キャッシュしているので、ファイルのテキストが変われば**すべてが別の設計**に
なり得る。だから部分木ごとマークする。

**「他ファイル」の意味**: 編集されたファイルを
`InstancedBuildingBlock.File`（**宣言元**）とするインスタンスを持つ、
**別のファイル**。`SourceItem`（インスタンスが書かれたファイル）ではない
—— それで判定すると何も更新されない（実測記録あり）。

消費 (`ParseInstanceItem`):

```csharp
if (!instance.ReparseRequested && IsInstanceParseCurrent(instance, source)) return;
```

**`return` は parse を飛ばすだけ**で、呼び出し側は**子へ進む**。
「parse しない」と「下を探索しない」は別の答え。

### 2.2 `ParsedDocument.ReparseRequested` — parse 結果の未解決性

設定される場所:

| 場所 | 意味 |
|---|---|
| `Root.cs` (ParseMode 分岐) | `LoadParse`（index parse）→ `true` / それ以外 → `false` |
| `ModuleInstantiation.cs` | モジュール未解決 |
| `Primary.cs` | 前方参照（定数関数など） |
| `UdpInstantiation.cs` | UDP 未解決 |
| `InterfaceInstance.cs` | interface 未解決 |
| `CommentAnnotationItem.cs` | アノテーションのターゲット未解決 |

`UnfoundModules` は**後の parse 結果でしか置き換わらない**（クリアされない）。
だから「一度 unfound を記録したファイル」は、新しい parse をしない限り
unfound を報告し続ける。

---

### 2.3 "Parse All Items" の契約（2026-XX 修正）

**症状**: メニューの Parse All Items を選んでも **Parse Log に何も出ない**。

**原因**: `ParseInstanceItem` の先頭で

```csharp
if (!instance.ReparseRequested && IsInstanceParseCurrent(instance, source)) return;
```

が **stamp が current な全ノードで return** していた。このチェックは
「前回 parse からテキストが動いていない」という **stamp の判定**そのもので、
**この行が信じないもの**。よって **parse が 1 回も走らず、ログも出ず、
「成功」と報告していた**（何もしないのに）。

**現在の契約**:

| | stamp（アイテムの鮮度） | 内容キャッシュ | ログ |
|---|---|---|---|
| 通常の walk / SimSetup | **信じる**（skip する） | **使う** | ヒット時は出ない |
| **Parse All Items** | **信じない**（必ず parse 経路へ） | **1 パス 1 キーだけ迂回** | **出る** |

**「1 パス 1 キー」の意味**: fan-out（1 モジュールを 20 箇所から instance）は
**同じ `KeyGenerator`** を持つので、`TryAdd` で**最初の 1 個だけ parse** し、
同じパスの残りは**その新しい結果を再利用**する。パスを抜けると集合は捨てるので、
**次の実行では再び parse** する。

**なぜ `AsyncLocal` ではないか**: ファイル walk は `Parallel.For` で並列に走り、
walk スレッドで設定した `AsyncLocal` は**ワーカーのプールスレッドに流れない**。
必要な場所で黙って null になる。全体設計パスは**同時に 1 つ**しか走らないので、
明示的な begin/end を持つ通常のフィールドで正しい。

---

## 3. 階層 walk の構造

### 3.0 2 つの入口: 選択ノード用と全体用

**メニュー行は「選択ノード」の walk を使う。** 全体 walk はホストが明示的に
呼ぶ API（および全設計が要る行）だけのもの。

| 入口 | 範囲 | いつ使う |
|---|---|---|
| `WalkHierarchyAt(file, instancePath, ...)` | **選択ノード 1 つとその下だけ** | Parse All Items / Simulation Setup / ホストの解析要求（`Uri` あり） |
| `WalkAllHierarchiesToLeaves(projects, first, ...)` | 全 project の全ファイル | ホストが「全設計」を明示した時（`HierarchyAnalysisRequest.Uri` が null） |

**全体 walk が選択に対して間違っている理由**: walk は**全ファイルを起点**に
するので、選択と無関係なファイル・未解決参照まで parse する。実測で 20 階層
2 分岐の設計が Simulation Setup で 30 秒を超えた。

**選択 walk が自分でやらなければならないこと**（全体 walk は副作用で
やっていた。詳細は `state.md` の「メニュー行の parse は選択ノードが範囲」）:

1. `EnsureProjectIndexed`（後から現れた依存を名前解決できるようにする）
2. 到達したファイルの **plain parse**（instance parse とは別の結果）
3. そのファイル**自身の第 1 レベル**（collector はファイルノードの子を引く）
4. `ReparseUnresolved` を**到達したファイル集合だけ**に

**解決できなければ -1 と理由を返し、全体解析へは落ちない。** メニュー行は
1 ノードについて聞かれており、全体を parse して答えるのは**別の質問への答え**。
理由は parse log と `window/showMessage` の両方に出る（ログだけでは無反応に見える）。

### 3.0.1 完了済み部分木の再利用

`_completedWalkContent`（キー = `ParsedDocument.KeyGenerator` =
`WalkNodeIdentity`）が、**前の walk が葉まで降りた内容**を覚える。

| | 記録する | 記録しない |
|---|---|---|
| 条件 | 降下が**完走**した | **循環**（パス上の再訪）/ **深さ上限** / キャンセル |

**不完全な結果を「完了」として記録してはいけない**（短い答えを完成として出す）。

**無効化は 2 段**:
- `InvalidateCompletedWalks()` … 編集・ファイル増減（`InvalidateInstanceTrees` から）
- **世代キー**（`CurrentTextGeneration`）… 記録時と違えば丸ごと捨てる

片方だけでは不十分。無効化の呼び出し口は複数あり、1 つ取りこぼすと
**変更した部分木を「もう降りた」と信じて飛ばす**（stale な木が残る）。

**`WalkBelow` / `WalkBelowCore` は bool を返す**（降下が完走したか）。
`false` は再利用不可の合図で、呼び出し側が積み上げる。

### 3.1 下方向（探索）

```
WalkFileToLeaves(file)
 └─ EnsureBuiltForResolve()          … index parse なら本体まで parse
 └─ 子ごとに WalkBelow(child)
      └─ WaitForForegroundHierarchy  … 列挙要求が来ていれば譲る
      └─ GetTreeNodeChildren         … ここでインスタンスが parse される
      └─ 孫へ再帰
```

- **ファイル単位のスキップはしない**（以前あった `IsInstanceTreeCurrent` の
  ファイルガードは撤去。粒度が誤りで、下方探索ごと止めていた）
- 判断は**アイテム単位**。`return` しても子へ進む
- **循環ガード**: パス上の `InstanceKey` を `HashSet` で持ち、同一パスでの
  再訪を切る。深さ上限 `MaxWalkDepth = 512`（パラメータ再帰対策）

### 3.2 上方向（未解決の解消）

```
WalkAllHierarchiesToLeaves
 └─ 全ファイルを WalkFileToLeaves
 └─ ReparseUnresolved
      for (pass = 0; pass < MaxUnresolvedPasses; pass++)   // 4
          unfound を持つファイルを「深い順」に Rebuild
          if (候補が無い) return;                           // 解決済み
          if (unfound 総数が減らなかった) return;            // 進展なし = 打ち切り
```

**実測（重要）**: 依存チェーンは**上方向 0 パス**で解決する。下方向の walk が
既に解決しているため — 入れ子のインスタンスは**親の parse 結果から** parse
されるので、深い方から順に自然と解決する。上方向に仕事があるのは
**名前がそもそも解決できない**場合だけ。

**深い順に並べる理由**: ファイルの依存先は必ず**浅い**（インスタンスは
ファイル → 宣言ファイルへの向き）。深い順に処理すれば、依存先は既に
再 parse 済み・登録済みになる。`ComputeDependencyDepths` がインスタンス
グラフから深さを求め、**循環は 0 を返して再帰を止める**（fixpoint で収束する
ので近似で足りる）。

**打ち切りは「進展が無い」で判定する**: 以前は「unfound が 0 になったら終了」
だけだったので、**存在しないモジュール**を参照するファイルは永久に unfound を
報告し、**上限 4 パスまで同じテキストを parse し続けた**（実測: 1 モジュール
欠落 = 4 パス）。unfound の**総数が減らなければ**打ち切る。

---

## 4. parse を安くする 3 つの仕組み

| 仕組み | キー | 何を防ぐか |
|---|---|---|
| **内容キャッシュ** | `ParsedDocument.KeyGenerator` = `project/path:module:PARAM=value,...` | 同じ内容の二重 parse（diamond / fan-out は 1 回） |
| **アイテムの current 判定** | `instanceParseVersion`（version + generation の弱参照テーブル） | 変化していないノードの再 parse |
| **プロジェクト世代** | `TextChangeGeneration` | 依存の出入りで古くなった結果の再利用 |

`IsInstanceParseCurrent` は **2 スタンプ**を見る:
- `Version` … 宣言ファイル自身のテキスト（`didChange` の version）
- `Generation` … プロジェクト全体の変更（**依存**の変化を捉える）

---

## 5. 「クリックは必ず parse する」

`HandleReparse` は `force` の有無で分岐せず、**常に**
`ForceRebuildAsInstance` / `Rebuild` を呼ぶ（＝ selection stamp をバイパス）。

理由: stamp は「テキストが同じ」と「世代が同じ」しか見ない。それ以外の理由で
結果が古い場合に**クリックしても直せない**。ユーザーから見ると
「クリックしたのに何も起きない」であり、壊れた木と区別がつかない。

コストは**内容キャッシュが吸収する** — 「常に parse」は「常に高コスト」ではない。

---

## 6. 既知の制約

| # | 制約 | 内容 |
|---|---|---|
| C1 | `_hierarchyUpdateSemaphore` | 列挙が**プロセス全体**で 1 本のロックを取る。**parse は外に出した**が、ツリー更新はまだ直列 |
| C2 | `_buildLock` との順序 | 列挙は semaphore → `_buildLock`、parser は `_buildLock` → semaphore。**ABBA になるため `FindInstanceItem` は no-lock 経路を使う**（修正済み・構造テストで固定） |
| C3 | `RegisterNameSpace` | `ReaderWriterLockSlim`。並列 parse の実効並度はここで頭打ち |
| C4 | `_buildingFile` | 他ファイル build 中の名前解決は部分結果を返す。並列下では偽の未解決として上方向へ流れる |
| C5 | サイクル | `a→b→a` にはトポロジカル順が無い。パスベース循環ガードで停止 |

---

## 7. 改善案（未実装・検討中）

現行の上方向フェーズは**順序を制御していない**ため、最悪 4 パス必要になる。
以下の方式で**上界を 2N に下げられる**見込み（N = unfound を持つファイル数）。

### 7.1 下方向: 並列 queue + デデュップ

```
completeIds = ConcurrentDictionary<Key, bool>   // スレッドフリーな「投入済み」

Enqueue(task) {
    if (completeIds.TryAdd(task.Key, true)) workQueue.Enqueue(task);
}
```

- **キーは `KeyGenerator`**（`file.Id` ではない）。override 違いが潰れるため
- 既に投入済みなら**再投入しない**（diamond / fan-out が 1 回で済む）
- 既存の 3 箇所（内容キャッシュ・循環ガード・`IsInstanceParseCurrent`）と
  **同じ同一性**を共有する

### 7.2 上方向: 逐次 + LIFO（深い順）

```
reparseTargets = ConcurrentStack<Key>   // 下方向で push（親→子の順に積む）
while (reparseTargets.Count > 0) {
    key = reparseTargets.TryPop();      // 子（深い方）から先に出る
    parse(key);                         // 並列化しない
}
```

- **LIFO が逆トポロジカル順に近づく**（親は子より先に push されるため）
- 逐次にすることで、下方向の並列と**同じファイルを同時に parse しない**
- 上方向のトリガは **`ReparseRequested` のみ**。
  `ErrorCount != 0` を使うと**静的な未解決で永久カスケード**する（実測記録あり）

### 7.3 残る例外（1 パスで終わらない場合）

- **`generate if` で新ノードが出現**: 下方向フェーズの完了条件を
  「queue が空」にすれば同一フェーズ内で処理される
- **サイクル**: 深さ順が定義できないため、サイクル成員のみ fixpoint に落とす

### 7.4 着手順と状態

リスクの低い順に:

| 段階 | 状態 |
|---|---|
| 1. 上方向を深さ降順に | **実装済み**（`ComputeDependencyDepths`） |
| 2. 進展が無ければ打ち切る | **実装済み**（unfound 総数の比較） |
| 3. fan-out の降下デデュップ | **実装済み**（`descendedContent`） |
| 4. 下方向の並列化 | **実装済み**（ファイル単位・`Parallel.For`） |

段階 1〜2 の効果は実測済み: 依存チェーンは**上方向 0 パス**、
モジュール欠落は**1 パス**（以前はどちらも最大 4 パス）。

**段階 3 の設計変更（重要）**: 当初は「ノードの `InstanceKey`」でデデュップ
する予定だったが、**それは内容キーであってノードの同一性ではない**。
`leaf u_a(); leaf u_b();` は**同じ `InstanceKey`** なので、ノードをスキップすると
**`u_b` の再 parse フラグが立ったまま**残る（実測でテストが落ちた）。
正しい分割は:

- **フラグはノード単位**（スキップしない）
- **降下だけ内容単位でスキップ**（`descendedContent`）

`WalkBelowCore` は子を列挙して push した**後**に内容を claim するので、
レベルは毎回描かれ、降下だけが 1 回になる。

**段階 4 の前提として先に必要だったもの**（すべて実装済み）:
- `VerilogItemList` のロック（`Dictionary` + `List` は並列更新で壊れる）
- parse を `_hierarchyUpdateSemaphore` の外へ（中にあると全 parse が直列）
- `descendedContent` を `ConcurrentDictionary` に、カウンタを
  `Interlocked` / `Volatile` に

---

## 8. この構造を固定しているテスト

| テスト | 何を固定しているか |
|---|---|
| `WebviewScriptTests.HierarchyClient_SendsTheClickAndKeepsNoParseState` | クライアントが parse 状態を持たないこと |
| `ReparseDecisionTests` | サーバが parse 判断を持つこと・クリックは必ず parse すること |
| `ClickAlwaysParsesTests` | クリックで parse され、current なアイテムが降下を止めないこと |
| `HierarchyWalkDecisionTests` | 内容キャッシュは全パスで効く・skip しても降下すること |
| `HierarchyLockOrderTests` | semaphore と `_buildLock` の順序（ABBA の再発防止） |
| `HierarchyPushTests` | 背景 parse の結果が push でクライアントに届くこと |
| `ProgressiveWorkspacePublishTests` | 初期読み込み中に階層が段階的に出ること |
| `SimulationSetupWhileWalkingTests` | 背景 walk 中でも Simulation Setup が返ること |
| `DependencyOrderedReparseTests` | 深さ順の上方向と「進展が無ければ打ち切り」（0 パス / 1 パス） |
| `VerilogItemListConcurrencyTests` | 子リストのロック（並列 add/snapshot/remove で壊れない） |
| `FanOutDescentTests` | fan-out の降下を 1 回にしつつ、全ノードのフラグはクリアされる |
| `ParseAllItemsReparsesTests` | AllItems は**再 parse** する（cache で答えない）／ただし 1 パス 1 キー／毎回 parse |
| `DependencyOrderedReparseTests` | 深さ順の上方向と「進展が無ければ打ち切り」（0 パス / 1 パス） |
| `ParseAllItemsScopeTests` | **メニュー行は選択ノードの範囲だけ**を parse し、解決できなければ全体解析へ落ちない。完了済み部分木の再利用と、編集による無効化 |
| `ProjectOwnershipResolutionTests` | 同じ相対パスが 2 project にあっても**URI で 1 つに定まる**／root 外のファイルは orphan へ（asking project に入れない） |
| `SelfTestConfigurationTests` | `--selftest` が**通常起動と同じ `ConfigureProjectSettings`** を handler 構築前に渡す |
| `BlockCompletionIndentTests` | `begin` 等のブロック補完が**絶対字下げを持たない**（snippet クライアントが base indent を付ける） |
