# 仕様: language server ホスト向け 4 要求

要求元: language server の user ごとの customize を行っている側 (wrapper / 別リポジトリのホスト)。

**実装済み。`dotnet build` 0 エラー、テスト 703 件合格。**
実装の要約は `memory/state.md` の「直前: language server ホスト向け 4 要求を実装した」。

## 0. 全体の位置づけ

| # | 要求 | 主な変更先 | 依存 |
|---|---|---|---|
| 1 | パラメータ別依存の収集 | `SystemVerilogCore.Data.SimulationSetup` | なし |
| 2 | simsetup 前の再解析の改善・公開 | `SimulationSetup` + `LspHandler` + `LspServerOptions` | **1 に依存**(walk を共有) |
| 3 | プロジェクト設定の拡張口 | `InMemoryProject` + `LspServerOptions` + wrapper | なし |
| 4 | 起動時のタイムアウト対策 | `LspHandler` (準備の状態機械) | 2 の待ち合わせ API と噛み合う |

### 0.1 守る制約 (`.agents/rules.md` / `.agents/overview.md` より)

- データ保持の基盤は **SystemVerilogCore**。LSP は自前でデータを持たない。
- **wrapper はパース結果 / ツリー / バッファを保持しない**。足せるのは「振る舞い」だけ。
- ホスト差は**インターフェースではなく delegate / コールバック**で表す
  (`RootPathProvider` / `MenuContribution` / `FormFactory` と同じ形)。
- **既定値は現行挙動と同一**。空の設定で wrapper を動かしたとき、素のサーバと差が出てはいけない。
- 新しいノード型 / 新しいプロトコルを安易に増やさない。増やすのは「意味」だけ。

## 1. パラメータ別依存の収集

### 1.1 要求の読み替え

「同一モジュールの異なるパラメータごとに解析結果を参照し、各 generate 分岐の
依存ファイルを収集する。現状実装だとパラメータ違いのモジュールを取りこぼす」

→ **収集の対象はファイル (compile list) であってノードではない**。
`SimulationSetup.Files` は `IVerilogSourceFile` の重複除去リストなので、
同じファイルが 2 つのパラメータで到達しても **1 行**が正しい。
取りこぼしているのは **「そのファイルに到達するかどうか」** の判定であり、
原因は走査の**同一性判定**にある。

### 1.2 原因 (コードを読んで確定。推測ではない)

`SystemVerilogCore/Data/SimulationSetup.cs` の `SearchHier`:

```csharp
string visitedKey = projectName + ":" + file.Id + ":" + buildingBlockName;
if (traversal.Clean.Contains(visitedKey)) return;   // メモ化: 2 回目は丸ごと飛ぶ
if (traversal.Path.Contains(visitedKey)) return;    // 循環: パス上の同語も飛ぶ
```

**`visitedKey` にパラメータ override が入っていない。** ここが本命。

- `file` は `AppendModuleInstantiation` が `FindInstanceItem(...)` で得た
  **インスタンス**（override 付きの解析結果を持つ）で、パラメータ違いなら別オブジェクト。
- しかし `file.Id` は**宣言側ファイルの id** なので、`child #(.W(4)) u_a()` と
  `child #(.W(8)) u_b()` は **同じ `visitedKey`** になる。
- したがって 1 つ目の枝を `Clean` に入れた時点で、**2 つ目の枝は丸ごと skip** され、
  その枝の `generate if` だけが instantiate しているモジュールは
  compile list から**黙って落ちる**。エラーも警告も出ない。

**同じ欠陥が循環ガード側にもある。** `traversal.Path` も override を見ないので、
`a #(.N(2))` → `a #(.N(1))` のような**正当に停止する再帰**を「循環」と誤判定して切る。

階層 walk 側は `IVerilogTreeNode.InstanceKey` = path + module + overrides で
正しく判定しており、`state.md` の「walk はパス上の循環で止める (確定)」と
`RecursiveWalkTests.ABoundedRecursion_IsWalkedToItsEnd` がその契約を固定している。
**SimulationSetup だけがその規則から外れている**のが現状。

### 1.3 修正方針

**キーを `ParsedDocument.KeyGenerator` と同じ語彙に揃える。**

- `SearchHier` に「この訪問の同一性」を渡す。既に `buildingBlockName` を
  引数で持ち回しているので、**`overrides` を 1 つ足す**だけで済む。
- キーは `ParsedDocument.KeyGenerator(file, buildingBlockName, overrides)` を
  そのまま使う。**新しいキー生成規則を書かない**。parse キャッシュ・
  `VerilogInstanceItem.InstanceKey`・walk の循環判定が既に同じ関数を使っており、
  ここだけ別規則にすると 4 つ目の語彙ができる。
- `Clean` / `Path` の**両方**をそのキーにする。片方だけ直すと
  「メモ化は効くが循環で切れる」「循環は通るがメモ化で切れる」のどちらかが残る。

呼び出し側で渡す override:

| 呼び出し | 渡す override |
|---|---|
| `Create(...)` の root | `null`（plain parse。override なしが正しい） |
| `AppendModuleInstantiation` | `instantiation.ParameterOverrides` |
| `AppendInterfaceInstantiation` | `instantiation.ParameterOverrides` |
| `AppendClass` / `AppendImportedPackage` / `AppendVirtualInterfaceInstance` | `null` |

### 1.4 直したときに変わること / 変えないこと

変わるのは **「到達するファイルの集合」**だけ。取りこぼしていた枝の依存が増える。

変えないこと:

- **`Files` / `IncludeFiles` / `ImportFiles` / `ClassFiles` はファイル単位で重複除去**。
  パラメータ違いで同じファイルに 2 回到達しても 1 行。シミュレータはファイルを
  1 回コンパイルするので、これが正しい。
- `UnfoundModules` は `RelativePath:Name` で重複除去。
- `EntryPoints` は (TopName, InstancePath) で重複除去。パラメータ違いは
  インスタンスパスが違うので**別 entry point として残る**（正しい）。
- **`CountExternalEntryInstances` によるメモ化ガードは残す**。これは
  「entry point を足しただけの walk を memoise しない」ための別条件で、
  1.3 のキー修正とは独立に必要。

### 1.5 性能への影響と上限

キーが細かくなる = メモ化のヒット率が下がる。影響を抑える条件:

- **override が同じなら今までどおり 1 回**。ファンアウト（同じ override で
  20 箇所から instantiate）は 1 回のまま。実際の設計の大半はこれ。
- override の**種類数**だけ増える。**ノード数には比例しない**。
- 危険なのは「パラメータを毎段変える再帰」。`MaxSearchDepth = 512` が上限として
  効く。循環ガードを緩める分だけこの定数への依存が強くなるので、
  **コメントで明示する**。
- 実測は実装時に必要（`SampleRtl/ParseTest` の generate を使って
  「修正前後の `Files` 件数」と「walk 時間」を取る）。

### 1.6 テスト計画

新規 `SimulationSetupParameterBranchTests`（実パーサ層）:

1. `TwoInstancesWithDifferentOverrides_CollectBothBranches`
   - `leaf #(.W(4)) u_a()` と `leaf #(.W(8)) u_b()`、`leaf` 側は
     `generate if (W == 4) ... else ...` で**別モジュール**を instantiate。
   - **両方の依存ファイルが `Files` に入る**こと。
   - 修正を戻すと落ちる（`Clean` が 2 つ目を飛ばす）。
2. `TheSameOverrideFromTwoPaths_IsWalkedOnce`
   - 逆方向。同じ override の 2 経路で `Files` が重複しないこと
     （キーを「インスタンスパス込み」にしてしまう実装を弾く）。
3. `ABoundedRecursion_IsWalkedToItsEnd`
   - `a #(.N(2))` → `a #(.N(1))` → `a #(.N(0))` で停止。
   - `Path` を override 抜きに戻すと 1 段で切れる。
4. `AnUnboundedSelfInstantiation_StillTerminates`
   - `module a; a u_a(); endmodule`。`MaxSearchDepth` で止まり、
     ハングもスタックオーバーフローもしない。
5. `ATruncatedWalk_IsNotMemoised`
   - 深さ上限で切った枝が `Clean` に入らないこと（既存 `Truncated` 契約の回帰）。

既存 `SimulationSetupTests` / `SimulationSetupCrossProjectTests` /
`SimulationSetupUnfoundTests` / `SimulationSetupFullParseTests` は
**無変更で合格するはず**。override なしの経路では
`KeyGenerator(file, name, null)` が従来の文字列と一致するため。
一致しない場合は「override なしの経路でキーが変わった」= 退行なので、
キー関数の使い方を見直す。

### 1.7 やらないこと

- **`Files` を「パラメータごとのファイルリスト」に構造化しない。**
  シミュレータに渡すのは 1 本の compile list で、
  どのパラメータがどのファイルを必要としたかは backend の関心事ではない。
  必要になったら `SimulationSetup` に**別のコレクション**を足す（既存の形は壊さない）。
- **`FindInstanceItem` の契約を変えない。** 既に「override 付き解析を返す」契約で、
  `IVerilogSourceFile.FindInstanceItem` のドキュメントにも書いてある。
  変えるのは呼び出し側の**同一性判定**だけ。

## 2. simulation setup 前の再解析の改善・公開

### 2.1 要求の読み替え

> 依存ファイル追加後に古い未解決情報を更新する。また、wrapper の実行メニューからも、
> 選択階層の解析完了を待つ共通 api を利用できるようにする。
> 標準 setup と独自メニューで二重走査しない設計を希望。

3 つに分解できる:

- **(a) 未解決情報の更新** — 既に `ReparseUnresolved` があるが、**その前に walk を
  2 回走らせている**のが現状。
- **(b) 「選択階層の解析完了を待つ」共通 API** — 今は
  `InMemorySystemVerilogCore.WalkAllHierarchiesToLeaves` が `internal`。
  wrapper は触れない。**メニュー行を足す側から見える形になっていない**。
- **(c) 二重走査の排除** — 標準 setup と wrapper の独自メニューが
  それぞれ walk を呼ぶと、設計全体を 2 回辿る。

### 2.2 現状の実測 (コードから確定)

**walk は既に 1 本に集約されている。** 呼び出し元は 2 つだけ:

| 呼び出し元 | 用途 |
|---|---|
| `LspHandler.HierarchyMenu.cs` の `BuildSimulationSetupText` | 標準 Simulation Setup 行 |
| `LspHandler.HierarchyMenu.cs` の `ParseAllHierarchyItems` | Parse All Items 行 |

どちらも `WalkAllHierarchiesToLeaves(projects, first, CancellationToken.None)` を
**同期で**呼ぶ。**wrapper は walk を持っていない**（`WrapperSimulationContribution`
の `RunSimulation` などは空の stub）。したがって今のところ二重走査は
「wrapper が自前で設計を歩き始めたら起きる」将来の問題であり、
**構造的に防いでいない**のが問題。

**未解決情報の更新は既にある**が、順序に無駄がある:

```
BuildSimulationSetupText
  ├─ WalkAllHierarchiesToLeaves   … 全ファイルを歩く
  │    └─ ReparseUnresolved        … unfound を持つファイルを Rebuild
  └─ SimulationSetup.Create        … ここで初めて collector が走る
```

`ReparseUnresolved` は walk の**最後**に 1 回だけ走る。これは正しいが、
**`SimulationSetup.Create` の結果を捨てて、もう一度 collector を走らせる**
経路が wrapper 側にあると、2 回目の collector は 1 回目の walk の結果に依存する
（= 「解析完了を待つ」を自前でやることになる）。

### 2.3 設計: 「解析完了を待つ」を 1 本の公開契約にする

**新しい機構を作らない。既にある walk を、ホストから呼べる形にする。**

#### (a) Core に置く公開契約

`SystemVerilogCore` に**1 つだけ**型を足す。名前は
`SystemVerilogCore.Data.HierarchyAnalysis`（仮）:

```csharp
public sealed class HierarchyAnalysisResult
{
    public int ParsedInstanceCount { get; init; }   // walk が parse した数
    public int VisitedFileCount { get; init; }      // 実際に歩いた file 数
    public bool WasCancelled { get; init; }
    public bool WasTruncated { get; init; }         // MaxSearchDepth に当たった
    public IReadOnlyList<string> UnresolvedNames { get; init; }  // 残った unfound
}
```

そして `IVerilogProject` ではなく **`VerilogItemProject`** に
（= データ層に）「この project の階層を末端まで解析する」入口を置く:

```csharp
public HierarchyAnalysisResult AnalyzeHierarchy(
    VerilogItem? startItem, CancellationToken cancellationToken);
```

**なぜ Core か。** walk は「parse 結果をどう辿るか」という**規則**であり、
UI にも LSP にも依存しない。今それが `InMemorySystemVerilogCore`（LSP 側）に
あるのは、**walk が `InMemoryFile` の parse 実行を必要とする**から。
その実行を `IVerilogSourceFile` / `IVerilogDocumentParser` の契約越しに行えば
Core に置ける（既に `ParseEngine.ParseInstanceAsync` は Core にある）。

**ただしこれは大きな移設なので、段階を分ける**（5 節の実装順序を参照）。
第 1 段では **LSP 側に公開メソッドを足すだけ**にし、移設は別タスクにする。
理由: 移設すると `InMemoryFile` 依存（`_hierarchyUpdateSemaphore` /
`_buildingFile` / `_nestedBuildDepth`）の扱いが変わり、
並列 parse のデッドロック対策（`state.md` の 3 つの「(確定)」）を
まとめて検証し直す必要がある。**要求は「API が欲しい」であって「移設しろ」ではない。**

#### (b) LSP 側の公開 API (第 1 段の実体)

`LspServerOptions` に delegate を 1 つ足す。**既存の `MenuContribution` /
`FormFactory` と同じ「足すだけ」の形**:

```csharp
/// ホストが「このノードの階層を末端まで解析してから何かする」ために使う。
/// 標準 Simulation Setup 行とまったく同じ walk を通るので、
/// ホストが自前で walk を書くと二重走査になる。
public Func<HierarchyAnalysisRequest, HierarchyAnalysisResult?>? HierarchyAnalysis { get; set; }
```

`HierarchyAnalysisRequest` は**公開型だけ**で構成する
（`UiFormRequest` と同じ規則。`InMemoryFile` / `JsonElement` を渡さない）:

```csharp
public sealed class HierarchyAnalysisRequest
{
    public string? Uri { get; init; }             // 起点ファイル
    public string? InstancePath { get; init; }    // 選択階層 (null = ファイル直下)
    public string? FsPath { get; init; }
    public string? ProjectRoot { get; init; }
    public string? NodeKind { get; init; }        // "file" / "instance" / "folder" / "project"
    public IReadOnlyDictionary<string, string> Arguments { get; init; } = ...;
}
```

**`null` を返したら「このホストは解析 API を使わない」** = サーバは何もしない。
既存の `FormFactory` / `IMenuContribution` と同じ fallback 規則。

#### (c) 二重走査を構造的に防ぐ

**walk を「1 セッション 1 回」に束ねるのではなく、同じ walk を共有させる。**

- `BuildSimulationSetupText` と `ParseAllHierarchyItems` は既に
  `WalkAllHierarchiesToLeaves` を呼ぶ。ホストのメニュー行も
  **`HierarchyAnalysis` delegate 経由で同じメソッドを呼ぶ**。
- **ホストが自前で `SimulationSetup.Create` を呼ぶことは禁止しない**（読むだけなので
  害が無い）が、**自前で walk を書くことはできない**（`InMemoryFile` が見えない）。
  これが「二重走査しない設計」の実体: **walk を書くのに必要な型が
  ホストから見えない**ので、書こうと思っても書けない。
- 追加で、walk の**同一キーの直列化**を入れる。
  `WalkAllHierarchiesToLeaves` は今 `CancellationToken.None` で同期に走るので、
  2 つのメニュー行が同時に呼ぶと**同じ設計を 2 回歩く**。
  `SemaphoreSlim` ではなく **`AsyncLocal` の再入判定**で十分:
  「同じスレッドが既に walk 中なら、その walk の結果を返す」。
  LSP のメッセージループは 1 本なので、メニュー行は直列に来る
  （`LspServerHost.RunLoopAsync` が `await` で 1 件ずつ処理する）。
  つまり**同時呼び出しは起きない**が、**連続呼び出しは起きる**ので、
  2 回目を安くする仕組み（1.5 のメモ化 + `IsInstanceTreeCurrent`）が効いていれば
  2 回目は `LastWalkFileCount == 0` でほぼ無料になる。
  **これは既に効いている**（`InstanceParseCacheTests` の
  「変更なしの 2 回目は 0 file しか歩かない」）。よって
  **新しい排他は要らない**。仕様として「2 回目は無料」を明記する。

### 2.4 未解決情報の更新を「確実」にする

現状の `ReparseUnresolved` は `PeekParsedDocument.UnfoundModules` を見て
`Rebuild()` する。**1 パスだけ**なので、A が B を、B が C を unfound にしていた場合、
A を rebuild しても C はまだ unfound のまま B を報告し続けることがある。

**修正**: `ReparseUnresolved` を**収束するまで**回す。

- 上限を付ける（`MaxUnresolvedPasses = 4` 程度）。設計の深さに対して
  線形に増やさない。1 パスで解決しないのは「依存が後から登録された」ケースで、
  通常 2 パスで収束する。3 パス目以降は**循環 unfound**（本当に無い）なので
  回しても無駄。
- **収束判定**: 1 パスで `Rebuild` したファイルが 0 件なら終了。
- **`WasTruncated` / 残 unfound を結果に載せる**（2.3 の
  `HierarchyAnalysisResult.UnresolvedNames`）。ホストが「本当に無いのか、
  解析が足りないのか」を区別できるようにする。
- **既存の契約は壊さない**: `SimulationSetupUnfoundTests` の
  「本当に無いモジュールは報告され続ける」は維持される
  （収束しないので打ち切り、`UnfoundModules` に残る）。

### 2.5 テスト計画

新規 `HierarchyAnalysisApiTests`:

1. `TheHostHook_WalksTheSameHierarchyAsTheStandardRow`
   - `HierarchyAnalysis` delegate を設定し、標準 Simulation Setup 行と
     **同じ `ParsedInstanceCount`** を返すこと（別の walk を作っていない）。
2. `ASecondCall_DoesNotWalkTheDesignAgain`
   - 連続 2 回で `VisitedFileCount` が 2 回目に 0 になること
     （`LastWalkFileCount` 相当。既存の仕組みが効いていることの固定）。
3. `UnresolvedNames_AreGoneAfterTheAnalysis`
   - `top → mid → leaf` を依存順でない順に置き、
     `UnresolvedNames` が空になること（既存 `SimulationSetupUnfoundTests` の
     「2 パス目」を API 越しに固定）。
4. `AReallyMissingModule_IsStillReported`
   - 逆方向。収束打ち切り後も残ること。
5. `TheHookIsNotCalled_WhenTheHostDidNotSetIt`
   - `null` のときサーバが落ちないこと（`FormFactory` の回帰と同じ形）。
6. `TheHook_SeesOnlyPublicTypes`
   - 語彙テスト。`HierarchyAnalysisRequest` のプロパティが
     公開型のみであること（`UiFormRequest` の既存テストと同じ検査）。

### 2.6 やらないこと

- **wrapper に walk を実装させない。** 要求は「共通 API を使いたい」であって
  「wrapper が歩きたい」ではない。歩かせると `state.md` の
  「walk はパス上の循環で止める」「入れ子 build は深さで制限する」という
  安全規則を wrapper が再実装することになる。
- **`WalkAllHierarchiesToLeaves` の既定動作を変えない。**
  `parseAllItems` の escape hatch も維持。

## 3. プロジェクト設定の拡張口

### 3.1 要求の読み替え

> 各プロジェクト作成時、wrapper が annotation 区切り文字と systemtask パーサを
> 設定できる api を追加する。

対象は `VerilogProjectSettings` のこれら:

| メンバ | 型 | 既定 |
|---|---|---|
| `AnnotationCommands` | `AnnotationCommands`（`@sync` / `@clock` … の語） | 既定語 |
| `AnnotationKeyValueDelimiter` | `string` | `":"` |
| `AnnotationSeparator` | `string` | `","` |
| `SystemTaskParsers` | `Dictionary<string, Func<WordScanner, NameSpace, SystemTask>?>` | 標準タスク全部 |

**今どこで作られているか**（`InMemoryProject` の `IVerilogProject.Settings`）:

```csharp
parserSettings = new VerilogProjectSettings
{
    ID = "Verilog",
    RootPathProvider = ...,
    RelativePathProvider = ...,
};
```

**ここにホストが触る口が無い。** `SystemTaskParsers` は `get` 専用プロパティで、
初期化子が `SystemTaskCatalog.CreateSystemTaskParsers()` を入れる。ホストは
`InMemoryProject` が `VerilogProjectSettings` を作る時点に介入できない。

### 3.2 設計

**`LspServerOptions` に「project settings を作り終えた直後に呼ばれる」delegate を 1 つ足す。**
既存の `MenuContribution` / `FormFactory` と同じ「足すだけ」の形。

```csharp
/// このプロジェクトの parser settings を作った直後に 1 回呼ばれる。
/// ホストはここで annotation の区切り文字・system task parser を足せる。
/// 既定 (null) は「何もしない」= 素のサーバと同一。
public Action<VerilogProjectSettings, ProjectSettingsContext>? ConfigureProjectSettings { get; set; }
```

`ProjectSettingsContext`（公開型のみ）:

```csharp
public sealed class ProjectSettingsContext
{
    public string ProjectId { get; init; }          // = workspace root path
    public string ProjectName { get; init; }        // = folder 名 (// @project のキー)
    public IReadOnlyList<string> WorkspaceRoots { get; init; }
    public string? SettingsFilePath { get; init; }  // .setup.yaml のパス (あれば)
}
```

**なぜ `VerilogProjectSettings` を直接渡すか。** これが唯一の settings 型であり、
`IVerilogProject.Settings` の型でもある（`state.md` の
「設定契約を畳んだ理由」）。ラッパー型を挟むと「設定は 2 か所」になり、
パーサが読む値とホストが書いた値が食い違う余地ができる。

**なぜ `Action<settings, context>` か（`Func<settings>` ではないか）。**

- **既定値を壊せない**。`Func` にすると「ホストが全部作る」形になり、
  標準の system task parser を落としたホストが「なぜか `$display` が
  エラーになる」状態を作れる。`Action` なら**足す**ことしかできない。
- 同じ理由で `IMenuContribution` も「足すだけ」の形になっている。

### 3.3 `SystemTaskParsers` を「足せる」ようにする

`SystemTaskParsers` は `get` 専用だが、**`Dictionary` 自体は可変**なので
`settings.SystemTaskParsers["$my_task"] = parser;` は**今でも書ける**
（`SystemTaskCatalog.CreateSystemTaskParsers()` が返すのは普通の `Dictionary`）。
よって **Core 側の変更は不要**。ホストに渡す口を作るだけで足りる。

ただし 1 点だけ**明文化が要る**:

- **既存キーの上書きは許すか。** 許すと「`$display` を独自解釈に差し替える」ことが
  できる。独自シミュレータの `$display` 拡張はホストの正当な要求だが、
  標準と食い違うと診断が変わる。
  → **許す**。ただし `LspServerOptions` のドキュメントに
  「上書きはホストの責任。標準動作を保ちたいなら足すだけにする」と書く。
  `null` を入れると「既知だが追加解析なし」の意味になる（既存の意味を維持）。
- **スレッド安全性**: `SystemTaskParsers` は parse 中に**読まれる**
  （`Statements.cs` / `CompletionContext.cs`）。
  `ConfigureProjectSettings` は **settings 生成時（= 最初の parse より前）に 1 回**しか
  呼ばないので、読みと書きは競合しない。**この順序を契約にする**
  （`IVerilogProject.Settings` の getter の中で、`parserSettings` を
  publish する前に呼ぶ）。

### 3.4 annotation 区切り文字

`AnnotationKeyValueDelimiter` / `AnnotationSeparator` は既に `set` がある。
**注意すべき既存の不整合**が 1 つある:

- `AnnotationKeyValueDelimiter` は**設定を読む**箇所がある
  （`DataObjectAnnotation.cs` / `PortAnnotation.cs` の一部）。
- しかし `PortAnnotation.pasePortGroup` と `parseSyncAnnotation` は
  `comment.Text == ":"` と**リテラルで比較している**箇所がある。
  → **区切り文字を変えると portgroup / sync の一部だけ効かない。**

**これは 3 の実装で直す**（要求が「設定できる API」なので、
設定しても効かない箇所を残すと API の意味が無い）。
対象は `SystemVerilogCore/Verilog/CommentAnnotation/PortAnnotation.cs` の
`":"` 直書きと、`Items/CommentAnnotationItem.cs` の `":"` 直書き
（`@scope` / `@discard` の解析）。**`@` で始まる語自体も `AnnotationCommands`
から読む**のが筋（`@scope` / `@ref_instance` は既にそうなっている）。

**やらないこと**: 区切り文字を**空文字**にしたときの「区切り無し」挙動は
既に `if (delimiter != "")` で分岐しているので、その分岐を増やさない。

### 3.5 wrapper 側の設定ファイル

`wrapper.settings.yaml` に `projectSettings:` セクションを足す:

```yaml
projectSettings:
  annotation:
    keyValueDelimiter: "="
    separator: ";"
  systemTasks:
    # 名前だけ足す (既知だが追加解析なし)
    - "$my_task"
```

**宣言的に書けるのは「名前だけ足す」まで**。パーサはコードなので YAML に書けない
（`snippets` / `menu` と同じ分担）。C# で足す場合は
`WrapperServerOptions.Build` が `ConfigureProjectSettings` を組み立てる。

**既定は「何もしない」**。空の `wrapper.settings.yaml` で素のサーバと同一、という
既存の契約を守る（`WrapperSettingsTests` の
「空の設定ファイルは素のサーバと同一」が固定している）。

### 3.6 テスト計画

新規 `ProjectSettingsExtensionTests`:

1. `TheHook_SeesTheSettingsBeforeTheFirstParse`
   - `ConfigureProjectSettings` が呼ばれた時点で `SystemTaskParsers` が
     標準のキーを持っていること（= ホストが「全部消してから足す」をしていない）。
2. `AContributedSystemTask_IsAcceptedByTheParser`
   - `$my_task(...)` を parse してエラーが出ないこと。
   - フックを外すと `unsupported system task` が出る（回帰）。
3. `AnOverriddenSystemTask_ReplacesTheStandardParser`
   - 既存キーを上書きできること（許すと決めた契約の固定）。
4. `TheAnnotationDelimiter_IsUsedByPortGroupAndSync`
   - `keyValueDelimiter = "="` にして `// @portgroup=GRP` / `// @sync=CLK` が
     効くこと。**現状は `":"` 直書きのせいで落ちる**ので、修正の証拠になる。
5. `NoHook_LeavesEveryDefault`
   - `null` のとき `VerilogProjectSettings` が
     `new VerilogProjectSettings()` と**同じ既定値**であること。
6. `TheHookRunsOncePerProject`
   - 呼び出し回数が project 数と一致すること（`Settings` getter は
     `parserSettings` をキャッシュするので 1 回）。

### 3.7 やらないこと

- **`VerilogProjectSettings` を差し替え可能にしない**（`Func<VerilogProjectSettings>`
  にしない）。理由は 3.2 のとおり。
- **`.setup.yaml` の読み込み経路を変えない。** 3 は「生成直後に足す」口であって、
  永続化の話ではない。優先順位は **「ファイル → フック」**
  （フックが後 = ホストが最後に言う）とする。

## 4. 起動時のタイムアウト対策

### 4.1 要求の読み替え

> ファイル操作・索引作成を initialize 応答から分離する。準備中の要求や編集との
> 整合性も保証する。

3 つに分解できる:

- **(a) initialize をブロックしない** — 現状は `LoadWorkspaceFiles` が
  `IndexFiles`（全ファイルの index parse）を同期で走らせている。
- **(b) 準備中の要求に答える** — 索引が無い状態で `rtl/hierarchy` /
  `hover` / `semanticTokens` が来たらどうするか。
- **(c) 準備中に編集が来たら整合性を保つ** — `didOpen` / `didChange` が
  走査と競合しないか。

### 4.2 現状の実測 (コードから確定)

`LspHandler.HandleInitialize` の構造:

```
CollectWorkspaceRoots
try { LoadWorkspaceFiles(ct) }      <- ここが長い
catch { log して続行 }               <- 失敗しても initialize は返す
return InitializeResult { ... }
```

`LoadWorkspaceFiles` の中身:

```
foreach root: GetOrCreateProjectForRoot / SetPluginRootPath / RebuildItemTree
ScanWorkspaceFiles  x project      <- ディスク I/O
IndexFiles(added)                   <- 全ファイルの index parse (並列)
if (added.Count <= MaxEagerParseFiles) { ParseFiles(added); return; }  <- 全 parse
Task.Run(() => ParseFiles(added))   <- 閾値超えは背景
```

**問題は 2 つ**:

1. **`IndexFiles` が常に同期**。`MaxEagerParseFiles` は「full parse を
   するか」しか制御しておらず、**index parse は閾値に関係なく待つ**。
   大きなワークスペースでは、これが `initialize` の所要時間そのものになる。
2. **`ScanWorkspaceFiles` も同期**。`Directory.EnumerateFiles` の再帰と
   `File.ReadAllText` が全ファイル分。こちらは `MaxEagerParseFiles` の対象外。

`extension.js` は `initialize` に **120000 ms** のタイムアウトを掛けている
(`client.request('initialize', {...}, 120000)`)。つまり 2 分を超えると
**セッションごと失われる**（`state.md` の「initialize がブロックされて
RTL hierarchy が空のまま」という過去の症状と同じ形）。

### 4.3 設計: 準備を明示的な状態機械にする

**「準備」を状態として持ち、要求は状態を見て「今あるデータで答える」か
「待つ」かを決める。**

#### (a) 状態

```csharp
internal enum WorkspacePreparationState
{
    NotStarted,
    Scanning,     // ディスク I/O
    Indexing,     // 名前だけの parse
    Parsing,      // 本体の parse (背景)
    Ready,
    Failed,       // 走査に失敗した (部分的に使える)
}
```

`LspHandler` が 1 つ持つ。**project 単位にはしない**。workspace folder を
足したら `Scanning` に戻す、で十分。project ごとに状態を持つと
「どの project が準備中か」を全要求が判定することになる。

#### (b) `initialize` は「開始して返す」

- `CollectWorkspaceRoots` は**同期**（安い。`JsonElement` を読むだけ）。
- **`GetOrCreateProjectForRoot` / `SetPluginRootPath` / `RebuildItemTree` も同期のまま**。
  これらは**ファイルを読まない**（root を設定するだけ）。残さないと
  「`didOpen` が来た時に project が無い」という別の競合が生まれる。
- **`ScanWorkspaceFiles` / `IndexFiles` / `ParseFiles` を背景に移す**。
  `initialize` の応答は**能力 (capabilities) だけ**になる。
- 準備の進捗は**サーバ発の通知**で流す:
  `rtl/workspaceState` `{ state, files, indexed, parsed }`。
  既存の `rtl/log` / `rtl/hierarchyInvalidated` と同じ**ベンダー通知**であり、
  新しいプロトコル体系ではない。

#### (c) 要求側の扱い（整合性の本体）

**「準備中は要求を拒否する」にしない。** 拒否すると
「起動直後にツリーが空」という今の症状が「エラーが出る」に変わるだけ。

方針は **「今あるデータで答え、準備が進んだら push する」**。
`rtl/hierarchy` が既に採っている 2 段階と同じ考え方
（`state.md` の「expand は即答して parse は後から (確定)」）。

| 要求 | 準備中の扱い |
|---|---|
| `rtl/hierarchy` | 今あるファイル表から答える（未走査なら空）。完了時に push |
| `textDocument/didOpen` | 走査より優先。`_openUris` に入るので走査が飛ばす（既存挙動） |
| `textDocument/didChange` | 同上。`SetText` は `_buildLock` を取るので index parse と競合しない |
| `hover` / `completion` / `semanticTokens` | 未 parse ならその場で parse（既存の遅延 parse）。準備状態を見ない |
| `rtl/ui/open` (messages) | 同上 |

**「待つ」が必要な唯一のケース**は 2 で足す `HierarchyAnalysis` と
Simulation Setup 行。これらは**設計全体の解析結果**を要求するので、
準備中に呼ばれたら**準備完了を待つ**:

```csharp
internal bool WaitForWorkspaceReady(TimeSpan timeout, CancellationToken token);
```

- `ManualResetEventSlim` 1 本。`Ready` / `Failed` で `Set`。
- **タイムアウトを必ず取る**。無期限に待つと「メニューを押したまま固まる」になる。
- タイムアウトしたら**今あるデータで答える**（部分的な compile list）。
  2.3 の `HierarchyAnalysisResult.WasCancelled` で
  「不完全かもしれない」ことをホストに伝える。

#### (d) 編集との整合性（一番壊しやすい所）

**走査と `didChange` の競合を「新しいロックで直列化」しない。**
`state.md` が繰り返し記録しているとおり、この設計は
`_buildLock` / 名前空間ロック / 入れ子 build の 3 つで**既に解いてある**:

- 走査は `AddOrUpdateFileIfChanged` を使う。`_openUris` にあるファイルは飛ばすので、
  編集中のバッファをディスクの内容で上書きしない。
- `didChange` は `SetText` -> `Rebuild` を `_buildLock` の中で行う。
  走査の index parse も `EnsureIndexBuilt` で同じ lock を取る。
- `InvalidateInstanceTrees`（project 単位の世代）が
  「走査でファイルが増えた」ことをインスタンス walk に伝える。

**したがって 4 で足すのは「順序の保証」だけ**:

1. **走査中に `didOpen` が来たら、そのファイルの走査結果を捨てる**。
   既に `_openUris` で実現しているが、**走査が `_openUris` を読む時点と
   `didOpen` が書く時点**の競合が残る。
   -> `didOpen` は先に `_openUris.Add(uri)`（既にそうなっている）し、
   走査側は**ファイルを読む直前に `_openUris` を再確認**する
   （現状は列挙時に 1 回見るだけ）。**この 1 点だけ足す。**
2. **準備完了時に必ず 1 回 push する**。`Ready` に遷移したら
   `rtl/hierarchyInvalidated` を push。クライアントは既にこれを受けて
   `refreshTree()` するので、**クライアント側の変更は不要**。
3. **`Ready` より前に来た `HierarchyAnalysis` は待つ**（4.3(c)）。
   待っている間に `didChange` が来たら、**待ちを解除して今あるデータで答える**
   （編集された設計の「準備完了」は二度と来ない可能性がある）。

### 4.4 `MaxEagerParseFiles` の意味

現状は「full parse を同期でやるか」だった。4 の後も**値の意味は変えない**
（`0` = 先行 parse しない、はテストが依存している）。

変わるのは**待ち方**だけ: `initialize` は `MaxEagerParseFiles` の値に
関係なく**待たない**。閾値以下なら背景で**すぐ full parse まで進む**、
閾値超えなら背景で index まで進んでから full parse に移る。

**注意**: `CrossProjectHierarchyTests` の
「この値以下だと initialize で全ファイルが full parse される」という
**コメント前提が変わる**（assert 自体は「`didOpen` 時点で依存が build 済みか」を
見ているので、`CreateHandler` が準備完了を待つように直せば通る）。5 節で扱う。

### 4.5 テスト計画

新規 `WorkspacePreparationTests`:

1. `Initialize_AnswersBeforeTheScanFinishes`
   - 大きなワークスペースで `initialize` の経過時間が走査時間より
     **十分短い**こと。**固定 ms で判定しない**。
     「走査に要した時間との比」で判定する
     （`HierarchyExpandTwoPhaseTests` が採っている手法）。
2. `AHierarchyRequestDuringPreparation_AnswersFromWhatIsThere`
   - 準備中に `rtl/hierarchy` を投げて**エラーにならない**こと
     （空でも valid な応答）。
3. `Ready_PushesHierarchyInvalidated`
   - 準備完了で 1 回だけ push されること。
4. `DidOpenDuringTheScan_WinsOverTheDiskCopy`
   - 走査中に `didOpen` で別テキストを渡し、**そのテキストが残る**こと。
5. `DidChangeDuringTheScan_IsNotLost`
   - 走査中に `didChange`、その後に走査が終わっても**編集が残る**こと。
6. `TheAnalysisApi_WaitsForReadiness_AndGivesUpOnEdit`
   - 準備中に `HierarchyAnalysis` -> `didChange` で待ちが解除され、
     `WasCancelled = true` で答えること。
7. `AFailedScan_StillAnswersRequests`
   - 走査が例外でも `Failed` に遷移し、要求は今あるデータで答えること。

### 4.6 やらないこと

- **`initialize` の応答を分割しない**（2 回送る等）。LSP の仕様外。
- **`workspace/didChangeWatchedFiles` の意味を変えない。**
- **`MaxEagerParseFiles` を削除しない。** 既定 200 は
  `WrapperSettingsTests` / `CrossProjectHierarchyTests` で固定されている。

## 5. 実装順序 / テスト計画 / リスク

### 5.1 実装順序

**1 -> 2 -> 3 -> 4 の順**。理由:

| 段 | 内容 | なぜこの順か |
|---|---|---|
| **1** | `SimulationSetup` の walk キーに override を入れる | 一番小さく、一番独立。ここが直らないと 2 の「解析結果」が正しくならない |
| **2** | 解析 API の公開 + `ReparseUnresolved` の収束化 | 1 の walk をそのまま公開する。**Core 移設はこの段ではやらない** |
| **3** | `ConfigureProjectSettings` + annotation の `":"` 直書き修正 | 1 / 2 と完全に独立。並行して進められる |
| **4** | 準備の状態機械 + `initialize` の非同期化 | 2 の `WaitForWorkspaceReady` と噛み合わせる。**一番影響範囲が広い**ので最後 |

**各段の後に `dotnet build` とテストを回す**。4 はテストの前提
（`MaxEagerParseFiles` のコメント）を変えるので、**単独で回せる状態にしてから**入れる。

### 5.2 影響範囲（触るファイル）

| 段 | Core | Server | Wrapper | Tests |
|---|---|---|---|---|
| 1 | `Data/SimulationSetup.cs` のみ | — | — | 新規 1 ファイル |
| 2 | （第 1 段では触らない） | `LspServerOptions.cs`（delegate 追加）、`LspHandler.HierarchyMenu.cs`、`LspServerHost.cs`（フック配線） | `WrapperServerOptions.cs` | 新規 1 ファイル |
| 3 | `CommentAnnotation/PortAnnotation.cs`、`Items/CommentAnnotationItem.cs`（`":"` 直書き） | `InMemorySystemVerilogCore.cs`（`Settings` getter）、`LspServerOptions.cs` | `WrapperSettings.cs`、`WrapperServerOptions.cs`、`WrapperSettingsLoader.cs`（sample） | 新規 1 ファイル + `WrapperSettingsTests` 追加 |
| 4 | — | `LspHandler.cs`（`HandleInitialize` / `LoadWorkspaceFiles`）、新規 `WorkspacePreparation.cs` | — | 新規 1 ファイル + `CrossProjectHierarchyTests` の前提修正 |

### 5.3 リスクと対処

| リスク | 対処 |
|---|---|
| **1 で walk が遅くなる** | override が同じならヒット率は変わらない（1.5）。`SampleRtl/ParseTest` で実測し、`Files` 件数と walk 時間を記録する |
| **1 で循環ガードが緩む** | `MaxSearchDepth = 512` が上限。`AnUnboundedSelfInstantiation_StillTerminates` で固定。コメントで「緩めた分だけ深さ上限に依存する」と明示 |
| **2 で Core 移設に踏み込んでしまう** | **第 1 段ではやらない**と明記。移設は `state.md` の 3 つのデッドロック対策をまとめて再検証する別タスク |
| **2 で「2 回目は無料」が崩れる** | `InstanceParseCacheTests` が既に固定している。2 のテスト 2 で API 越しにも固定 |
| **3 で標準 system task を落とすホストが出る** | `Action` にして「足すだけ」を強制（3.2）。テスト 1 で「標準キーが見えている」ことを固定 |
| **3 で annotation の挙動が変わる** | `":"` 直書きを設定読みに変えるのは**既定値では同じ結果**。既定のまま動かす回帰テスト（既存の portgroup テスト）を先に確認 |
| **4 でテストが大量に落ちる** | `CreateHandler` が準備完了を待つように直す。**待ち合わせは `internal` の `WaitForWorkspaceReady`** なので、テストから呼べる（既存の `WaitForPendingLevelParses` と同じ形） |
| **4 で「起動直後のツリーが空」が悪化する** | 準備完了時に必ず push する（4.3(d)-2）。クライアントは既存の `rtl/hierarchyInvalidated` で取り直す |
| **4 で `initialize` の応答に情報を足したくなる** | 足さない。進捗は `rtl/workspaceState` 通知で流す（4.3(b)） |

### 5.4 決めたこと（実装で確定）

1. **API 名は `HierarchyAnalysis`**（`LspServerOptions`）/
   `AnalyzeHierarchy`（core）。戻り値の型は
   `SystemVerilogCore.Data.HierarchyAnalysisResult`。
2. **`UnresolvedNames` を載せた**。`SimulationSetup` を作る前の段階で
   「本当に無い」と「解析不足」を区別したいため。
3. **`rtl/workspaceState` を足した**。クライアントは無視しても動く
   （`Ready` では `rtl/hierarchyInvalidated` も push するので、
   既存クライアントはそのまま動く）。
4. **`SystemTaskParsers` の上書きは許す**（`Action` で「足すだけ」を強制しつつ、
   既存キーを書くことはできる）。ドキュメントに
   「標準動作を保つなら足すだけ」と明記した。

### 5.5 実装で分かったこと（設計時の想定との差）

- **`InMemoryProject.Settings` は明示的インターフェース実装**。
  テストから読むときは `((IVerilogProject)project).Settings` にキャストする
  （具象型で読むと基底クラスの auto-property に束縛され null になる）。
  これは既存の落とし穴で、3 のテストで踏んだ。
- **`initialize` の非同期化は 17 件のテストを落とす**。原因は
  「`initialize` 直後に要求して空を得る」で、プロダクトの不具合ではない。
  `WorkspacePreparationTestWait.WaitForPrepared` を 11 個のヘルパに入れて解決。
  **この待ち合わせは `LspHandler.WaitForWorkspaceReady`（internal）を呼ぶ**ので、
  テストが本番と同じ契約を踏む。
- **走査と `didOpen` の競合は実在した**。`RuleYamlVsCodeUriTests` が
  「`didOpen` したのに診断が出ない」で落ち、原因は走査がディスクの内容で
  バッファを上書きしていたこと。`ScanWorkspaceFiles` が**読む直前に
  `_openUris` を再確認**する形にし、`didOpen` は**先に `_openUris` に入れる**
  ようにして解決（テスト側も準備完了を待つようにした）。

### 5.5 実装しない場合の現状維持コスト

- 1 を入れないと、`generate` で parameter により instantiate 先が変わる設計で
  **compile list が静かに短くなる**。シミュレーションが「module が無い」で
  落ちるまで気づけない。**優先度は高い。**
- 2 を入れないと、wrapper が同じことをしたくなった時点で
  **walk の安全規則（循環・深さ・キャンセル）を再実装**することになる。
- 3 を入れないと、独自シミュレータの system task を持つ設計が
  **`unsupported system task` で埋まる**（回避策が無い）。
- 4 を入れないと、大きなチェックアウトで **`initialize` が 120 秒を超えて
  セッションごと落ちる**（拡張側のタイムアウト）。
