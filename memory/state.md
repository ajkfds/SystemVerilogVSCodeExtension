# 現在の状態

- 最終更新: **応答性 7 件（Messages 追従 / manifest 共通化 / フォーム順序 /
  reparse 非同期 / hierarchy 通知の枝限定 / walk 内訳ログ / watched files 限定）**。
  **要点だけ**（詳細は下の「応答性の 7 件 (確定)」）:
  - `rtl/reparse` の **`Rebuild` / `ForceRebuildAsInstance` を背景化**。応答は
    「受理した」ことだけを返し、**階層・診断・色・fold は parse 完了後に push**。
    **通知 sender の無いホスト（テスト）は待つ**（他に結果を知る手段が無い）。
    **同一文書の reparse は `ReparseLockFor` で直列化**（parse は色 span を
    **append** するので、重なると前の span が残る — 実測で fold 範囲が重複）。
  - `rtl/hierarchyInvalidated` に **`expandToken` / `parentExpandToken` / `progress`
    / `foldRanges`** を追加。**progress は 100ms で抑制、完了は抑制しない**。
    クライアントは **100ms バケットで合流**（**token の Set** なので別枝を落とさない）。
  - **watched files は通知が名指ししたファイルだけ**を再読（全体 rescan をやめた）。
    **内容が同じなら push しない**。`// @project` 用に **登録済みなら他 project の
    実体をそのまま返す**。
  - **walk の内訳ログ**（build / lock wait / notify / unresolved pass / total）。
  - **フォームイベントは到着順**（サーバは session 単位の lock、クライアントは
    Promise チェーンで描画順も保証）。
  - **Messages は `publishDiagnostics` で追従**（active scope は**その 1 ファイルだけ**、
    切替前の応答は**捨てる**）。
  - **wrapper の manifest は wrapper 自身の定義から生成**（`registerHostRows`）。
  - `dotnet build` 0 エラー、**796 件合格**。
- 直前: **メニュー行の parse を「選択ノードの範囲」に限定した**（6 件完了）。
  **症状**: RTL Hierarchy でノードを右クリック → Parse All Items / Simulation Setup
  を実行すると、選択ファイルの後で**無関係なファイルや未解決参照まで全体探索**していた。
  20 階層 2 分岐の例では SimulationSetup が 30 秒以内に終わらなかった。
  **原因は 3 つ**:
  1. **行が全体解析 walk を呼んでいた**。`AnalyzeHierarchyFor` は要求が 1 ノードを
     指していても `WalkAllHierarchiesToLeaves` を回していた。
  2. **walk に「もう降りた」記憶が無かった**。walk は**全ファイルを起点**にするので、
     diamond / fan-out を**起点の数だけ辿り直す**（parse はキャッシュで省けても
     走査と builder 呼び出しは省けない）。
  3. **選択が解決できない時に全体解析へフォールバック**していた（該当なし）。
  **修正**:
  - `InMemorySystemVerilogCore.WalkHierarchyAt(file, instancePath, ..., out message)` を
    新設。**選択ノード 1 つとその下だけ**を parse し、`ReparseUnresolved` も
    **到達したファイル集合だけ**に回す。解決できなければ **-1 と理由**を返し、
    全体解析へは**落ちない**（画面と parse log に出す）。
  - `_completedWalkContent`（`WalkNodeIdentity` = `ParsedDocument.KeyGenerator`）で
    **完了済み部分木を再利用**。**循環・深さ上限・キャンセルは記録しない**
    （不完全な結果を完成として出さない）。**編集とファイル増減で無効化**し、
    さらに**世代キー**（`BeginOrContinueWalkContent`）でも自己検証する。
  - `WalkBelow` / `WalkBelowCore` が **bool** を返す（降下が完走したか）。
    `WalkAllHierarchiesToLeaves` は**開始時に `CancelHierarchyWalk()`**（全体解析が
    前景なので投機的探索を止める）。
  - `NavigateNodeMenuContext` に `ParentUri` / `InstancePathSegments` を追加し、
    `hierarchy.js` が `rtl/hierarchyMenu` / `rtl/hierarchyMenuInvoke` へ**そのまま転送**。
    クライアントは判断しない。
  - `SimulationSetup.Create(..., out incomplete)` を追加し、**不完全なら null +
    理由**を返す。行は `ReportSetupRefusal` / `ReportParseAllItems` で
    **parse log と `window/showMessage` の両方**に出す（ログだけでは「無反応」に見える）。
  - `HierarchyAnalysisResult.SelectionUnresolved` / `Message` を追加（API 経由の
    ホストも「0 件」と「選択が古い」を区別できる）。`HierarchyAnalysisRequest.Uri` が
    ある時は**スコープ walk**、無い時だけ従来の全体解析。
- 直前: **フォームの見た目を editor に合わせ、候補のある行だけ bold にした**（1 件完了）。
  **症状**: snippet / auto-connect のフォームの item が**半透明**に見え、
  文字サイズ・font・色付けも editor と揃っていなかった。
  **原因**: ① `uiRenderer.js` の de-emphasis が `opacity`（`.text.muted` 0.7 /
  `.state-empty` 0.5 / `.state-kept` 0.6）。opacity は**部分木全体**に効くので、
  行の中の parser tone 付き run まで薄くなっていた（`.state-*` は行に付くので
  全 run の祖先）。② `body` が `--vscode-font-family` / `--vscode-font-size` /
  `--vscode-foreground`（workbench の UI font）だった。
  **修正（4 点）**:
  1. `body` を `--vscode-editor-font-family` / `-font-size` / `-font-weight` /
     `-foreground` に（fallback は従来の UI 変数）。`.input-field` も同様。
  2. de-emphasis を**色**に（`--vscode-descriptionForeground`）。`color` は継承だが
     run 自身の `style.color`（tone table）が勝つので tone は消えない。
  3. `.state-*` は**規則を持たない**（glyph の kind が既に決定を表す。行に規則を置くと
     tone を上書きするか部分木を減光する）。class は host 用のフックとして残す。
  4. `UiStyle.Emphasis` を新設し、`UiSelectionView.BuildExpression` が
     **`Candidates.Count > 0` の行だけ**付ける（`font-weight: 600`）。
     **1 行だけ bold** = 「ここは選べる」の印。候補の無い行は plain のまま。
  テスト: `UiSelectionViewTests.OnlyARowWithCandidates_IsEmphasised`、
  `WebviewScriptTests.Renderer_UsesTheEditorFontAndNeverDimsARow`
  （editor 変数 / `.text.muted` は color / `.state-*`・`.text`・`.row` の規則に
  opacity を含まない）、`Renderer_KnowsEveryUiStateAndStyle` に `emphasis` を追加。
  **773 件合格**、`dotnet build` 0 エラー。
  **注意**: `WorkspaceHierarchyTests.ExpandBeforeBackgroundParseFinishes_ShowsInstances`
  は既知のフレーキー。今回も全体実行で 1 回落ち、**変更を stash して戻すと合格**、
  戻すと再び合格したので、今回の変更とは無関係（背景 parse との競合）。
- 直前: **コメント規約を `.agents/rules.md` §6 に追加**（1 件完了）。
  **方針**: 過剰なコメントを削減し、**ADR 的コメント**（理由・代替案・実測の罠・
  仕様の節番号・層をまたぐ契約）を優先して残す。コードから明らかなこと・引数から
  読み取れることは書かない。**1 項目 1 行**。**parse 対象言語の BNF 記述は消さない**
  （削減対象外）。判定基準は「この行だけ読んで意図を誤解しないか」。
  既存コードのコメント整理は本規約に沿って今後行う（今回は規約の追記のみ）。
- 直前: **Connection Check の行クリックで該当 word を選択状態にした**（1 件完了）。
  **要件**: 行をクリックしたとき text を開くだけでなく、**該当 word を選択**する。
  **原因**: `reveal` アクションは `Line` / `Character` しか運んでおらず、
  ホストは**キャレットを置くだけ**だった。1 行に識別子が複数あると
  （`assign net = other;`）どれを指しているか分からず、次の打鍵が
  **別の場所を編集**してしまう。
  **修正（4 層に同じ情報を通す）**:
  1. `ConnectionCheckEndpoint.Length`（パーサの `WordReference.Length`）を追加。
     **テキストから語境界を再導出しない**。
  2. `HostAction.Length` → `UiWireAction.Length` → `rtl/ui/event` の wire。
  3. `uiView.js` の `reveal(..., length)` が `openAt` コマンドへ転送。
  4. `hierarchy.js` の `openAt(..., length)` が
     `editor.selection = new vscode.Selection(start, end)` にする。
  **罠（実測）**: `new vscode.Position(line, character + length)` は
  **行末を超えると例外**を投げる。フォームは古い parse から作られているので
  ファイルが縮んでいることがある。`Math.min(start.character + length, lineLength)`
  で**クランプ**する（古い長さは「先頭にキャレット」へ縮退。例外にしない）。
  テスト:
  - `UiProtocolTests.Event_ConnectionCheckActivation_SelectsTheWord`
    （wire の `length` が数値で、`net` の 3 文字であること）
  - `WebviewScriptTests.Form_SelectsTheWordWhenOpeningAPlace`
    （`openAt` が length を受け Selection を作る・クランプ・転送・`action.length`）
  **771 件合格**、`dotnet build` 0 エラー。
- 直前: **Connection Check の横並び維持と行の色を直した**（1 件完了）。
  **症状**: ① Form と text が横並びで開くが、**行をクリックすると text が
  Form の列に開いて Form が消え**、2 列が 1 列に潰れる ② 行の色が**薄い**。
  **原因 ①**: `openAt` の `showTextDocument` に `viewColumn` を渡していなかった。
  VS Code の既定は**アクティブ列**で、フォームは `ViewColumn.Beside` で開いた
  直後＝**アクティブ列がフォーム自身**。よって text がフォームを置き換えた。
  **修正**: `openAt` に `viewColumn` を追加し、コマンドが転送、
  `uiView.js` の `textColumn(panel)` が**パネルの 1 つ左**（＝エディタの列）を返す。
  **`ViewColumn.Beside` を返してはいけない**: Beside は「**アクティブ列の隣**」で、
  クリック後のアクティブ列はパネルなので**3 列目**ができる。実測で踏んだ。
  **原因 ②**: 行の状態が `UiState.Empty` になり、CSS の
  `.state-empty { opacity: 0.5 }` が**行全体（色付き run を含む）**を半透明にしていた。
  `StateOf` は「今書かれている値」と「書く値」を比べる＝**書き込む行の質問**で、
  移動先でしかない行には答えられない。
  **修正**: ナビゲーション行は `UiState.None`（＝「状態を持たない行」）。
  CSS クラスが付かないので減光されない。
  テスト: `UiSelectionViewTests.ANavigationRow_HasNoDecisionState`（Empty/Rejected/Kept
  でないこと + run の Tone が残ること）、
  `WebviewScriptTests.Form_OpensTextInTheEditorColumn_SoTheLayoutStaysSideBySide`
  （`openAt` が column を受け取る・`textColumn(panel)`・`own - 1`・
  `return ViewColumn.Beside` を含まない）。
  **769 件合格**、`dotnet build` 0 エラー。
- 直前: **Connection Check の行クリックを階層ノードのクリックと同じ挙動にした**（1 件完了）。
  **要件（4 つ）**: ① 新 tab を開かず**階層ノードのクリックと同じ**にする
  ② `minimalFileOpen` で**単一ファイル**に ③ **RtlHierarchy 上でも選択状態**に
  ④ テキストを開いても**フォーカスはフォームに残す** ⑤ **行の色をコードと同じに**。
  **修正**:
  - **`systemverilogLsp.openAt` コマンドを新設**（`hierarchy.js`）。フォームは
    `showTextDocument` を**やめて**これを呼ぶ。`openAt` は既に
    minimal open / caret 復元 / 再 parse を持つので、**開く経路を 2 本にしない**。
    → ①② と ④ の前提が同時に満たされる。
  - **③** は既存の `selectHierarchyNode`（`view.reveal(..., {select:true, expand:true})`）
    が担う。フォームは変更なし。
  - **④**: アクション実行**後**に `panel.reveal(panel.viewColumn, false)`。
    `closePanel` で閉じる行は **return** してから抜ける（破棄済み panel を reveal しない）。
    「エディタを開くとフォーカスが移る」ので、**後**に戻すのが要点。
  - **⑤**: `UiSelectionForm.RichRow`（`Func<UiSelectionRow, UiNode?>`）を新設。
    `RenderRow`（string）では**色の切れ目を運べない**ため、色は run の列で送る。
    `ConnectionCheckForm.BuildRichRow` が 4 つの run（kind / access / path /
    file:line / signal）を組み、**色はパーサの決定をそのまま使う**:
    keyword / identifier / comment、signal は `ColorAt` で
    **その位置の colour span** から取る（テキストから推測しない）。
    `SignalTone` を `ConnectionCheckEndpoint` に追加。
    `RenderRow` は**残す**（色を描けないホスト用）。両者が**同じ語順**になるよう
    同じ 4 片から組む。
  テスト:
  - `UiProtocolTests.Open_ConnectionCheckForm_SendsTheRowsAsColoredRuns`
    （wire に tone / keyword / comment / noWrap が出ること）
  - `WebviewScriptTests.Form_OpensPlacesThroughTheHierarchyAndKeepsItsFocus`
    （`openAt` コマンド経由・`showTextDocument` を含まない・reveal が
    アクションより後・close より後）
  **767 件中 766 件合格**（失敗 1 件は既知の `ExpandBeforeBackgroundParseFinishes`
  フレーキー。**修正を戻して全体実行**でも再現することを確認済み）、`dotnet build` 0 エラー。
  **注意**: `ConnectionCheckTests.cs` は `PluginVerilogAvailable != true` の
  チェックアウトでは **`<Compile Remove>` で除外**される。ここで追加したテストは
  **実行されない**ので、実効のあるテストは `UiProtocolTests` 側に置いた。
- 直前: **typedef は unresolved に出さない**（1 件完了）。
  **症状**: RTL Hierarchy 右クリック → Simulation → Simulation Setup (files) の
  `unresolved` に **typedef した type 名**が出る（例: `top.sv:payload_t`）。
  **原因**: `SimulationSetup.AppendClassInstance` が
  `UserDefinedVariable.DataType is UserDefinedType` を**クラス参照と同じ扱い**にし、
  `UserDefinedType.Typedef.Name`（＝**別名**）を `UnitNameSpace` で引いていた。
  `UnitNameSpace` は**コンパイル単位スコープの宣言しか持たない**ので、
  モジュール内の typedef は**必ず**見つからず、その失敗が
  `AddUnfoundModule`（＝unresolved）として報告されていた。
  さらに **struct / enum / vector の typedef は別のコンパイル単位を指さない**ので、
  そもそも集める対象も報告する対象も無い。
  **修正**: **typedef は別名であってコンパイル単位ではない**。
  `AppendTypedefTarget` で**別名の先の型**まで辿る:
  - 先が `Class` / `InterfaceClass` → その**クラス自身の名前**で `AppendClass`
    （別名で引くとまた見つからない。実測で `top.sv:c_alias_t` が残った）。
  - 先が別の typedef → 辿る（`visited` で循環を止める）。
  - それ以外（struct / enum / vector）→ **何も足さず、何も報告しない**。
  **報告しないことが正しい**理由: typedef はパーサが宣言を見て作ったものなので
  必ず解決しており、「未解決の名前」にはなり得ない。
  テスト `SimulationSetupTypedefTests`（6 件）:
  module 内 struct / vector / 連鎖 typedef が unresolved に出ない、
  **クラス型の変数はクラスファイルを集める**、
  **クラスを typedef した場合もクラスファイルを集める**、
  **本当に無いモジュールは今も報告する**（修正が報告自体を殺していないこと）。
  **765 件合格**、`dotnet build` 0 エラー。
- 直前: **Simulation Setup のファイルリストが再び表示される**（1 件完了）。
  **症状**: RTL Hierarchy 右クリック → Simulation → Simulation Setup (files) で
  **ファイルリストが表示されなくなった**。
  **原因**: 直前のコミット `3a57f7d` が Parse All Items の「テキストタブが開く」を
  直したとき、`result.text` の分岐を**ログ出力だけに置き換えた**。その分岐は
  **Simulation Setup と共用**だったので、この行の答えも OutputChannel に
  流れるだけになり、**誰も開かない場所に消えた**（＝何も起きない）。
  出力チャンネルは開かない限り見えないので「行が無反応」に見える。
  **修正**: **行のテキストは表示する**。ただし
  - **untitled をアクティブ列に開かない**（元の「作業中ファイルが置き換わる」バグ）。
  - `TextDocumentContentProvider`（`systemverilog-result`）で**読み取り専用**
    ドキュメントとして提供し、**`ViewColumn.Beside` + `preview: true`** で開く。
    beside なので作業中ファイルは残り、preview なのでタブが溜まらない。
  - ログ行は残す（要求と結果を並べて読める）。
  テスト: `WebviewScriptTests.Hierarchy_ShowsAMenuRowsTextInAReadOnlyDocumentBesideTheEditor`
  が「untitled を開かない / provider を登録する / beside + preview / ログも残す」を固定。
  **759 件合格**（2 回連続）、`dotnet build` 0 エラー。
  1 回目の全体実行で `FanOutDescentTests.DifferentOverrides_AreNotMerged` と
  `ExpandBeforeBackgroundParseFinishes_ShowsInstances` が落ちたが、どちらも
  **JS とテストとドキュメントしか触っていない今回の変更とは無関係**で、
  単独実行および次の全体実行では合格（既知の並列実行フレーキー）。
- 直前: **Parse All Items の結果は Parse Log へ、ファイルは開かない**（1 件完了）。
  **症状**: Parse All Items を実行すると、**結果を表示するためのテキストタブが開き**、
  作業中のファイルが置き換わっていた。
  **原因**: 行が複数行テキストを返し、クライアントが
  `openTextDocument({ content: result.text })` で**untitled ドキュメントを開いて**いた。
  **修正（両側）**:
  - サーバ: 結果を **`Global.AppendLog`（Parse Log）** に書く
    （instance 数 / visit file 数 / CANCELLED / TRUNCATED / unresolved 数）。
    行は**テキストを返さない**（`null`）ので、クライアントが開くものが無い。
  - クライアント: `result.text` を**開かずログに出す**。
    この分岐は**他の行（Simulation Setup）用に残す**ので、同じ問題が別の行から
    戻ってこない。
  - `NavigateNodeMenuBuilder`: フックの戻り値を `result.Text` に入れ、
    **空文字を「このホストは re-parse できない」メッセージに変換**していた。
    → フックが**無いときだけ**メッセージ、あるときは**副作用のために呼ぶ**
    （呼ぶこと自体が仕事）。
  テスト **759 件中 758 件合格**（失敗 1 件は既知のフレーキー 2 種が交互に出る）。
  詳細は下の「Parse All Items の結果はログへ (確定)」。
- 直前: **Parse All Items が実際に再 parse するようにした**（1 件完了）。
  **症状**: メニューの Parse All Items を選んでも **Parse Log に何も出ない**。
  **原因**: `ParseInstanceItem` の先頭の
  `if (!instance.ReparseRequested && IsInstanceParseCurrent(...)) return;` が
  **stamp が current な全ノードで return** していた。このチェックは
  **この行が信じないもの**（stamp）そのものなので、**parse が 1 回も走らず
  ログも出ず「成功」と報告**していた（＝何もしないのに成功）。
  **修正後**: AllItems は **stamp を無視**し、**内容キャッシュも 1 パス 1 キーだけ
  迂回**する。fan-out（同じ `KeyGenerator` の 20 ノード）は `TryAdd` で
  **最初の 1 個だけ parse** し、残りは同じパス内で新しい結果を再利用。
  パスを抜けると集合を捨てるので**次の実行では再び parse**。
  **SimSetup は cache を使う**（`parseAllItems: false`）。読むだけで直していないため。
  **`AsyncLocal` を使わない理由**: ファイル walk は `Parallel.For` で並列に走り、
  walk スレッドの `AsyncLocal` は**ワーカーのプールスレッドに流れない**。
  テスト **758 件合格**（3 回中 2 回クリーン、1 回は既知の
  `ExpandBeforeBackgroundParseFinishes` フレーキー）。
  旧契約を固定していた 3 テストを**反転**、`ParseAllItemsReparsesTests` を追加。
  詳細は `memory/parse_architecture.md` の 2.3。
- 直前: **parse 探索の並列化を完了**（`memory/parse_architecture.md` の 7.4 の段階 1〜4 すべて）。
  1. **上方向を深さ順に**（`ComputeDependencyDepths`）＋ **進展が無ければ打ち切り**
     （unfound 総数の比較）。実測: チェーン **0 パス**、モジュール欠落 **1 パス**
     （以前はどちらも最大 4 パス）。
  2. **`VerilogItemList` をロックで保護**。`Dictionary` + `List` は並列更新で壊れる
     （実測: "non-concurrent collections" と "Collection was modified"）。
  3. **fan-out の降下を 1 回に**（`descendedContent`）。**内容キーでノードを
     スキップしてはいけない** — `leaf u_a(); leaf u_b();` は同じ `InstanceKey` なので、
     ノードをスキップすると **`u_b` のフラグが残る**（実測でテストが落ちた）。
     正しくは**フラグはノード、降下は内容**。
  4. **ファイル単位の並列 walk**（`Parallel.For`）。前提として parse を
     `_hierarchyUpdateSemaphore` の外へ出し、共有状態を
     `ConcurrentDictionary` / `Interlocked` / `Volatile` にした。
  テスト **755 件合格**（3 回連続）、`dotnet build` 0 エラー。
  新規: `DependencyOrderedReparseTests` / `VerilogItemListConcurrencyTests` /
  `FanOutDescentTests`。
- 直前: **上方向 reparse を「深さ順」＋「進展が無ければ打ち切り」にした**（1 件完了）。
  **計測で分かったこと（前提の訂正を含む）**:
  - 依存チェーンは**上方向 0 パス**で解決する。下方向の walk が既に解決している
    （入れ子のインスタンスは**親の parse 結果から** parse されるため）。
    「チェーンは 1 パス必要」という以前の説明は**誤り**だった。
  - **存在しないモジュール**を参照するファイルは永久に unfound を報告するので、
    「unfound が 0 になったら終了」だけでは**上限 4 パスまで同じテキストを
    parse し続けた**（実測: 1 モジュール欠落 = 4 パス）。
  **修正は 2 つ**:
  1. **深い順に並べる**（`ComputeDependencyDepths`）。依存先は必ず浅いので、
     深い順なら依存先は再 parse 済み・登録済み。**循環は 0 を返して再帰を止める**。
  2. **打ち切りを「進展が無い」で判定**。unfound の**総数**が減らなければ打ち切る。
  結果: チェーン **0 パス**、モジュール欠落 **1 パス**（以前は最大 4 パス）。
  テスト **750 件合格**（2 回連続）、`dotnet build` 0 エラー。
  `DependencyOrderedReparseTests`（3 件）を追加。**打ち切りを無効化すると
  「4 パス」で落ちる**ことを確認済み。
  残り（未実装）: デデュップ（`completeIds`）と下方向の並列化。
  詳細は `memory/parse_architecture.md` の 3.2 と 7.4。
- 直前: **parse の構造をドキュメント化した**（`memory/parse_architecture.md`）。
  3 原則を明示: ① **クライアントは UI のイベントトリガに徹する**
  ② **サーバは非同期で LSP 応答をロックしない**
  ③ **parse 探索の投入は全てサーバ側で制御する**。
  二つの `ReparseRequested`（アイテムの鮮度 / parse 結果の未解決性）の区別、
  下方向 walk と上方向 fixpoint の構造、コストを抑える 3 機構、
  既知の制約 C1〜C5、改善案（並列 queue + デデュップ + LIFO 上方向）を記載。
  コードは変更していない（テスト 747 件合格のまま）。
- 直前: **SimulationSetup が返らない — ロック順序の逆転（ABBA）だった**（1 件完了）。
  **症状**: Simulation Setup を実行すると、そのまま結果が返ってこないことがある。
  **原因**: 2 つのロックの**取得順が逆**になっていた。
  - `_hierarchyUpdateSemaphore`（**プロセス全体**、階層の列挙が取る）
  - `_buildLock`（**ファイル単位**、シンボル再構築中に保持）
  ```
  listing : semaphore -> ParseInstanceItem -> _buildLock
  parser  : _buildLock -> FindInstanceItem  -> semaphore   ← 循環
  ```
  列挙は semaphore を取ってから**インスタンスを parse する**ので `_buildLock` に
  入る。逆に parser は `_buildLock` を持ったまま `FindInstanceItem` で
  **列挙経路**（semaphore）に入っていた。Simulation Setup の行は
  **要求スレッドで設計全体を歩く**ので、**待たされる側**になる。
  **修正**: `FindInstanceItem` が `GetTreeNodeChildrenNoLock`（semaphore を
  取らない同じ builder）を使う。**このスレッドは既に `_buildLock` を
  持っている**ので、他のスレッドがシンボル表を再構築することはなく、安全。
  semaphore は「**同時**列挙の直列化」のためのもので、このスレッドに同時列挙は無い。
  `GetTreeNodeChildren` はロックを保持したまま、本体は `BuildChildrenCore`
  に切り出して `takeLock` で分岐（2 経路が実装で乖離しない）。
  テスト **747 件合格**（2 回連続）、`dotnet build` 0 エラー。
  詳細は下の「階層ロックと build ロックの順序 (確定)」。
- 直前: **initialize 直後の RTL Hierarchy を段階的に出すようにした**（1 件完了）。
  **症状**: initialize 後、RTL Hierarchy が表示されるまで**長い時間が空**。
  **原因**: `ScanWorkspaceFiles` が**全ファイルを登録し終えてから**
  `PushHierarchyInvalidated("workspaceScanned")` を 1 回だけ push していた。
  大きな workspace では**最後の瞬間まで何も出ない**。続く index pass も
  同じ理由で見えなかった。
  **修正**: **走査中と index 中に段階的に push** する。
  - 走査: `ScanPushBatchSize`（25 ファイル）ごとに
    `PushHierarchyInvalidated("workspaceScanning")` + `PushWorkspaceState()`。
  - index: `RunPerFile` に `onProgress` コールバックを追加し、同じ境界で push。
  **バッチにする理由**: 木は**ディレクトリ一覧から**描かれるので、push のたびに
  クライアントは**展開済みフォルダを取り直す**。1 ファイル 1 push は要求を
  溢れさせる。25 件なら**要求数は workspace の規模に比例**し、ファイル数には
  比例しない。
  `RunPerFile` は **static のまま**（`IndexFilesForTest` が約 40 箇所から
  static で呼ばれているので、インスタンス化しない）。
  テスト **744 件合格**（2 回連続）、`dotnet build` 0 エラー。
  詳細は下の「workspace は読みながら push する (確定)」。
- 直前: **クリックは必ず parse するように変更**（1 件完了）。
  **要件**: ノードクリック時は**必ず** parse して walk する。walk は
  **要求された階層を parse** する。**parse する/しないに関わらず下層探索は続ける**。
  **変更点は 2 つだけ**:
  1. **`HandleReparse`**: `force` の有無で分岐するのをやめ、
     **常に `ForceRebuildAsInstance` / `Rebuild`**（＝ selection stamp を
     バイパス）を呼ぶ。`force` は**受理して無視**（古いクライアントが送っても
     エラーにしない）。**編集が届かない種類の変化を stamp は見られない**ので、
     「クリックしたのに何も起きない」は壊れた木と区別できない、というのが理由。
     **コストは内容キャッシュが吸収**する（同じ `KeyGenerator` なら lookup だけ）。
  2. **`MaterializeHierarchyLevel`**: 要求されたノードに
     `RequestReparse()` を立ててから子を列挙。これで `ParseInstanceItem` が
     **stamp を無視してそのノードを parse** する（既存フラグの再利用なので
     parse 経路に特別扱いを足していない）。
  **変えていないこと**: 下層は従来どおり**アイテム単位の判断**（current なら
  parse しない）だが、**探索は必ず続く**（`ParseInstanceItem` は return する
  だけで子へ進む）。ファイル単位のスキップは前回撤去済み。
  テスト **742 件合格**（2 回連続）、`dotnet build` 0 エラー。
  `ReparseDecisionTests` の「同じノードの連続クリックは parse しない」を
  **「毎回 parse する」に反転**。`ClickAlwaysParsesTests` を追加。
  詳細は下の「クリックは必ず parse する (確定)」。
- 直前: **6 件中 2 件を修正**（4 件は既に実装済みと確認）。
  - **① HierarchyParse の `KeyGenerator` ガード** — **実装済み**（`ParseInstanceNode`
    が全パスで照合。All Items でも有効）。
  - **② SimulationSetup の深さ上限 → `WasTruncated`** — **実装済み**
    （`SimulationSetup.cs` の `traversal.Truncated` → `AddIncomplete`、
    `HierarchyAnalysisResult.WasTruncated` → `LspHandler.cs`）。
  - **③ 複数プロジェクトのインスタンス解決** — **実装済み**（`GetFileForUri` が
    全プロジェクト横断。`// @project` の cross-project テストあり）。
  - **④ 削除済みファイルと didOpen の競合** — **修正**。
    `PruneDeletedWorkspaceFiles` が「開いているか」を**別ロックで判定してから**
    削除していたため、間に `didOpen` が入ると**編集中のバッファが消えた**。
    → `RemoveUnlessOpen` で**判定と削除を同じ `_openUrisLock` の 1 区間**に。
    **注意**: 競合を再現するテストは**書けない**（窓が数命令幅。実際、
    rescan+didOpen を並走させるテストは**バグがあっても通った**）。
    代わりに `PruneUnderTheOpenLockTests` で**構造**を固定（同一クリティカル
    セクション／判定が削除より前／直接 `RemoveFile` しない）。
  - **⑤ Wrapper メニューの登録** — **実行時生成に変更**。
    `hierarchy.js` の `GENERATED_HIERARCHY_MENU_IDS`（手書き配列）を**撤去**し、
    `rtl/hierarchyMenuCommandIds` で**取得**する。CLI も
    `--hierarchy-menu-command-ids` を追加（server / wrapper 両方）。
    wrapper が足した行が**クライアントを触らずに**動く。
  - **⑥ フォームの入力保持とタイトル転送** — **修正**。
    `uiRenderer.js` が応答ごとに DOM を作り直し `field.value` にサーバ値を
    書いていたため、**遅れて届いた古い応答で入力が巻き戻り**、caret が末尾へ
    飛んだ。→ `PENDING_INPUT`（値＋選択範囲、**サーバ値より優先**）、
    `FOCUSED_INPUT`（再構築後の focus 復元）、`RENDER_SEQ`（**古い応答を捨てる**）。
    `uiView.js` はタイトルを**分岐より前**で転送（起動経路に依らず乗る）。
  テスト **739 件合格**、`dotnet build` 0 エラー。
  詳細は下の「prune は open ロックの中で行う (確定)」「フォームは未確認入力を
  保持する (確定)」「メニュー id は実行時に取得する (確定)」。
- 直前: **3 件（push 欠落 / parse の非同期化 / parse 速度）を修正**。
  1. **ModuleInstance クリックで下層が展開されない — 真因は push の配線漏れ**。
     `VerilogItem.PresentationChanged` は**アイテム上のイベント**なのに、
     `LspHandler` は core の `PresentationChangedNotification` に代入しただけで、
     **どのノードのイベントにも購読していなかった**（`PresentationChanged +=` が
     リポジトリ全体で 0 件）。`VerilogTreeUpdater` のコメントは
     「language server は LspHandler から購読する」と書いており、**実装漏れ**。
     → `VerilogItemFactory`（全ノードが通る唯一の場所）で購読するようにした。
     コンストラクタに `presentationChanged` を追加し、`Adopt()` で
     `node.PresentationChanged += presentationChanged`。
     **push は同期**（作業中のスレッドから、`LspStreamWriter` が直列化する）。
     非同期にすると「通知を素の List に集めるテスト」が壊れる（実測）。
  2. **Parse が非同期でない — ホストのメッセージループが直列だった**。
     `LspServerHost` は 1 本の `while` で `TryHandleRequest` を**同期呼び出し**して
     いたので、ハンドラが parse している間**他のコマンドを受け付けなかった**。
     → `initialize` / `shutdown` 以外の**リクエストを `Task.Run` で並行実行**。
     通知は**順序が意味を持つ**（didChange → その parse）ので**インラインのまま**。
     さらに `rtl/reparse` の Phase 1 も**背景化**（応答は即返し、レベルは push で届く）。
  3. **Parse 速度が遅い — O(ノード数 × ファイル数) だった**。
     `GetTreeNodeChildren` が**ノードごとに** `EnsureWorkspaceIndexed()` を呼び、
     それが `project.Files`（**get のたびに List を新規生成**）を全走査していた。
     1000 ファイル × 1000 ノード = 100 万回の辞書引き + 1000 個の List 確保。
     → ノード列挙から `EnsureWorkspaceIndexed()` を**撤去**（索引はワークスペース
     レベルの処理 = `IndexFiles` / rescan で行う）。`EnsureProjectIndexed` は
     `FilesInternal` を直接回してアロケーションも止めた。
  テスト **730 件合格**（2 回連続）、`dotnet build` 0 エラー。
  詳細は下の「push はファクトリで購読する (確定)」「要求は並行、通知は順序どおり (確定)」
  「ノード列挙でワークスペース索引を回さない (確定)」。
- 直前: **walk の parse 判断 4 点を要件どおりに揃えた**（実装 + テスト）。
  1. **`KeyGenerator` による再 parse 抑止は全パスで働く**。以前は
     `ParseInstanceNode` の cache 照合が `if (!IgnoreReparseRequest && ...)` で、
     **Parse All Items のときだけ無効化**されていた。内容の同一性
     （file + module + override）は**どの行が walk を始めても同じ**なので、
     常に照合する。Parse All Items が信じないのは**スタンプ**（「テキストが
     変わっていない」）であって内容の同一性ではない。結果、All Items でも
     **同じ内容は 1 回しか parse しない**（fan-out で実測 1 回）。
  2. **Parse 済み判定は parse を飛ばすだけで、下方探索は続ける**。
     以前は `WalkFileToLeaves` に**ファイル単位**の `IsInstanceTreeCurrent`
     ガードがあり、**return して下方を打ち切っていた**。粒度が誤り（そのファイルの
     下のノードだけが stale、という状態を見られない）なので撤去。
     ノード単位の `IsInstanceParseCurrent` だけが残り、`return` しても
     呼び出し側は子へ進む。All Items では stamp を信じず
     **cache から引き直して再スタンプ**する（parse はしない）。
  3. **NodeClick は「置き換えた walk」を cancel する**。以前の既定キーは
     **root URI** だったので、**別ファイルのノードをクリックしても前の walk が
     生き残っていた**。ユーザーの選択は 1 つなので、キー無し（クリック）は
     **走っている walk を全部 cancel** する。キー付き（テスト・全体パス）は
     従来どおりグループ単位。
  4. **ReParseAll は止めずに全探索**。`AnalyzeHierarchyFor` は
     `CancellationToken.None` で同期実行なので、クリックの cancel は届かない
     （テストで固定）。
  テスト **727 件合格**（2 回連続）、`dotnet build` 0 エラー。
  詳細は下の「walk の parse 判断 (確定)」。
- 直前: **parse するかどうかの判断をサーバへ移した**（クライアントは UI に徹する）。
  **症状**: rtl hierarchy をクリックすると**同じものが何度も parse され、なかなか終わらない**。
  **一度目の修正（クライアント側でノード単位に合流）は要件を満たしたが、
  判断の置き場所が誤っていた**。理由は 3 つ:
  1. クライアントは**parse cache（`ParsedDocument.KeyGenerator`）を見られない**ので、
     内容が同じ別ノード（diamond / fan-out）を別物として**両方 parse** する。
  2. 「parse 済み」の印を**インスタンス先モジュールの version**で付けていたため、
     **親ファイルの編集で parameter override が変わっても印が古くならない**。
     再クリックで parse が skip され、**古い override の色/診断が残る**。
  3. 同じ判断が 2 箇所（クライアントとサーバ）にあり、**片方だけが正しくなり得る**。
  **修正**: 判断を**サーバに一本化**した。
  - `InMemoryFile` が「今どの selection を表示しているか」
    （`"file"` / `"instance|parentUri|a.b"`）を**文書 version と project generation
    付きで**保持し、`IsSelectionApplied` が「もう一度 parse しても同じ結果か」を答える。
  - `RebuildAsInstance` / file ノードのクリック経路がそれを参照。**別ノード・編集・
    依存変更は必ず parse する**。
  - `rtl/reparse` に **`force`** を追加（ビュータイトルの refresh = ユーザーが
    「変わっていない」という結論を拒否している）。
  - 応答に **`parseKey`**（`KeyGenerator` の値）を載せ、診断時に両者を比較できる。
  - **クライアントから parse 状態を全削除**: `reparsedKeys` / `_reparseInFlight` /
    `_reparseChain` / `_documentVersion` / `invalidateReparse` を撤去（**-149 行**）。
    collapse もサーバへ報告しない（「再展開で parse し直すか」はサーバの判断）。
  - **罠**: 素の file parse のショートカットを `Rebuild()` に置いてはいけない。
    `Rebuild()` は**フル parse の 2 パス目**でもあり、そこは**変更のないテキストを
    再 parse して前方参照を解決する**のが役目。中に入れると**前方参照が全部
    未解決のまま**になる（実測）。置き場所はクリック経路（`HandleReparse`）。
  `ReparseDecisionTests`（サーバ 4 件）+ `WebviewScriptTests` の反転で固定。
  テスト **722 件合格**（2 回連続）、`dotnet build` 0 エラー。
  詳細は下の「parse するかはサーバが決める (確定)」。
- 直前: **hierarchy.js の再 parse をノード単位でまとめた**（クライアント側。上記で撤回）。
- 直前: **language server の 4 件（依存変更の反映 / 未保存バッファ保護 /
  診断の保持 / 解析不完全の報告）完了**。テスト **717 件合格**、`dotnet build` 0 エラー。
  1. **依存ファイルの追加・変更・削除が階層に反映されない**。原因は
     **階層のマーカーとインスタンス解析キャッシュが別機構**だったこと。
     キャッシュのキー（project + path + module + overrides）は**テキストを含まない**ので
     依存変更を見られず、`RegisterItemTreeEntry` が**走査のたびに全ファイルの
     キャッシュを捨てていた**（＝無効化が粗すぎて「正確な無効化」の逆）。
     → `InstanceParseEntry` に**世代**を持たせ、`GetInstancedParsedDocument` が
     古い世代を**ミスとして落とす**。キャッシュを捨てるのは変更そのものだけ。
  2. **初期化中に開いた未保存バッファがディスク内容で上書きされる**。
     「開いているか確認」と「登録」が**別々のステップ**だった。
     → `_openUrisLock` で**1 つのクリティカルセクション**にし、
     走査側（`RegisterUnlessOpen`）と `didOpen`（`WithOpenUriRegistration`）が
     同じロックを取る。**バッファが必ず勝つ**。
  3. **再解析中に診断が空になる**。`Rebuild` / `SetText` / instance parse が
     **診断を先にクリア**していたので、その間「エラーなし」が見えていた。
     → クリアをやめ、`SetDiagnostics` の**置き換えだけ**がリストを変える。
  4. **`WasTruncated` が一度も設定されていなかった**。加えて歩行に深さ上限が無く、
     打ち切りという事象自体が存在しなかった。
     → `MaxWalkDepth` + `LastWalkTruncated` を追加し、`AnalyzeHierarchy` が
     `WasTruncated` に載せる。例外は**ログを残して部分結果を報告**（空の成功にしない）。
  詳細は下の「依存変更はインスタンス解析キャッシュまで届かせる (確定)」
  「開いているバッファは走査に勝つ (確定)」「診断は置き換えるだけで空にしない (確定)」
  「解析の不完全さは 3 つの flag で報告する (確定)」。
- 直前: **Simulation Setup の依存収集を「パラメータ適用後の解析結果」で行う**（1 件完了）。
  **症状**: 同じ module を parameter 違いで使い、その module 内に parameter で
  分岐する `generate if` があると、**下方の instance を取り落とす**。
  **原因**: `SearchHier` は identity（`ParsedDocument.KeyGenerator`）に override を
  入れて 2 回歩いていたが、**読んでいたのは `file.VerilogParsedResult`（宣言既定値）**
  だった。identity と読む解析結果が食い違っていた。
  **修正**: `ResolveParseFor` を追加し、(1) override 無し → file の parse、
  (2) file 自身が instance の parse（key 一致）、(3) `GetInstancedParsedDocument(key)`、
  (4) **無ければ `CreateVerilogInstanceDocumentParser` でその場で parse して
  `RegisterInstanceParsedDocument`**、の順に解決。
  **あわせて「不完全なリストを成功として返さない」**: `IncompleteReasons` /
  `Incomplete` を追加し、index parse しか無い / parameter 適用後の parse が得られない /
  **深さ上限に当たった** のいずれかなら `Create` は **null を返す**（理由は log と
  `Messages` に残す）。テスト **708 件合格**（2 回連続で安定）、`dotnet build` 0 エラー。
  詳細は下の「依存収集はパラメータ適用後の解析結果で行う (確定)」。
- 直前: **3 件完了**（逐次実装 → 最後に全体検証）。
  1. **instance ごとの invalid は直った**（前回の `inactive` palette +
     `TreeItem.id` + `ResetParserOutput` で確定。ユーザー確認済み）。
  2. **Messages が wait のまま — 真因は `uiRenderer.js` の構文エラー**。
     **`buildRendererScript` のテンプレートリテラル内のコメントに
     エスケープされていないバッククォート**があり、リテラルが途中で閉じて
     ファイル全体が壊れていた（`SyntaxError: Unexpected identifier
     'multiLine'`）。**`messageView.js` と `uiView.js` が両方
     `require('./uiRenderer')` するので 2 つともロード失敗**し、拡張は
     「Message view disabled」「auto-connect command NOT registered」と
     ログに出して**そのまま動き続けて**いた。ペイン側を何度直しても
     描画されなかったのはこれが理由。**`01fe63e` から壊れていた**。
     あわせて順序も修正: ページは**同期で代入**（「Collecting messages...」）→
     応答は `post()` が**届くまで保持**して `ready` で送る。
  テスト **675 件合格**、`dotnet build` 0 エラー（`-p:BaseOutputPath` で
  起動中 wrapper のロックを回避）。詳細は下の
  「uiRenderer のテンプレートリテラルにバッククォートを書かない (確定)」と
  「Messages は同期でページを出し、届かない tree を保持する (確定)」。
  3. **parse log を key 表示にした**。`<mode> <key> <n> ms` だけにし、
     error / warning 件数を削除。**edit / node クリック / simsetup** の
     3 経路すべてで出るようにした（instance parse は
     `ParseEngine.ParseInstanceAsync` の 1 箇所で拾うので全経路をカバー）。
  4. **expand しても子が出ず parse log も空、というのが時々起きる**。
     原因は **instance parse の失敗を「成功」として刻印していた**こと。
     `ParseInstanceItem` が parse 失敗時に**ファイルの plain parse に
     フォールバックし、そのまま source version を stamp** していたため、
     以後 `IsInstanceParseCurrent` が true を返して **parse を skip**
     （= 子も出ないし log も出ない）。fallback は代入するが **stamp しない**
     ようにした。加えて **parse できない理由を log に出す**ようにした。
  テスト **683 件合格**。詳細は下の「parse log は key で出す (確定)」と
  「instance parse の失敗を current として刻印しない (確定)」。
- 直前: **4 件完了**。
  1. **invalid 領域に色が乗っていた**。真因は **TextMate ではなく
     `configurationDefaults` の palette に `inactive` ルールが無かった**こと
     （server は灰色 token を送っていた。実測で inactive span は block の
     非空白文字を**全部**覆う）。palette に追加 + 既存ユーザーの設定も
     自動で書き直す。
  2. **Messages が wait のまま**。`messageView.js` が待つ `{type:'ready'}` を
     **`uiRenderer.js` が送っていなかった**（送信元 0 件）。追加。
     → **これだけでは足りなかった**（上の 2 件目）。
  3. **A,B,C が同じハイライト / 同じ expand 状態**。server は正しかった
     （`u_a→modA` 等、各 parse は自分の block だけ）。**クライアントが
     `TreeItem.id` を設定していなかった**ため VS Code が 3 行を同一 item と
     みなしていた。`item.id = nodeKey(element)` を追加。
  4. **instance していない module の初期 collapse** は 3 の修正で成立
     （`expandedKeys` に無ければ `Collapsed`）。
  テスト **669 件合格**、`dotnet build` 0 エラー。
  詳細は下の「invalid は palette の欠落 (確定)」「Messages の ready (確定)」
  「instance の同一性は TreeItem.id (確定)」。
- 直前: **3 件完了**（逐次実装 → 最後に全体検証）。
  1. **Minimum File Open のちらつき**: `openAt` を
     **read → show → close** の順にした（旧: read → close → show）。
     旧タブを閉じた瞬間に VS Code が別タブへフォールバックするのが原因。
  2. **caret / 選択 / expand を item 単位で保持**。`nodeKey()` をキーに
     `caretByKey` / `expandedKeys` を持ち、Item を切り替えて戻ると
     **前に選んだ位置**に復元する。
  3. **TextMate の色を parser のパレットに揃えた**
     (`editor.tokenColorCustomizations.textMateRules`)。
     加えて **invalid（グレー）が見えなかった真因**は
     `Root.skipBlock` が `module` / `endmodule` を塗っていなかったこと。
  テスト **663 件合格**、`dotnet build` 0 エラー。
  詳細は下の「Minimum File Open のちらつき (確定)」
  「caret / 選択 / expand は item 単位 (確定)」
  「TextMate は parser のパレットに揃える (確定)」。
- 直前: **instance 表示 / instance の parsedDocument / block 折り畳み**（3 件完了）。
  1. **instance node の Detail が instance 名の二重表示**だったのを
     **module 名**に修正（`u_mid  u_mid` → `u_mid  mid`）。
  2. **instance をクリックしたら、その key で parse**し、**他の block を
     グレーアウト**するようにした（`Inactivated` → semantic token `inactive`）。
  3. **block 指定での折り畳み**は**既に効いていた**（parser が `AppendBlock`
     で block 範囲を積んでいる）。ただし**重複した fold 範囲**が出ていたので
     重複除去を追加。
  テスト **660 件合格**、`dotnet build` 0 エラー。
  詳細は下の「instance 表示 / parsedDocument / 折り畳み (確定)」。
- 直前: **メニュー 2 件 + parse log のリアルタイム化**。
  1. **Remove from Workspace** を Project ノードの右クリックに追加。ホストが
     `workspace.updateWorkspaceFolders` で外す（**ディスクは触らない**）。
  2. 右クリックメニューの**行間が広すぎる**のを修正。原因は**行間ではなく
     group の数**（VS Code は group ごとに区切り線＋余白を描く）。7 → 4 に集約。
  3. **SystemVerilog Parse Log が完了時にドバっと出る**のを修正。原因は
     **thread pool の枯渇**（`Task.Run` + `await Task.Delay` は parse 中に
     ワーカーを取れず flush できない）。**専用スレッド**に変更。
     実測: 最大空白 **2091 ms → 147 ms**。
  テスト **651 件合格**、`dotnet build` 0 エラー。
  詳細は下の「メニュー: Remove from Workspace / group 集約」
  「parse log は専用スレッドで回す (確定)」。
- 直前: **Module Instance をクリック→編集したときに子が出ないのを修正**。
  **原因は 2 つ**:
  1. **サーバ**: listing は「既にある parse 結果」から答える（expand を即答にする
     ため）ので、編集後も **instance node のキャッシュが古いまま**だった。
     `didChange` が push する前に、その file が宣言する block の instance node を
      **re-parse する**ようにした（`RefreshInstanceLevels`）。
  2. **クライアント**: `refreshTree()` が `fire(undefined)` = **root だけ**を
     invalidate していた。展開済みの node は再取得されない。
     **展開済み node を覚えて個別に fire** するようにした。
  テスト **643 件合格**、`dotnet build` 0 エラー。
  詳細は下の「クリック→編集で子が出ない (確定)」。
- 直前: **TextMate の軽量 grammar を最初の層として追加**（キーワードとコメントだけ）。
  semantic token は**サーバ往復が要る**ので、ファイルを開いた瞬間は無色だった。
  VS Code は semantic token を TextMate の**上に**描くので、
  `syntaxes/*.tmLanguage.json` が下敷きになり、parser の答えが来た時点で
  同じ語が権威的な色に置き換わる。**識別子は色付けしない**（net か register かは
  text から決まらない = 推測すると画面で色が変わる）。
  `language-configuration.json` も登録（`Ctrl+/` と括弧整合のため）。
  テスト **637 件合格**、`dotnet build` 0 エラー。
  詳細は下の「強調表示は 2 層 (確定)」。
- 直前: **SampleRtl/ParseTest に parse test 用 RTL を追加**（~100 module）。
  generate（for / if）、interface（module instance 入り）、package / class /
  program、FSM、memory、DSP、peripheral、`specify` / `defparam` / 属性 / assertion
  などを網羅。**エラー 0 件**で parse できることを実測で確認済み。
  テスト **630 件合格**、`dotnet build` 0 エラー。
  詳細は下の「ParseTest は parse の入力 (確定)」と
  `SampleRtl/ParseTest/README.md`。
- 直前: **Wrapper がフォームを足せるようにした（入力部品つき）**。
  1. `UiNode` に **`UiInput`**（label / value / readOnly / multiLine / enabled /
     placeholder）を追加。**編集可能な部品が無かった**ので、フォームは表示専用だった。
     `UiEvent` の `input` + `value` を再利用（**イベント型は増やしていない**）。
  2. `LspServerOptions.FormFactory` を追加。**組み込みフォームに該当しない名前**だけが
     Wrapper に渡り、返ってきた `IUiController` は**既存のセッション / イベント配送 /
     終了処理にそのまま登録**される。
  3. `UiFormRequest`（**公開型**）で folder / project root / 引数を渡す。**file は null 可**。
  テスト **630 件合格**、`dotnet build` 0 エラー。
  詳細は下の「フォームは Wrapper が足せる (確定)」「入力部品は UiInput 1 つ (確定)」。
- 直前: **Project Node を常に出す + expand を 2 段階にした**。
  1. 単一 folder の workspace では top level が**そのフォルダの中身**になり、
     Project Node が出ていなかった（複数 folder の時だけ出ていた）。
     `BuildRootNodes` を切り出し、**root が 1 つでも必ず project node を出す**。
  2. RTL Hierarchy の expand が**長い parse を待って**何も起きないように見えていた。
     listing は**既にある parse 結果から即答**し、parse は後から走らせて
     `rtl/hierarchyInvalidated` で押し直す。
  テスト **604 件合格**、`dotnet build` 0 エラー。
  詳細は下の「Project Node は常に出す (確定)」
  「expand は即答して parse は後から (確定)」。
- 直前: **`ReparseRequested` を導入し、re-parse は要求された item だけを回す**。
  `VerilogItem` にフラグと **file への弱参照 (`SourceItem`)** を持たせ、
  `SetText` が file と配下の全 item に伝搬する。全設計 walk
  (`WalkAllHierarchiesToLeaves`) は `IsInstanceTreeCurrent`
  (「この file は現在のテキストで末端まで歩いた」印) が立っている file を飛ばす。
  **伝搬は完全にはできない**ので、RTL Hierarchy の右クリックに
  **Parse All Items** を足し、その pass だけフラグを無視する
  (`IgnoreReparseRequest` は AsyncLocal)。テスト **599 件合格**、
  `dotnet build` 0 エラー。詳細は下の「re-parse は要求された item だけ (確定)」。
- 直前: **フォルダノードの Add が親フォルダに作っていたのを修正**。
  `NavigateNodeMenuContext.DirPath`（= その行が作用するディレクトリ）を
  **全ノードで `Path.GetDirectoryName(fsPath)`** にしていたため、フォルダでも
  **親**が入っていた。`folder` / `project` ノードは **`fsPath` 自身**を返す
  `ResolveMenuDirPath` を追加（`LspHandler.HierarchyMenu.cs` の 2 箇所 +
  `LspHandler.Ui.cs`）。file / instance は従来どおり親。
  テスト **586 件合格**、`dotnet build` 0 エラー。
  詳細は下の「Add はフォルダの中に作る (確定)」。
- 直前: **include が workspace root を跨ぐのを止めた + `hasChildren` の未パース扱い**。
  1. `ResolveIncludeSourceFile` が **project が持つ全 root** を舐めていたため、
     `B/b.sv` の `` `include "defs.vh" `` が **`A/defs.vh` を拾っていた**
     （1 project が複数 root を持つ multi-root workspace で発生）。
     パース中だけ**起点ファイルの root** に限定（`AsyncLocal`）。
  2. ついでに **`hasChildren` が未パースを「子なし」と答えていた**のを修正。
     展開矢印が消えて、その階層を開けなくなる。
  テスト **582 件合格**（既知のフレーキー
  `ExpandBeforeBackgroundParseFinishes_ShowsInstances` も解消）、
  `dotnet build` 0 エラー。
  詳細は下の「include は起点ファイルの root 内だけ」「未パースは子なしではない」。
- 直前: **module instance クリックでも reparse が走るようにした（クライアント）**。
  `onDidChangeSelection` **だけ**では module instance を取りこぼす。
  ファイルノードは**葉**なのでクリックで選択が変わり発火するが、instance は
  **子を持つ**ので VS Code は**展開**し、選択が変わらないことがある。
  `TreeItem.command` も expandable ノードでは実行されない。
  `onDidExpandElement` を追加し、両方から**同じ `revealAndReparse`** を呼ぶ。
  テスト **580 件合格**、`dotnet build` 0 エラー。
  詳細は下の「クリックは selection と expand の両方で拾う (確定)」。
- 直前: **Simulation Setup の `unresolved` を解消（2 パス目を追加）**。
  `ParsedDocument.UnfoundModules` は**パース時に記録され、後で解決されても
  消えない**（新しい parse 結果だけが置き換える）。依存より先にパースされた
  ファイルは「unfound module」を**セッション中ずっと**報告し続け、
  Simulation Setup がそれをそのまま表示していた。`WalkAllHierarchiesToLeaves` の
  最後に **`ReparseUnresolved`**（unfound を持つファイルを `Rebuild`）を追加。
  実測: 修正なしで `top.sv still reports unfound: [mid]`、修正ありで 0 件。
  テスト **579 件合格**、`dotnet build` 0 エラー。
  詳細は下の「Simulation Setup の unresolved は 2 パス目で消す (確定)」。
- 直前: **`WalkBelow` に循環検出を入れた（`WalkBelow` の再帰でハングする件）**。
  再帰インスタンス（`module a; a u_a(); endmodule`）や循環（`m0→m1→m0`）では
  **インスタンスツリーが無限**なので、深さ優先の walk が返らない。
  スタックが尽きれば **Stack overflow でプロセスが落ちる**（ガードを外すと実際に
  落ちることを確認済み）。修正は**現在のパス上の identity 集合**
  （`IVerilogTreeNode.InstanceKey` = path + module + overrides）で、
  **同じ identity が祖先に居たら降りない**。兄弟の重複インスタンスは通る。
  テスト **577 件合格**、`dotnet build` 0 エラー。
  詳細は下の「walk はパス上の循環で止める (確定)」。
- 直前: **インスタンスパースの key 単位キャッシュを読むようにした（重大）**。
  `instanceParsedDocuments` は**書かれていたが読まれていなかった** —
  `ParseInstanceNode` が毎回 `ParseInstanceAsync` を呼び、同じ内容をノードごとに
  再パースしていた。rtleditor の設計（`ParsedDocument.KeyGenerator` =
  path + module + overrides 単位で 1 つ）を復元。実測: ファンアウト 4×4 の
  84 ノードで **84 回 → 3 回**（キー数）。キャッシュを外すと **108 回**に戻る。
  テスト **573 件合格**、`dotnet build` 0 エラー。
  詳細は下の「インスタンスパースは key 単位でキャッシュする (確定)」。
- 直前: **背景 walk のキャンセルをキー単位にした（`cancelKey`）**。
  従来は CTS が**グローバル 1 本**で、**無関係な部分木の walk 同士が殺し合って**
  いた。実測: `a0→…→a149` の walk 中に `b0→…→b149` の walk を始めると
  **A が中断され a149 が未パースのまま**（`A finished = False`）。
  `Dictionary<string, CTS> _hierarchyWalkCancellations` に変え、**同じキーだけ**
  が互いを打ち消す。既定キーは root URI（= 1 ファイル 1 walk）。
  同一キーでの打ち消し（クリック連打を安くする挙動）は**維持**。
  テスト **569 件合格**、`dotnet build` 0 エラー。
  詳細は下の「背景 walk のキャンセルはキー単位 (確定)」。
- 直前: **入れ子 build の上限を導入（スタックオーバーフロー修正）**。
  ガードを「並列パスのワーカー内だけ」に限定していたのが誤りだった。
  **Simulation Setup の walk は並列パスではない**のでガードが効かず、
  `m0 → m1 → … → m200` の連鎖で **スタックオーバーフロー**（プロセスが落ちる）。
  `AsyncLocal<int> _nestedBuildDepth` で**深さ 1 段**まで許可し、それ以上は
  build しない形に変更。**並列パス限定をやめた**（`_inParallelPass` は削除）。
  Simulation Setup は**キャンセルされない**ことも実測で確認済み。
  テスト **565 件合格**、`dotnet build` 0 エラー。
  詳細は下の「入れ子 build は深さで制限する (確定)」。
- 直前: **ワークスペースのフル parse も並列化**（`ParseFiles` の 2 パスとも）。
  デッドロックを避けるための「入れ子 build 禁止」ガードは**並列パスのワーカー内
  だけ**に限定した（前景の遅延解決は従来どおり）。限定しないと
  `ExpandBeforeBackgroundParseFinishes_ShowsInstances` が落ちる — 展開は
  「top の子 = mid」を解決するために**入れ子 build が必要**だから。
  テスト **561 件合格**（3 回連続で安定）、`dotnet build` 0 エラー。
  詳細は下の「フル parse の並列化とガードの適用範囲 (確定)」。
- 直前: **並列 parse のデッドロックを「入れ子 build の禁止」で解決**。
  前回は参照走査を表引きに変えて index pass のデッドロックを直したが、**フル
  parse の並列化は同じ理由でデッドロックする**ことを実測で確認した（index pass
  後に 2 スレッドでフル parse → 15s タイムアウト）。原因は
  **`FindRootNamedElement` → `ParsedDocument` getter → `EnsureBuilt`** が
  index-only ファイルを build する副作用。**名前空間引きの遅延 build は残したまま**
  `AsyncLocal<InMemoryFile?>` で「build 中は別ファイルを build しない」ガードを
  入れて解決（実験で 175ms に短縮）。詳細は下の
  「並列 parse は入れ子 build を禁じて解決 (確定)」。テスト **554 件合格**、
  `dotnet build` 0 エラー。
- 直前: **LoadParse の並列化がデッドロックしていたのを修正**。
  初期インデックス走査を `Parallel.For` にした直後、**2 ファイルでも**止まった
  （`dotnet test` が 1400s で終わらない）。原因は **build が自分自身を再入**して
  いたこと: `BuildSymbols` の末尾の参照走査が `FindDeclarationByName` を呼び、
  それが `EnsureBuilt` を通る。index parse は `EnsureBuilt` から見て「built」では
  ないので、**index parse の内側から 2 回目のフル parse が走った**。フル parse は
  名前空間越しに他ファイルの `ParsedDocument` getter を叩き、それが相手を build
  するので、**互いを instantiate する 2 ファイルが ABBA デッドロック**した。
  修正は走査を**表だけ見る** `FindDeclarationInTable` に変えること（+1 行）。
  詳細は下の「LoadParse の並列化は build の再入でデッドロックした (確定)」。
  テスト **549 件合格**、`dotnet build` 0 エラー。
- 直前: **parse log を `LogOutputChannel` に変えた**（`{ log: true }`）。
  素の `createOutputChannel` は **ANSI を解釈しない**ので、SGR コードが
  そのまま `?[38;5;203m` のように出ていた。色は **severity**（trace / debug /
  info / warning / error）で付くので、6 つの semantic token を 5 段階へ畳んだ
  （`success` は `info`。VS Code に success severity は無い）。
  エスケープコードは**全廃**。テスト **542 件合格**。
- 直前: **parse log の Output チャンネルを activation 時に作る**ようにした。
  `createOutputChannel` が遅延だったため **Output のドロップダウンに
  `SystemVerilog Parse Log` が出ていなかった**（VS Code は存在するチャンネルしか
  一覧に出さない）。`start()` を activation で呼んでチャンネルを作り、push は
  `initialize` 後に `onClientReady()` で ON にする（activation が LSP セッションを
  強制しないように分けた）。
- 直前: **Simulation Setup 行が「階層を末端まで parse してから」集める**ように
  なった。`BuildSimulationSetupText` が `WalkAllHierarchiesToLeaves` を
  **同期で**呼び、全 project の instance ツリーを葉まで parse してから
  `SimulationSetup.Create` を走らせる。**menu を開くだけでは走らない**
  （`ResolveHierarchyMenuFile` は walk しない）。テスト **540 件合格**、
  `dotnet build` 0 エラー。詳細は下の「Simulation Setup は末端まで parse する」。
- 直前: **`Snippets.AutoConnect` と `Snippets.ConnectionCheck` を `UiForm` の
  実装へ移行した**。行の規則は `UiSelectionModel`（UI なし）、行の見た目と
  キーボードは `UiSelectionView`（= `UiForm` を作る）、`UiSelectionFormController`
  は `UiSelectionForm`（データ記述）をそれへ**適合させるだけ**の薄い層になった。
  `AutoConnectFormController` / `ConnectionCheckFormController` は
  **自分で `UiForm` を組む**（`UiSelectionForm` を経由しない）。
  id 文字列の解析はもう無い（ハンドラが行 index を閉じ込める）。
  wire の id（`select:1` / `accept:1` / `apply` / `cancel`）は**維持**。
  詳細は下の「Snippet のフォームは UiForm を直接組む (確定)」。
- 直前: **`SystemVerilogCore.Ui` に保持型の UI フレームワークを追加**
  （`UiForm` / `UiItem` / `UiLabel` / `UiButtonItem` / `UiPanel` / `UiSeparator`）。
  `UiForm.Contents` に item を足すと UI になり、item の `Clicked` / `KeyPressed`
  が挙動になる。**`UiNode` は不変の wire 契約のまま**（フレームワークは
  その上に載り、4 種類しか emit しない）。最初の移行先は `MessageListController`。
  詳細は下の「UI フレームワークは保持型 + wire 型の 2 層」。
- 直前: **Snippet のフォーム行をパーサの色付きラベルで描けるようにした**。
  `UiText.Tone`（= `VerilogColorType` を再利用）を追加し、
  `VerilogLabelUi.ToUi()` が `VerilogLabel` を **run ごとの `UiText` の横並び
  `UiStack`** に射影する。新しいノード型は増やしていない。port 行が
  `input [7:0] DATA_I ( aa ) → bb` を editor と同じ色で出す（**値と候補も
  色付き**、`UiSelectionRow.ValueTone`）。色は **サーバが送る表**
  （`rtl/theme` / `rtl/ui/open` の `tones`）から引く。テスト **484 件合格**、
  `dotnet build` 0 エラー。詳細は下の「フォーム行はパーサのラベルで色付け (確定)」。
- 直前: **Hierarchy クリック時の子ノード表示を高速化（2 段階パース）**。
  クリック（`rtl/reparse`）が **① 1 つ下のレベルをその場で parse して push** し、
  その後に **② 全要素（末端まで）の背景パース** を走らせる。① が要求スレッドで
  走るので、クライアントの `rtl/hierarchy` は **② の後ろに並ばない**。
  ② は毎リクエストで **降りる**（`BeginForegroundHierarchy`）ので、
  **不公平なツリーセマフォを取り直さない**。新しいクリックは ② を **parse の
  途中で** キャンセルする（`CurrentWalkToken` は AsyncLocal）。テスト **472 件合格**、
  `dotnet build` 0 エラー。詳細は下の「Hierarchy クリックは 2 段階 (確定)」。
- 直前: **最小ファイル open モードを追加**（`systemverilogLsp.minimalFileOpen`、
  既定 OFF）。RTL Hierarchy で別ファイルを開くと**前のエディタを閉じる**ので
  tab が溜まらない。閉じるのは **VS Code 側だけ**で、`didClose` を送らないため
  **LSP のキャッシュ・診断・階層の子は維持**される。未保存のファイルは閉じない。
  テスト **468 件合格**、`dotnet build` 0 エラー。
  詳細は下の「最小ファイル open モード (確定)」。
- 直前: **portgroup コメントの字下げを 2 経路で揃えた**。補完
  （`SnippetBuilder`）は `indent`、autoFormat（`CreateString`）は `memberIndent`
  を使っており、autoFormat だけ 1 タブ深かった。**3 つの `CreateString` を
  `indent` に揃えた**（コメントは接続リスト全体に掛かるので `);` と同じ深さ）。
  テスト **467 件合格**、`dotnet build` 0 エラー。
  詳細は下の「portgroup コメントは文の字下げ (確定)」。
- 直前: **popup を hover 一本に統合（引数 hint を色付きで hover に載せた）**。
  port 説明（`input [7:0] DATA_I`）がモノクロだったのは、標準の
  `textDocument/signatureHelp` の `SignatureInformation.label` が**プレーンテキスト**
  だから（palette run を運べない）。同じデータを **hover**（inline HTML）に載せ、
  クライアントの `registerSignatureHelpProvider` を削除した。**popup は 1 つ**になり、
  奪い合いも無くなった。テスト **464 件合格**、`dotnet build` 0 エラー。
  詳細は下の「引数 hint は hover に統合 (確定)」。
- 直前: **hover のエラー二重表示と、popup の奪い合いを解消**。
  1. **二重表示**: VS Code は publishDiagnostics を hover widget の中に
     自動で描く。そこへ hint のメッセージを足していたので 2 部出ていた
     （`(verilog/...)` は診断の `code`）。`HintContentReader.ToMarkdown` は
     **ラベルだけ**を返し、クライアントは `diag.code` を写さない。
  2. **popup が消える**: hover と signature help は**同じ領域で後に要求した方が勝つ**。
     signature help はサーバ往復で遅いので hover の上に被さっていた。
     テスト **463 件合格**、`dotnet build` 0 エラー。
     詳細は下の「MouseOver popup は hint content から作る」。
- 直前: **autoConnect を port 行から繰り返すと字下げが深くなるのを修正**。
  字下げを caret の行から取っていた（caret は port 行＝1 段深い）ため、
  accept のたびに 1 段ずつ深くなっていた。インスタンスの先頭行から取るように
  して冪等にした。あわせて **caret を診断の上に置いた時も hover popup を出す**
  （`editor.action.showHover` を **350ms の debounce** 付きで。即時に呼ぶと
  移動のたびに閉じて開き直してチカチカする）。詳細は下の
  「autoConnect の字下げはインスタンスから取る」と「caret 移動でも hover を出す」。
- 直前: **autoFormat の named port / parameter override を 1 タブ字下げした**。
  `ModuleInstantiation.CreateString(indent)` が `indent` だけを使っていたため、
  Insert Module Instance（`indent + "\t"`）と食い違っていた。
  `ProgramInstantiation` / `InterfaceInstance` も同じ形に揃えた。
  詳細は下の「インスタンスの整形は 1 タブ深く (確定)」。
- 直前: **Messages の行から診断コードを外し、折り返しをやめて横スクロールにした**。
  あわせて hover の `type:` / `bit width:` 行を削除（ラベルと重複していた）。
  詳細は下の「Messages は 1 カラム・折り返さない」と
  「MouseOver popup は hint content から作る」。
- 直前: **hover を inline HTML 一本にした（fence / TextMate grammar を廃止）**。
  サーバ・クライアント・`package.json`・生成スクリプト・README まで一掃。
  詳細は下の「hover は inline HTML 一本 (完了)」と `memory/history/archive-02.md`。
- 直前: **改行コードは LF に統一する規約を `.agents/overview.md` に追加**。
  前回 `replace_in_file` が失敗した原因は CRLF / LF 混在だった。
  `core.autocrlf=false` なので書いた改行がそのままコミットされる。
  確認は `git ls-files --eol <path>`、修正は `tools/LineEndings`。
- 直前: **port popup の port 名に色を付けた**（fence 時代の話）。
  popup の中身は `Port.GetLabel()`（run に Keyword / Number / Net を持つ）だが、
  fence + TextMate grammar はテキストから色を再導出するため
  **port 名だけ判別できず無色**だった。宣言形にマッチして末尾を capture する
  `#port-label` を追加した（**現在は inline HTML なのでこの rule は無い**）。
- 直前: **named port connection の `AAA` に hover すると port 宣言を出す**。
  `.AAA` はシンボルではないため要素表で解決できず null だった。
  `ModuleInstantiation.GetPopupElementAt(IndexReference)` を追加し、
  `ParsedDocument.GetPortConnectionAt` 経由で `GetHintContent` から使う。
  詳細は下の「named port connection の port 宣言 popup」。
- 直前: **既存 `( )` に caret を移した時の popup を修正（クライアント）**。
  server 側は正常だったので、`extension.js` に caret 移動で
  `editor.action.triggerParameterHints` を実行する listener を追加した。
  詳細は下の「既存の `( )` に caret を移した時の popup」。
- 直前: **module instance の ordered port connection の hint を修正**。
  `while (!word.Eof && ...)` の条件で EOF を除外していたため、本体先頭の
  EOF hint が**決して発火せず**、位置接続は**全位置で popup が出なかった**
  （named 接続は別関数なので正常だった）。
  詳細は下の「module instance の port connection hint」。
- 直前: **task enable の引数 hint を修正**。function は
  `ListOfArguments`、**task は `TaskEnable.parseCreate` の別ループ**で、
  そちらは `,` の EOF 判定の順序が逆だったため**引数 2 個目以降が全て出なかった**。
  詳細は下の「task enable の引数 hint は別ループ」。
- 直前: **partial parse に caret までのテキストを渡すよう修正**。
  `f(1,` の hint が `alpha`（本来 `beta`）になる問題の原因は **部分 parse に
  渡すテキストの切り方**だった（`CandidateStartIndex` = 最後のトークンの先頭で
  切っていたため、`(` や `,` が落ちていた）。**popup / 補完は partial parse 方式の
  まま**。詳細は下の「部分 parse には caret までを渡す」。
- 直前: **MouseOver の popup を `ParsedDocument.GetHintContent` から作る**。
  `textDocument/hover` は symbol table だけを見ていたので、**位置のメッセージが
  出ていなかった**。hint 経路 (行の簡易部分 parse) に切り替え、位置の
  メッセージ + 宣言ラベルを返す。詳細は下の
  「MouseOver popup は hint content から作る」。
- 直前: **`RegisterNameSpace` のロックがファイル呼び出しを跨いでいたのを修正**。
  `// @project` instance を含むファイルを編集すると**色が消え、RTL Hierarchy の
  子ノードも消える**、そして **`Register` の `EnterWriteLock` でデッドロックする**
  という 2 つの報告は**同一の原因**。詳細は下の
  「名前空間のロックはファイル呼び出しを跨がない」。
- 直前: **編集で instance を足したら RTL Hierarchy を自動 push**。
  `didChange` は re-parse するのに何も通知していなかった（クリックか保存まで
  ツリーが古いまま）。re-parse 前後の **instance 列の指紋**を比べ、変わった時だけ
  `rtl/hierarchyInvalidated` を push する。詳細は下の
  「編集で instance が変わったら自動 push」。
- 直前: **RTL Hierarchy の初回読み込みを高速化**。初回は LoadParse で
  building block のインデックスだけ作り、Instance は展開しない。クリックで
  EditParse（1 階層）→ 背景で HierarchyParse（下方すべて、多重起動しない）。
  詳細は下の「RTL Hierarchy の段階パース」。
- 直前: **パーサの重複の段階 A と C を完了**。A は 2 つ目のパーサ
  `LightweightParser` (640 行) の削除、C は参照の名前引き直しの廃止
  (`textDocument/references` と `ConnectionCheck` が同じデータ源になった)。
  詳細は下の「パーサの重複を解消した」。
  `dotnet build` 0 エラー、テスト **422 件合格**。
- 残りは **段階 B** (`ISystemVerilog*` 系 6 interface の Core への統合)。
  テストのシンボル注入フックの設計をやり直す必要がある。
- 直前: RtlEditor2 を破棄した前提で interface を棚卸しし、12 個削除。
  詳細は下の「インターフェースは…」。
- 進行中: **Cadence SKILL 対応**。`SystemVerilogCore/Skill/` に
  Lexer と Parser を新設した (補完はまだ入れていない)。
  設計と現状は **`memory/skill_support.md`**。

## 応答性の 7 件 (確定)

### 1. `rtl/reparse` の parse を背景化

- **要件**: 大きなファイルの parse 中も他の要求が応答すること。
- **修正前**: Phase 1 / Phase 2 は背景化済みだったが、**`Rebuild` /
  `ForceRebuildAsInstance` 自体は要求スレッドで走っていた**ので、その間
  メッセージループが止まっていた。
- **修正**: `Task.Run` に移し、応答は **「受理した」ことだけ**を返す。
  **診断・`semanticTokens/refresh`・`hierarchyInvalidated`（foldRanges 込み）は
  parse 完了後に push**。`parseKey` はこの応答では null（parse 前なので存在しない）。
- **通知 sender の無いホスト（テスト）は待つ**: 他に結果を知る手段が無いため。
  `NotificationSender != null` のときだけ `WaitForPendingReparses` 用に登録する。
- **罠（実測）**: **同一文書の reparse が重なると色 span が壊れる**。parse は
  `Colors` / `FoldRegions` に **append** するので、2 本同時だと前の span が残り、
  **fold 範囲が重複**した（`[0, 6]` が `[0, 0, 6, 6]`）。`ReparseLockFor(uri)` で
  **文書単位**に直列化（別ファイルは並列のまま）。
- テスト: `WatchedFileAndReparseAsyncTests.AReparseOfALargeFile_DoesNotBlockOtherRequests`
  （**parse 実測時間の 1/4** を予算にする比率判定。固定 ms だとマシン速度に縛られる）。

### 2. `rtl/hierarchyInvalidated` は枝を名指しする

- **症状**: クリックした階層と下層を区別できず、どの push でも**展開済みの全ノード**を
  取り直していた。
- **修正**: payload に **`expandToken`**（子が揃ったノード）/
  **`parentExpandToken`**（子の集合が変わったノード）/ **`progress`** /
  **`foldRanges`** を追加。token は**ツリー自身の addressing**（`ExpandToken`）なので
  クライアントは**不透明な値として比較するだけ**。
- **progress は 100ms で抑制、完了は抑制しない**（`ShouldPushProgress`）。抑制は
  **reason 単位**。完了を遅らせると「parse が終わってからやっと追いつく」に見える。
- **クライアントは 100ms バケットで合流**し、**token の Set** を持つ
  （最後の 1 個だけ残すと**別枝の更新を落とす**）。完了 push はバケットを
  **捨てて即座に**描く。
- **token の無い push は「全体」**（scan / save / project 変更）。「何も無い」ではない。
- **キャッシュの参照だけでは通知しない**: `NotifyItemPresentationChanged` は
  **アイテムが実際に変わった時だけ**呼ばれる（呼び出し元の責務）。push 側で
  「変わったか」を推測しない。

### 3. watched files は通知対象だけ

- **症状**: ファイル保存の通知で**全ルートを同期再走査**し、他の LSP 要求が待たされた。
- **修正**: `ReadChangedUris` で**名指しされた URI だけ**を `ApplyWatchedFileChange` に
  渡す（1 件 = stat + read）。**設定ファイル変更 / URI を特定できない通知**だけ
  `RescanAllWorkspaceProjects` に落ちる。
- **内容が同じなら push しない**（`AddOrUpdateFileIfChanged` 相当の判定）。エディタは
  未変更ファイルの保存も報告し、ビルドは同一出力を書き直し、touch は時刻だけ変える —
  どれも木に出ない。
- **削除は `RemoveUnlessOpen`**（open ロックの中で判定と削除を 1 区間に）。
- **`// @project` のため**: `TryLoadFileFromDisk` は **登録済みなら他 project の実体を
  そのまま返す**（再読込すると未保存バッファをディスク内容で上書きし、同じ path の
  2 個目を登録してしまう）。
- **テストの教訓**: 状態を見るテストでは**この要件を表現できない**（rescan も
  同一テキストなら entry を保つので観測値が変わらない）。**構造**で固定する
  （`TheWatchedFileHandler_DoesNotRescanTheWorkspaceUnconditionally`）。

### 4. walk の内訳ログ

- **要件**: parse 時間以外の遅延（ロック待ち / ツリー更新 / 通知）を計測したい。
- **修正**: `WalkTiming`（`BuildMs` / `LockWaitMs` / `NotifyMs` / `UnresolvedPassMs` /
  `TotalMs` / `Levels`）を `WalkBelowCore` で計測し、walk の最後に **parse log へ 1 行**。
  **parse の内側ではなく外側**を測る（parse 自体は既に自分の時間を出す）。
- 全体 walk は**並列**なので、加算は `Interlocked`。

### 5. フォームイベントの順序

- **症状**: 連続入力でサーバ処理・応答が前後し、**古い状態が後から反映**される。
- **修正（サーバ）**: `UiSession.EventLock` で**同一フォームのイベントだけ**直列化。
  グローバルロックにしない（別フォーム・他要求を待たせる）。
- **修正（クライアント）**: `uiView.js` の `onDidReceiveMessage` が **Promise チェーン**
  で 1 件ずつ処理。サーバが順序を守っても**描画**は応答順なので、クライアント側も要る。

### 6. Messages は active file に追従

- **要件**: messages は active file に限定し、表示中は対象ファイルの
  `publishDiagnostics` をきっかけに更新する。**ワークスペース全体を走査しない**。
  **ファイル切替前の応答で新しい表示を上書きしない**。
- **修正（サーバ）**: active scope は `FindFileByUri` の**1 ヒット**で答える
  （全 project × 全 file の走査をやめた）。
- **修正（クライアント）**: `MessageViewProvider.onDiagnosticsPublished(uri)` が
  **表示中のファイルの時だけ** `refresh()`。`refresh()` は**要求時の uri / scope を
  覚え**、応答時に変わっていたら**捨てる**（generation だけでは、切替が作った新しい
  要求の応答が追い越される場合を拾えない）。

### 7. wrapper の manifest は wrapper の定義から

- **要件**: 利用する wrapper の定義から manifest を生成する共通手段を提供し、
  **wrapper 固有 ID の差分を作らなくてよくする**。
- **修正**: `LspManifestTools.RunHierarchyMenuManifest(path, write, registerHostRows)`
  を追加し、wrapper は `contribution.RegisterRows` を渡す。**コミットされる
  `package.json` は settings 無しで生成**（= 素のサーバの定義）なので、wrapper 固有の
  id はリポジトリに現れない。ユーザーのコピーはビルド時にその設定から書かれる。

## メニュー行の parse は選択ノードが範囲 (確定)

- **要件**: RTL Hierarchy のノードを右クリックして Parse All Items / Simulation Setup
  を実行した時、**選択した設計だけ**を処理する。ワークスペースの索引は使ってよいが、
  **全体のパース完了を待たない・無関係な枝を再パースしない**。古い経路や不正な選択は
  **画面と parse log に報告**し、**全体解析へフォールバックしない**。
  ホストが明示的に呼ぶ全体解析 API は従来どおり残す。
- **症状（実測）**: 選択ファイルを処理した後、無関係なファイルと未解決参照まで
  全体探索していた。20 階層 2 分岐の例で SimulationSetup が **30 秒以内に終わらない**。
- **原因 3 つ**:
  1. **行が全体解析を呼んでいた**。`AnalyzeHierarchyFor` は要求が 1 ノードを指して
     いても `WalkAllHierarchiesToLeaves`（全 project の全ファイル）を回していた。
  2. **walk に「もう降りた」記憶が無かった**。walk は**全ファイルを起点**にするので、
     diamond / fan-out を**起点の数だけ辿り直す**。parse は content cache で省けるが、
     **走査と builder 呼び出しは省けない**（これが 30 秒の正体）。
  3. **選択が解決できない時に全体解析へフォールバック**していた。
- **修正の骨格**:
  - `WalkHierarchyAt(file, instancePath, token, parseAllItems, out message)` …
    **選択ノードとその下だけ**。鎖が解決できなければ **-1 + 理由**。
  - `WalkAllHierarchiesToLeaves` は**全体**（ホストが明示的に呼ぶ API 用に残す）。
  - `_completedWalkContent`（キー = `ParsedDocument.KeyGenerator`）で
    **完了済み部分木の降下を再利用**。`WalkBelow` が **bool** を返し、
    **循環 / 深さ上限 / キャンセルは記録しない**。
  - **無効化は 2 段**: 編集・ファイル増減で `InvalidateCompletedWalks()`、
    加えて**世代キー**（`CurrentTextGeneration`）で自己検証。片方だけだと
    取りこぼした経路で**古い「完了」を信じて変更箇所を飛ばす**。
  - 全体解析は**前景**なので開始時に `CancelHierarchyWalk()`（投機的な背景 walk を止める）。
- **スコープ walk が自分でやらなければならないこと（踏んだ罠 3 つ）**:
  1. **`EnsureProjectIndexed` を呼ぶ**。instantiation → 宣言ファイルの解決は
     `DefinitionNameSpace` を読むので、後から現れた依存は index されるまで見えない。
     ヘッダ走査だけで no-op なので安い（**本体は parse しない**）。
  2. **到達したファイルの plain parse を build する**。instance の parse は
     `InstancedBuildingBlock.File` に記録され、**ファイルの plain parse は別物**。
     全体 walk は全ファイルを訪れる副作用でこれを埋めていた。
  3. **そのファイル自身の第 1 レベルも build する**。collector は
     `file.FindInstanceItem(name)` で**ファイルノードの子**を引く（instance ノードの
     子ではない）。片方だけだと compile list が短くなる（`leaf.sv` が落ちた）。
  4. `ReparseUnresolved` は**到達したファイル集合だけ**に回す（`ReparseUnresolvedFiles`）。
     全体版は「未解決名を持つ全ファイル」を再 parse する＝選択外の仕事。
- **報告（ログだけでは足りない）**: `ReportParseAllItems` / `ReportSetupRefusal` が
  `Global.AppendLog` **と** `ShowUserMessage`（`window/showMessage`）の両方に出す。
  OutputChannel は開くまで見えないので、ログだけだと**行が無反応**に見える
  （「行のテキストは『読める場所』に出す」と同じ教訓）。
- **Simulation Setup の不完全さ**: `SimulationSetup.Create(..., out incomplete)` を追加。
  **不完全なら null を返す**（短いリストを成功として出さない）が、**理由は返す**
  （`IncompleteReasons`）。行はそれを出して「なぜ答えが無いか」を言う。
- **クライアントは判断しない**: `hierarchy.js` は `node.instancePathSegments` /
  `node.parentUri` を `rtl/hierarchyMenu` / `rtl/hierarchyMenuInvoke` に**転送するだけ**。
  何を parse するかはサーバが決める（`parse_architecture.md` の原則 1・3）。
- テスト: `ParseAllItemsScopeTests`（5 件、ハンドラ経由）
  - Parse All Items が**選択部分木だけ**を parse（無関係な枝は触らない）
  - **選択が解決できない時は報告して全体解析へ落ちない**
  - Simulation Setup も**選択部分木だけ**
  - 全体 walk の繰り返しが**完了済み部分木を再利用**する
  - **編集で再利用が無効化**される
  - `MaxEagerParseFiles = 0` で preparation を index 止まりにする（既定値だと
    準備が全ファイルを full parse してしまい、行のスコープが観測できない）
- **修正を戻すと落ちることを確認済み**: `LspHandler.HierarchyMenu.cs` を stash して
  戻すと 3 件失敗（`Expected: 0 / Actual: 1` = 無関係な枝が parse された）。

## 依存変更はインスタンス解析キャッシュまで届かせる (確定)

- **症状**: 依存ファイルを追加 / 変更 / 削除しても、RTL Hierarchy と Simulation Setup が
  **古い階層を返す**（未解決表示が残る、新しい依存が集まらない）。再起動すると直る。
- **原因は「2 つのキャッシュが別機構だったこと」**。階層の
  `IsInstanceTreeCurrent` は世代で失効し、`ReparseUnresolved` もあった。
  だが**インスタンス解析キャッシュ**（`GetInstancedParsedDocument`）は
  **キーが project + path + module + overrides でテキストを含まない**ため、
  **依存が変わったことを原理的に見られない**。
  さらに `RegisterItemTreeEntry` が**走査のたびに全ファイルのキャッシュを捨てて**いた
  （`RebuildItemTree` が全ファイルに呼ぶ）。これは**無効化が粗すぎる**方向で、
  無関係な通知でも全部捨てる＝「正確な無効化」の逆。
- **修正（正確な無効化）**:
  - `InstanceParseEntry { Document, Generation }` にし、
    `RegisterInstanceParsedDocument` が**その時点の `TextChangeGeneration`** を刻む。
  - `GetInstancedParsedDocument` は**世代が古いエントリをミスとして落とす**
    （読んだときに削除する。残すと読めない行が増えるだけ）。
  - `RegisterItemTreeEntry` から **`ClearInstanceParsedDocuments()` を削除**。
    失効は**変更そのもの**（`SetText` / file の増減が世代を進める）が起こす。
  - `IsInstanceParseCurrent` の刻印にも**世代**を足した（version は宣言側ファイルの
    テキストしか見ないので、依存変更は拾えない）。
- **世代は project 単位**（`InMemoryProject.TextChangeGeneration`）。project は
  名前空間の単位なので、その中だけが「編集で解決結果が変わりうる」範囲。
  `// @project` 越しは見えないが、それは既知の取りこぼしで安全側に倒れる。
- **標準 Simulation Setup と Wrapper の解析要求は同じ経路**（`AnalyzeHierarchyFor` →
  `AnalyzeHierarchy`）なので、キャッシュを直せば両方に効く。**経路を 2 つ作らない**。
- テスト: `DependencyInvalidationTests`（3 件、ハンドラ経由）
  - ファイル追加で**キャッシュが失効する**（`didChangeWatchedFiles` 経由）
  - **変更なしの通知ではキャッシュが残る**（＝全部捨てる実装を弾く。これを入れないと
    「毎回捨てる」でも上のテストが通ってしまう）
  - **Simulation Setup の行が後から足した依存を反映する**（再起動なし）
- **観測は `LiveInstanceParsedDocumentCountForTest`**（生きているエントリ数）。
  表の行数を数えると**遅延失効を反映しない**ので、古いエントリを「使える」と
  誤って報告する。**キーをテストで組み直すのも不可**（override の式を完全再現する
  必要があり、少し違うと誰も登録しないキーを assert することになる）。

## 開いているバッファは走査に勝つ (確定)

- **症状**: サーバの初期化中にファイルを開いて編集すると、**その編集が失われる**
  （ディスクの古い内容になる）。
- **原因は「確認」と「登録」が別ステップだったこと**:
  1. 走査が「この URI は開いていない」と確認する
  2. `didOpen` が未保存バッファを登録する
  3. 走査がディスクの内容を読み、**同じファイルを上書き**する
  バッファは `didClose` でしかディスクから読み直さないので、**ユーザーのテキストが消える**。
  読み取り直前に再確認する（以前の実装）は**窓を狭めるだけ**で閉じない。
- **修正**: `_openUrisLock` を追加し、**「開いているか」の判定と登録を 1 つの
  クリティカルセクション**にする。
  - 走査側は `RegisterUnlessOpen(uri, register)`（開いていれば何もしない）。
  - `didOpen` 側は `WithOpenUriRegistration(uri, register)`（URI を足して登録する）。
  - **ロックが順序を決める**ので、どちらが先でも**バッファが最後の書き手**になる。
  - **ファイル読み取りはロックの外**（I/O を跨ぐと走査全体が 1 ファイルに直列化される）。
- `_openUris` の読み書きはすべて `IsOpenUri` / `OpenUrisSnapshot` / `RemoveOpenUri`
  経由にした（生の `HashSet` を触らない）。
- テスト: `ReparseAndOpenBufferTests` の
  `TheWorkspaceScan_DoesNotOverwriteAnOpenBuffer` /
  `AnEditDuringPreparation_IsStillThereAfterwards`（**準備完了を待たずに**
  `didOpen` してから待つ。報告された順序そのもの）。

## 診断は置き換えるだけで空にしない (確定)

- **症状**: バックグラウンド再解析中に、**実際はエラーがあるのに「エラーなし」**が
  一瞬見える（Problems / Messages が空になる）。
- **原因**: `Rebuild` / `SetText` / instance parse の 3 経路が
  **新しい解析の前に `_diagnostics.Clear()`** していた。診断は**別スレッドから読まれる**
  （`publishDiagnostics`、Messages ペイン）ので、その間**空リスト＝きれいなファイル**
  と区別がつかない。
- **修正**: **クリアをやめる**。リストを変えるのは `SetDiagnostics` の
  **置き換えだけ**。新しい解析が来るまで**前回の診断が残る**（1 キーストローク前の
  テキストについての答えで、無いより正直）。
- `_parsedDocument` を消さないのと**同じ理由**（「結果なし」を公開しない）。
- テスト: `ReparseAndOpenBufferTests`
  `AReparse_KeepsThePreviousDiagnosticsUntilTheNewOnesLand`（`Rebuild` と `didChange`
  の両方で、診断が 0 にならないこと）。

## 解析の不完全さは 3 つの flag で報告する (確定)

- **症状**: Wrapper に返す `HierarchyAnalysisResult.WasTruncated` が**常に false**。
  打ち切りが起きても呼び出し元に伝わらない。
- **原因 2 つ**:
  1. `WasTruncated` は**宣言だけで一度も代入されていなかった**。
  2. **そもそも歩行に深さ上限が無かった**（`WalkBelow` は循環ガードだけ）ので、
     「打ち切られた」という事象が存在しなかった。
- **修正**:
  - `MaxWalkDepth = 512` を追加し、`WalkBelow` が深さで止まる。
  - 止まったら `LastWalkTruncated = true`（**歩行ごとに false に戻す**。
    前回の打ち切りが今回の完全な解析を汚さないように）。
  - `AnalyzeHierarchy` が `report.WasTruncated = LastWalkTruncated` に載せ、
    **Warning ログ**も出す。
  - **例外は握って部分結果を報告**（`AnalyzeHierarchyFor`）。ログに残し、
    `WasCancelled` / `WasTruncated` を引き継いだレポートを返す。
    **空の成功にしない**のが要点。
  - ログ行に `CANCELLED` / `TRUNCATED at the depth cap` を足し、
    どちらかなら **Warning** にする。
- **3 つの flag は別の事実**: `WasCancelled`（止められた）/
  `WasTruncated`（深さ上限）/ 例外（失敗）。ホストが区別できないと
  ユーザーに何も言えない。
- **テストで分かった重要な制約**: **500 段の設計はテストで作れない**。
  パーサ自身が 1 段ごとに再帰する（`ModuleInstantiation.ParseAsync` →
  `ParseEngine.ParseInstanceAsync`）ので、**歩行の上限に届く前に parse で
  スタックオーバーフロー**する（実際にテストホストが落ちた）。
  よって深さ上限は「**インスタンス解析がキャッシュ済みのときの歩行**」の
  ための backstop であり、深い設計を作って到達させることはできない。
- テスト: `HierarchyAnalysisCompletenessTests`（3 件）
  - 完全な歩行は **truncated でも cancelled でもない**（逆方向。無条件に true に
    する実装を弾く）
  - レポートが `LastWalkTruncated` を載せている（ソース検査。上記の理由で
    振る舞いでは到達できない）
  - ホスト向け `HierarchyAnalysisResult` に載る（完全な設計で false）
- **既知のフレーキー（今回の退行ではない）**: フルスイートで
  `WorkspaceHierarchyTests.ExpandBeforeBackgroundParseFinishes_ShowsInstances` /
  `CrossProjectInstanceParseTests.CrossProjectInstance_KeepsParameterOverridesAfterAnEdit` /
  `RuleSetTests.RuleFile_AppliesToTheFilesBelowItsDirectory` が落ちることがある。
  **変更を退避した状態でも再現**することを確認済み（単独実行では合格）。

## 依存収集はパラメータ適用後の解析結果で行う (確定)

- **症状**: 同じ module を **parameter 違いで 2 回 instance** し、その module の
  中に **parameter で分岐する `generate if`** があると、**下方の instance を
  取り落とす**（片方の枝のファイルが compile list に無い）。
- **原因は「identity と読む解析結果の食い違い」**。`SearchHier` の identity は
  既に `ParsedDocument.KeyGenerator`（project + path + module + **overrides**）で、
  2 つの override は 2 回歩かれていた。**しかし歩くたびに読んでいたのは
  `file.VerilogParsedResult`** = **宣言既定値の parse**。よって
  `child #(.W(4))` も `child #(.W(8))` も **同じ（既定値の）parse** を読み、
  `W == 4` が選ぶ枝は**一度も読まれなかった**。
  identity を直した前回の修正（`eefd102`）は「2 回歩く」ことまでは直したが、
  **「各回で何を読むか」が残っていた**。
- **修正**: `ResolveParseFor(setup, file, block, overrides)` を追加し、4 段で解決:
  1. **override 無し** → file の parse（class / package / interface もここ）。
  2. **file 自身が instance の parse**（`plain.Key == KeyGenerator(...)`）→ それ。
  3. **instance キャッシュ** `GetInstancedParsedDocument(key)` → それ。
  4. **無ければその場で parse**（`CreateVerilogInstanceDocumentParser` +
     `ParseAsync`）し、**`RegisterInstanceParsedDocument(key)` に登録**。
- **4 が必要な理由**: キャッシュは「階層 walk が先に parse した」時にしか温まらない。
  contract には parser factory があるので、**コレクタが自分で作れる**。
  登録するのは、階層 listing と次の収集が**同じ結果を再利用**するため
  （`ParsedDocument.KeyGenerator` は parse キャッシュの同一性そのもの）。
  同期で回すのは、呼び出し元が既にブロッキングな menu 行だから
  （fire-and-forget だと「まだ無い結果」を読む）。
- **不完全なリストを成功として返さない（要件）**: `IncompleteReasons` /
  `Incomplete` を追加し、`Create` は **`setup.Incomplete` なら null を返す**。
  理由を記録するのは 3 つ:
  - **index parse しか無い**（`ParseMode == LoadParse`）。ヘッダで止まっているので
    body の instance は 1 つも読まれていない。「依存なし」と答えるのは嘘。
  - **parameter 適用後の parse が得られない**（factory が null / 例外 / 該当 block 無し）。
  - **深さ上限（`MaxSearchDepth`）に当たった**（`traversal.Truncated`）。
    parameter が毎段変わる再帰は循環ガードで止まらないので、ここが唯一の歯止め。
- **理由は ROOT setup に貯める**（`RootSetup ?? setup`）。参照先 project で見つかった
  理由でも compile list 全体が信用できないので、`Create` が見る 1 個に集める。
  ログにも `incomplete: <理由>` を出す（「なぜ答えが無いか」を追えるように）。
- **override の表示**は `Expression.ConstantValueString()`（キーと同じ表現）。
  例外は握って `?` にする（ログ行のために投げさせない）。
- テスト:
  - `SimulationSetupParameterSelectionTests`（3 件、**ハンドラ経由**）
    - 2 つの override で **両方の generate 枝**が集まる（既定値は W=8、1 つ目が W=4）
    - **逆方向**: `#(.W(4))` だけなら **既定値の枝は入らない**
      （「全枝を集める」実装を弾く。これを入れないと上のテストが通ってしまう）
    - **index parse だけなら setup を作らない**
      （`Assert.True(setup == null, ...)` で書く。**`Assert.Null` だと失敗時に
      xUnit が循環グラフを整形してスタックオーバーフローし、テストホストごと落ちる**）
  - `SimulationSetupWalkIdentityTests` に 2 件追加（プラグイン不要のソース検査）
    - `ResolveParseFor(` / `GetInstancedParsedDocument(key)` があり、
      `file.VerilogParsedResult` の直読みが**無い**こと
    - `Incomplete` と `if (setup.Incomplete) return null;` があること
- **修正を戻すと落ちることを確認済み**（`ResolveParseFor` を
  `file.VerilogParsedResult` に戻すと 3 件とも失敗）。
- **注意（既存のフレーキー）**: `CrossProjectInstanceParseTests
  .CrossProjectInstance_KeepsParameterOverridesAfterAnEdit` と
  `RuleSetTests.RuleFile_AppliesToTheFilesBelowItsDirectory` は
  **フルスイートの並列実行で落ちる**。**この修正を退避した状態でも再現**するので
  今回の退行ではない（単独実行では合格）。

## 直前: language server ホスト向け 4 要求を実装した (完了)

仕様は `memory/lsp_host_extension_design.md`。**`dotnet build` 0 エラー、
テスト 703 件合格（2 回連続で安定）**。

1. **パラメータ別依存の収集**。`SimulationSetup.SearchHier` の同一性キーが
   `project:file.Id:block` で **override を見ていなかった**ため、
   `child #(.W(4)) u_a()` と `child #(.W(8)) u_b()` が同じキーになり、
   2 つ目の枝が `Clean` で丸ごと skip されていた（**compile list が静かに短くなる**）。
   キーを `ParsedDocument.KeyGenerator` に揃え、`Clean` / `Path` の**両方**を
   直した。呼び出し元 5 か所に override を渡す。`MaxSearchDepth` の意味が
   重くなった（パラメータが毎段変わる再帰を循環と見なさなくなった）ので
   コメントで明示。
2. **simsetup 前の再解析の改善・公開**。`LspServerOptions.HierarchyAnalysis`
   （delegate）を追加し、**ホストは walk を書けない**（必要な型が internal）形で
   公開。標準 setup 行 / Parse All Items / ホスト行が**同じ 1 本の walk**を通る
   （`LspHandler.AnalyzeHierarchyFor`）。`ReparseUnresolved` は
   **収束するまで**回す（`MaxUnresolvedPasses = 4`）。`rtl/workspaceState` 通知も追加。
3. **プロジェクト設定の拡張口**。`LspServerOptions.ConfigureProjectSettings`
   （`Action` = 足すだけ）を `InMemorySystemVerilogCore` に置き、
   `InMemoryProject` の settings 生成時に**publish 前**に呼ぶ。
   `wrapper.settings.yaml` の `projectSettings:` から
   annotation 区切り文字と system task 名を宣言できる。
   **あわせて実バグ修正**: `PortAnnotation` / `CommentAnnotationItem` の
   `":"` 直書きを設定読みに（設定しても効かない箇所があった）。
4. **起動時のタイムアウト対策**。`initialize` は**能力だけ返す**。
   走査 / index / parse は専用スレッド（`StartWorkspacePreparation`）。
   準備は `WorkspacePreparationState` の状態機械で、要求は**拒否しない**
   （今あるデータで答え、`Ready` で push）。待つのは解析 API だけで
   **タイムアウト付き**（20 秒）。`didChange` は待ちを解除する。
   走査は**ファイルを読む直前に `_openUris` を再確認**（`didOpen` との競合対策）。

**テストの直し方（重要）**: `initialize` が走査を待たなくなったので、
`initialize` 直後に要求するテストは `WorkspacePreparationTestWait.WaitForPrepared`
で待つ。11 個のヘルパに追加した。**待たないと 17 件落ちる**。

## ドキュメントの置き場所 (確定)

- **Wrapper 側からの機能追加機構は `SystemVerilogLanguageServerWrapper/README.md`
  に書く**（`.agents/rules.md` §5 / `.agents/overview.md` のドキュメント表）。
  対象: `wrapper.settings.yaml` の各セクション、`IMenuContribution`、
  `FormFactory`、`HierarchyAnalysis`、`ConfigureProjectSettings`、および
  「Core / Server をどう使うか」の方針。
- 理由: 読み手が違う。`memory/` は**このリポジトリの作業者**（設計判断と経緯）、
  README は**wrapper を設定・拡張する人**。使い方を `memory/` にだけ書くと
  設定する人が読めない。
- 両方に書く場合は **README が正**、`memory/` は要約 + 参照。

## このリポジトリの現在地

- **RtlEditor2 から VS Code 拡張部だけを切り離したリポジトリ**。デスクトップ (Avalonia) エディタは含まない。
- 構成は 4 サブモジュール + テスト + 足場:
  - `SystemVerilogCore` (UI フリーなデータ / 規則 / パーサ)
  - `SystemVerilogLanguageServer` (基準経路。自前でデータを持たない)
  - `SystemVerilogLanguageServerWrapper` (拡張が起動するバイナリ。設定 + メニュー行 + 同一プロセスで LSP ループ)
  - `RtlEditorVscodeExtension` (plain JS。表示のみ)
  - `SystemVerilogLanguageServer.Tests` (**本リポジトリ内**、サブモジュールではない)
  - `SystemVerilogVSCodeExtension/` は `Console.WriteLine` のプレースホルダ (足場)
- **動く状態**: `dotnet build` は成功する (警告のみ)。拡張は F5 で起動し、wrapper を stdio で spawn する。
  直近の build 確認時に `MSB3027` / `MSB3021` が出たのは、起動中のサーバ / Visual Studio が
  DLL をロックしていたため。コードのエラーではない。
- **テスト**: `dotnet test SystemVerilogLanguageServer.Tests/...csproj` で **422 件合格**。
  実パーサを駆動する一部のテストは `CodeEditor2VerilogPlugin` (別リポジトリ) を必要とするため、
  `.csproj` の `PluginVerilogAvailable` で存在を検出し、無い場合はそのファイルを
  `<Compile Remove>` してビルドから外す (以前は 31 件の `CS0246` でビルド自体が失敗していた)。

## 設計方針 (確定・遵守)

- データ保持の基盤は **SystemVerilogCore**。`VerilogItem` が全 VerilogFile / Instance をツリー状に保持し、
  **Updater も SystemVerilogCore 内**にある。**スレッドフリー**にアクセスできること。
- アクセス経路は **SystemVerilogLanguageServer を基準**に設計する。
  **LSP は自前でデータ保持せず** SystemVerilogCore から取得する。
- 本リポジトリには**基準経路 (LSP) 側のホストしか無い**。デスクトップエディタ
  (`pluginVerilog → SystemVerilogCore`) は別リポジトリ。
- `RtlEditorVscodeExtension` は **SystemVerilogLanguageServer を介す**側。内部にツリー / parse 結果 /
  buffer の保持場所を持たない。
- 禁止: 拡張側に新しい判断ロジックを置く・サーバが決められることをクライアントで再実装する・
  データ層から `Dispatcher` / UI 型を参照する・サーバがファイルを直接書く。

### 名前空間の境界 (workspace = project)

- **project が名前空間の単位**。`DefinitionNameSpace` / `PackageNameSpace` /
  `UnitNameSpace` は 1 project 分の宣言しか持たない。
- **workspace folder ごとに別 project**。LSP は `InMemoryProject` を
  **workspace root をキー**に持つ (`GetOrCreateProjectForRoot`)。folder 名キーは
  同名 folder (`a/rtl`, `b/rtl`) で名前空間が融合するので**使わない**。
- 同名 module は複数 workspace で定義できる (衝突しない)。
- 別 workspace の宣言は**見えない**。`// @project <folder 名>` を書いた時だけ
  `IVerilogProject.ResolveProject` 経由で target project の名前空間を引く。
- `IVerilogNameSpaceFile.ProjectName` は **folder 名** (root path ではない)。
  `ParsedDocument.KeyGenerator` のキー先頭もこの名前。
- workspace 外のファイルは **rootless project** に落ちる (parse はされるが
  どの名前空間にも入らない)。workspace project に吸わせない。
- 詳細: `memory/history/archive-01.md`

### 部分 parse には caret までを渡す (確定)

- **方針**: **popup / 補完は partial parse 方式を維持する**。複雑な popup を
  足していく前提なので、ホスト側でテキストを数え直す方式にはしない
  （一度 `SignatureHelpProvider` に本文カウントを入れたが撤回した）。
- **症状**: function / task の引数を入力中の popup が**1 つ後の引数の説明**を出す。
  実測 `add3(1,` で `input beta` を期待したが `input alpha`。さらに
  **`add3(` と `add3(1` では何も出ない**。
- **原因は部分 parse に渡すテキストの切り方**。`CompletionContext` が
  `text[parseBlockIndex .. CandidateStartIndex)` を渡していた。`CandidateStartIndex`
  は**入力中の語の先頭**（候補が置換する範囲の開始）なので、引数リストの中では
  それが **`(` や `,` そのもの**になる。結果、パーサが受け取るテキストは:
  - 原文 `f(1,` → 渡るのは `f(1`（`,` が落ちる）
  - 原文 `f(`   → 渡るのは `f`（`(` が落ちる）
  **パーサの引数ループは正しく、どの引数かを知らされていなかった**。
- **修正**: 部分 parse の終端を `CandidateStartIndex` から **`index`（caret）** に
  変更。`CandidateStartIndex` は候補の置換範囲としてのみ使い続ける。
- 実測（alpha / beta / gamma）:
  - 修正前: `f(` → なし, `f(1` → なし, `f(1,` → alpha, `f(1, 2` → alpha,
    `f(1, 2,` → beta
  - 修正後: `f(` → alpha, `f(1` → alpha, `f(1,` → beta, `f(1, 2` → beta,
    `f(1, 2,` → gamma
- **影響範囲に注意**: これは**補完全体**の入力テキストを変える（候補の絞り込みは
  `CandidateWord` 側なので変わらない）。テスト 438 件で回帰なしを確認。
- テスト: `StandardLspFeatureTests.SignatureHelp_NamesTheArgumentBeingTyped`
  （5 ケース。`CompletionContext` の修正を戻すと 5 件とも落ちる）。
- **デバッグの勘所**: `Console.Error` はテスト出力に出ない。一時的に
  `Console.SetError(StringWriter)` で捕捉して `Assert.Fail` に載せると早い。
  また `IndexOf("f(")` は**宣言側**に当たるので、呼び出し位置は `LastIndexOf` で。

### hover は inline HTML 一本 (完了)

- **fence（TextMate grammar）を廃止**し、inline HTML 一本にした。grammar は
  テキストから色を再導出するので **port 名の net / register / variable を判別できない**
  （同じ語で、パーサが解決した結果でしか決まらない）。HTML は parser が記録した
  palette index をそのまま使うので全 run が正確。
- `HandleHover` は `VerilogLabelHtml.ToHtml(...)` を無条件で使う。
  `HintContentReader.ToMarkdown(content, labelBlock)` だけ。`html` フラグは無い。
- クライアントは `isHtmlHover` が `<span style="color:` を探し、
  **`supportHtml` のみ**を設定する（`isTrusted` は付けない）。
  `systemverilogLsp.hoverHtml` 設定・grammar エントリ・生成スクリプトは削除済み。
- **色が出る条件**（実機で確定）: `style` には **`color` だけ**を書き、
  **セミコロンで終える**。未対応プロパティを 1 つでも混ぜると `style` 属性ごと
  捨てられる（真因はこれだった）。wrapper 要素は付けない。CR を残さない。
  全 run を `WebUtility.HtmlEncode` する。
- 詳細（削除したファイル一覧・試して撤回した案・port 色の実測表・デバッグ手順）は
  **`memory/history/archive-02.md`**。
- **注意**: `replace_in_file` が**複数行ブロックで失敗**する現象が頻発したが、
  原因は**ファイル内の CRLF / LF 混在**だった（ツールの不具合ではない）。
  改行は LF に統一する（`.agents/overview.md` の「改行コード規約」）。
  確認は `git ls-files --eol <path>`（`w/lf` であること）、
  修正は `dotnet run --project tools/LineEndings -- <file>`。
  このリポジトリは `core.autocrlf=false` なので、書いた改行がそのまま残る。
- テスト: span は run ごとに切れるので、`[7:0]` のような語を比べるときは
  `LspHandlerEndToEndTests.PlainText(...)`（タグ除去）を通す。
- **`isTrusted` のリスクと対処**（付けない判断の根拠）:
  - 危険の本体は **LSP の乗っ取りではなく「開いたファイルの内容」**。
    ラベルには信号名・コメントが入る（`Port.cs` / `Net.cs`）ので、
    細工した `.sv` を開いて hover するだけで成立する。
  - LSP 乗っ取り経路は `isTrusted` とほぼ無関係（LSP は元々任意コード実行可能）。
  - **対処: `VerilogLabelHtml.ToHtml` が全テキストを `WebUtility.HtmlEncode`**。
    `style` の値は palette 由来の固定文字列でユーザー入力ではない。
  - テスト: `Hover_HtmlForm_EncodesFileContent`（`<img onerror>` / `&` / `"` / `'`）。
- **テスト**:
  - `Hover_LabelIsInlineHtml` / `Hover_HtmlForm_ColoursThePortNameFromThePalette`
    （`#569CD6` / `#FFC8C8`）/ `HoverHtml_IsDetectedFromTheMarkupOnly`
  - `WebviewScriptTests.Hover_SetsSupportHtmlOnlyForTheHtmlForm`

### named port connection の port 宣言 popup (確定)

- **要件**: `MOD u_mod(.AAA (BBB));` の **`AAA`** に hover したら、instantiate 先
  module の **port 宣言**を popup する。後から情報を足せる形にする。
- **症状（実測）**: `.AAA` は **null**、`BBB` は `int BBB` が出る。
  `.AAA` は**シンボルではない**（接続のラベル）ので要素表に何も無く、
  `getPopupTarget` が解決できていなかった。
- **API（要件どおり parsedDocument 内の instance object に持たせた）**:
  `ModuleInstantiation` / `ProgramInstantiation` / `UdpInstantiation` に
  - `GetPortReferenceAt(IndexReference)` … その位置に書かれた named port 参照
  - `ResolvePort(string portName)` … instantiate 先の `Port`（`// @project` 対応）
  - **`GetPopupElementAt(IndexReference)` … 位置 → popup する要素（`Port`）**
  を追加。`AppendLabel` はこの上に載せ替えた（**それまで呼び出し元が無かった**）。
- **`ParsedDocument.GetPortConnectionAt(int index)`** が
  `DocumentRegions` を辿って enclosing instance を探し、
  `GetPopupElementAt` に委譲する（nested scope も再帰）。
  `GetHintContent` は要素表より**先に**これを試す。
- **`Port` を返す**（描画済みラベルではなく）ので、direction / 型 / 幅 /
  コメント注釈など**後から情報を足せる**。実際 `input [7:0] AAA` が出る。
- **popup の中身は `Port.GetLabel()`**（実測で run を確認）:
  `input ` = Keyword / `7`,`0` = Number / `AAA` = Net。run の色が
  そのまま**元データ**で、ホストはそれを描くだけ。
- **色は inline HTML**（`VerilogLabelHtml.ToHtml`）で、run の palette index を
  そのまま `style` に埋める。fence 時代は port 名だけ判別できず
  `#port-label` という grammar rule で補っていたが、HTML 一本にして不要になった。
- **`BBB` 側は奪わない**: port 参照の範囲は**port 識別子だけ**なので、
  接続式は従来どおり自分の宣言（`bit width: 4`）に解決される。テストで固定。
- テスト: `Hover_NamedPortConnection_DescribesThePort`（`ParsedDocument.cs` の
  修正を戻すと落ちる）と
  `Hover_NamedPortConnection_ExpressionStillResolvesToItsOwnSignal`。

### 既存の `( )` に caret を移した時の popup (調査結果・server 側は正常)

- **報告**: `(` を打つと最初の候補 popup が出るが、**`( )` が最初から書いてあって
  その間に caret を移すと出ない**。
- **server 側は正常だった**（実測）。`u_child(  )` の各位置:

  | caret | 結果 |
  |---|---|
  | `(` の上 | null |
  | `(` の直後 / 空白上 / `)` の直前 | **alpha**（正しい） |
  | `)` の上 | **alpha**（正しい） |

  module ordered / function / task / named 接続の**4 経路すべて**で同じ。
  **`(` の上だけ null が正しい**（call の開始記号の上であり、引数リストの
  「中」ではない）。
- **したがって原因はクライアント側**。`extension.js` は
  `registerSignatureHelpProvider(selector, provider, '(', ',')` と
  **トリガ文字 `(` `,` のみ**を登録しており、`toSignatureHelp` は server の応答を
  そのまま `vscode.SignatureHelp` に写している（変換の欠落は無い）。
  つまり「`(` を打った時」以外は**クライアントが要求を出していない**。
- **修正（クライアント）**: `onDidChangeTextEditorSelection` で caret 移動を拾い、
  **`editor.action.triggerParameterHints`** を実行する。
  - トリガ文字入力時に VS Code が内部で走らせるのと**同じコマンド**なので、
    popup の表示 / 閉じる挙動 / 「結果なし」の扱いは VS Code のまま。
  - 発火条件: `isSignatureHelpDocument` かつ **1 個の collapsed caret**
    (`selections[0].isEmpty`) かつ `isInsideArgumentList`（同一行を後方走査して
    対応の取れた `(` があるか）。**ドラッグ選択では出さない**。
  - `isInsideArgumentList` は「要求を出すか」だけを決める**安いテキスト判定**で、
    何を出すかは server が決める。誤検知は null が返るだけ、取りこぼしは
    従来どおり（`(` `,` を打つまで出ない）なので、引数規則の二重実装にはならない。
  - 開き `(` が**同一行**にある時のみ。server の partial parse も caret の行を
    読むので、対応が取れている。
- **server 側の修正は不要だった**（一度 4 ファイルに EOF 判定の変更を入れたが、
  計測の結果すべて既存コードで正しく動いていたため**撤回**）。
- テスト: `WebviewScriptTests.SignatureHelp_IsReRequestedOnCaretMove`
  （listener / コマンド / `isEmpty` / `isInsideArgumentList` の存在を固定）。
- **教訓（プローブの罠）**: 最初のプローブは `open = LastIndexOf(marker) + 8`
  としており、これは `(` の**次**の位置。そこに offset 3 を足すと `)` を越えて
  **文書末尾の外**を指し、null を「バグ」と誤認した。offset は
  `LastIndexOf(marker) + marker.Length - 1`（= `(` の位置）を基準に取り、
  `text[caret]` を必ずログに出すこと。
- テスト: `SignatureHelp_CaretInsideExistingParentheses_ShowsTheHint`
  （3 経路 × caret 直前 `)`）。**回帰ピンであって修正ではない**ので、
  失敗したら server 側の退行として扱う。

### module instance の port connection hint (確定)

- **引数 hint の経路は 4 本ある**。1 つ直しても他は直らないので、変更時は全部見る:
  1. function call … `ListOfArguments.ParseListOfArguments`
  2. task enable … `TaskEnable.parseCreate`
  3. **module instance の ordered (位置) 接続 …
     `ModuleInstantiation.parseOrderedPortConnections`**
  4. **module instance の named (`.port(expr)`) 接続 …
     `ModuleInstantiation.parseNamedPortConnection`**
- **症状（実測、3 port の子 module）**: **ordered 接続は全位置で null**
  （`u_child(` / `u_child(1` / `u_child(1,` / `u_child(1, 2` / `u_child(1, 2,`）。
  **named 接続は正常**（`.alpha(` → alpha、`.alpha(1, .beta(` → beta）。
- **原因**: `while (!word.Eof && word.Text != ")")` の**ループ条件で EOF を除外**
  していたのに、その本体の先頭に「EOF なら hint」の判定があった。条件で除外済み
  なので**その hint は決して発火しない**。関数に入った時点で既に EOF の場合
  （`u_child(` の直後）はループに**一度も入らず**に抜けていた。
- **修正**: `while (true)` にして**本体の先頭で EOF を判定**し、その後
  `if (word.Eof || word.Text == ")") break;` で抜ける。
- 実測（alpha / beta / gamma）:
  - 修正前: `u_child(` / `u_child(1` / `u_child(1,` / `u_child(1, 2` /
    `u_child(1, 2,` → **全て null**
  - 修正後: alpha / alpha / beta / beta / gamma
- テスト: `SignatureHelp_OrderedPortConnection_NamesThePortBeingConnected`（5 件。
  修正を戻すと 5 件とも落ちる）と
  `SignatureHelp_NamedPortConnection_NamesThePortBeingConnected`（2 件、
  named が壊れていないことを固定）。

### task enable の引数 hint は別ループ (確定)

- **function と task で引数ループが別物**。function は
  `ListOfArguments.ParseListOfArguments`、**task は
  `TaskEnable.parseCreate` の独自ループ**。片方を直しても他方は直らない。
- **task 側の症状**（実測、3 引数 task）: `t2(` と `t2(1` は出るが、
  **`t2(1,` / `t2(1, 2` / `t2(1, 2,` は全部 null**（引数 2 以降が出ない）。
- **原因**: `,` の分岐が `word.Eof` を**現在のトークンがまだ `,` の時点**で
  見ていた（`,` は絶対に EOF ではないのでこの hint は**一度も発火しない**）。
  そのまま `MoveNext()` + `portCount++` すると、末尾では**空トークン**に着地し、
  `while (!word.Eof)` が偽になってループを抜ける。hint を出さないまま
  `") required"` エラーへ落ちていた。
- **修正**: `,` を**先に `MoveNext()` して `portCount++` し、その後で**
  `word.Eof` を判定して hint を出す（`ListOfArguments` と同じ順序に揃えた）。
- テスト: `StandardLspFeatureTests.SignatureHelp_TaskEnable_NamesTheArgumentBeingTyped`
  （5 ケース。`TaskEnable.cs` の修正を戻すと 3 件落ちる）。
- **注意**: 引数が足りている時に余分な `,` を打つと `portCount == PortsList.Count`
  で `too many expressions` になり hint は出ない（仕様どおり。テストは
  3 引数 task に対して 3 個目までを確認している）。

### MouseOver popup は hint content から作る (確定)

- **`textDocument/hover` は `ParsedDocument.GetHintContent` を一次情報にする**。
  以前は symbol table (`FindDefinition`) だけを見ていたので、**その位置の
  メッセージが出なかった** (エラー/警告の上にマウスを置いても何も出ない)。
- **hint 経路は「行の簡易部分 parse」**: `getPopupTarget` が
  - 行テキストから identifier 連鎖 (`a::b`, `a.b`, `a->b`) を切り出し、
  - 使い捨てバッファで `Expression.ParseCreate` して要素を解決する
  ので、**file の要素表が完成していなくても位置が解決できる**。
  desktop editor の popup と同じものが出る。
- **実装**: `SystemVerilogCore.Documents.HintContentReader`
  - `ReadAt(parsed, index)`: 語の切り出し (`_` `$` を含む語規則) →
    `GetHintContent(index, word)`。**空白/記号の上では null**（popup を出さない）。
  - `ToMarkdown(content, labelBlock = null)`: **ラベルだけ**を返す。
- **メッセージは描画しない (確定)**。VS Code は **publishDiagnostics を
  hover widget の中に自動で描く**（アイコン + 本文 + `code` があれば rule id）。
  そこへ hint のメッセージを足していたので 1 つの popup に 2 部出ていた:
  ```
  ● bitwidth mismatch 8 <- 7 (verilog/bit-width-mismatch-8-7)   <- 診断
  ▲ bit width mismatch 8 <- 7                                    <- hint
  ```
  よって `ToMarkdown` はラベルのみ。`VerilogHintContent.Messages` は
  **データとして残す**（desktop ホストは診断 widget が無く自前で描くため）。
  `MessagesToMarkdown` / `SeverityGlyph` は LSP から呼ばれなくなったので削除した。
- **rule id はクライアントが描かない (確定)**。`extension.js` は
  `diag.code` を `vscode.Diagnostic` に写さない。`code` は**ワイヤには残る**
  (`publishDiagnostics`) ので rule 抑制やツールは使える。表示するかは host の裁量。
- テスト: `Hover_DoesNotRepeatTheDiagnosticMessages`（`▲` / `Implicit net
  declaration` / `unused` を**含まない**ことを固定 + ラベルは残る）。
  `HintContent_CarriesTheMessagesAtThePosition` は**データ側**の回帰として残る。
- **`InMemoryFile.GetHintContentAt` は `ParsedDocument` を通す**（`_parsedDocument`
  直読みではない）。`didOpen` は buffer を登録するだけで parse しないので、
  直読みだと**開いた直後の最初の hover が空になる**（テスト 5 件が落ちて判明）。
  これは file 自身の build lock で、名前空間ロックのような再入は起きない。
- **ラベルは full parse 側を優先する**。hint のラベルは**1 行の probe** なので、
  その要素について**外側の parse が記録したもの**を持てない。実例は
  `// @sync:clk` の注釈行 (宣言に属するので probe では出ない)。
  `HintContentReader.ToMarkdown(hint, labelBlock)` に full parse のラベルを渡す。
- **building block 名は hint に label が無い**（`getPopupTarget` が解決するのは
  data object / function / typedef / macro で、module 名は宣言であって参照ではない）。
  その場合は symbol table の signature を**同じ inline HTML** で出す。
- **`Detail` 行は「ラベルが持てない情報だけ」**（`value: 8`, `ports: ...`）。
  hint が持たないので symbol table から足す。
  - **data object の `type:` / `bit width:` は出さない**。上のラベルが既に
    `logic [7:0] aaaa` と書いており、markdown は**単一改行を空白に潰す**ので
    `type: logic [7:0] bit width: 8` という 1 行の重複になっていた。
    幅はラベルの `[7:0]` で読める。`BuildElementDetail` から該当ブロックを削除。
  - テスト: `Hover_IncludesParserDetail`（`type: ` / `bit width: ` を
    **含まない**ことを固定）。ポートの区別はラベルの `[3:0]` / `[7:0]` で見る
    （`Hover_NamedPortConnection_ExpressionStillResolvesToItsOwnSignal`）。
- **注意 (hint 経路の仕様)**: 語の**直前が空白**の位置は hint が null を返す
  （caret がトークンの「前」にある状態は hover とみなさない）。テストは語の
  内側 (+1) を指す。**メッセージだけの位置でも同じ判定**なので、その場合は
  popup が出ない。
- 既存の hover テスト 5 件は building block / annotation / Detail の回帰として残る。

### instance の色は semanticTokens/refresh で取り直す (確定)

- **症状（報告）**: 1 ファイルに module A,B,C、別ファイルから A,B,C を instance。
  A,B,C のどれをクリックしても**全 module が invalid** になる。caret は移動するが
  **block の色 / collapse 状態は変わらない**。
- **原因**: `rtl/reparse` はサーバ側で**その key で parse し直す**が、
  **VS Code は semantic tokens を取り直さない**。`provideDocumentSemanticTokens`
  は VS Code が要求した時だけ走り、テキストが変わっていなければ再要求されない。
  よって**最初のクリックの色（全部 inactive）が画面に残る**。
  `semanticTokens/refresh` を**サーバが push していなかった**（送信元 0 件）。
- **修正**: サーバが parse し直したら `semanticTokens/refresh` を push する。
  クライアントは `client.onNotification('semanticTokens/refresh')` で
  `vscode.commands.executeCommand('editor.action.refreshSemanticTokens')` を実行。
  **全 editor ではなく対象 URI の editor だけ**（`vscode.window.visibleTextEditors`
  から該当 URI を探す）。
- あわせて **`ResetParserOutput`**（色スパン / fold の累積）を入れた
  （`Colors` / `FoldRegions` が append-only で、クリックごとに 72 → 111 → 150 と
  積み上がっていた）。

### invalid は palette の欠落 (確定)

- **症状**: instance の対象外 module / `ifdef` の対象外 block が invalid
  （グレー）にならず、**TextMate の色が残る**。
- **server は正しかった（実測）**: probe で inactive span が block の
  **非空白文字を全部覆っている**ことを確認（`uncovered-non-ws=[]`）。
  コメントも含む。つまり**灰色 token は届いている**。
- **真因**: `contributes.configurationDefaults` の
  `editor.semanticTokenColorCustomizations.rules` に
  **`inactive` ルールが無かった**。token は届くが**色が無い**ので、
  VS Code はテーマの色（= TextMate が塗った色）をそのまま出す。
  **legend に型が無いのと同じ種類のバグ**（届いて復号もされるが誰も塗らない）。
- **修正**:
  1. palette に `"inactive": "#969696"` を追加（`VerilogColorPalette` の値）。
  2. `extension.js` の palette 書き換え判定に **`missingInactiveRule`** を追加。
     既存ユーザーの settings にも自動で入る（`annotation` / `reference` と同じ扱い）。
- テスト: `TextMateGrammarTests.TheCommittedPalette_CoversEveryTokenType`
  （**広告している token type 全部**に色があること + `inactive` が
  palette の `Inactivated` と一致）。ルールを消すと落ちることを確認済み。
- **教訓**: 「色が付かない」を TextMate のせいにする前に、
  **semantic token の色表に載っているか**を見る。token が届いていても
  色が無ければテーマの色になる。

### instance parse の失敗を current として刻印しない (確定)

- **症状**: RtlHierarchy で node をクリックすると expand するが**子が出ない**。
  **parse log にも何も出ない**。何度かやると動くこともある。
- **原因**: `ParseInstanceItem` の末尾が
  ```csharp
  instance.ParsedResult = parsed ?? source.ParsedDocument;
  instanceParseVersion.AddOrUpdate(instance, new InstanceParseStamp { Version = source.DocumentVersion });
  ```
  だった。`parsed == null`（instance parse が結果を返さなかった）でも
  **ファイルの plain parse にフォールバックし、そのまま「現在の version で
  parse 済み」と刻印**していた。
  - plain parse は **parameter override を持たない**ので、その子を列挙すると
    **誤った（多くの場合空の）レベル**になる。
  - さらに刻印のせいで、次の expand で
    `IsInstanceParseCurrent` が true → **parse を丸ごと skip**。
    **parse しないので log にも出ない**。ファイルを編集するまで永久に直らない。
  - **時々起きる**のは、どの呼び出しが最初の parse を取るかに依存するため。
- **修正**: fallback は**代入するが stamp しない**。
  `parsed != null` の時だけ stamp し、null なら
  `instanceParseVersion.Remove(instance)` で**刻印を消す**（次回リトライ）。
  fallback の代入自体は残す（消すと expand 矢印が消えて二度と再試行できない）。
- **あわせて**: `ParseInstanceNode` が `moduleName` 空 / `overrides == null`
  で **無言で null を返していた**ので、**理由を log に出す**ようにした。
  「押しても何も起きず、log も空」を**診断可能**にするため。
- **クライアント側も修正**: `revealAndReparse` の `revealing` ガードが
  **1 クリックで 2 回呼ばれる**（`onDidChangeSelection` と
  `onDidExpandElement`）ため、2 回目を**黙って捨てていた**。捨てられた側が
  parse を担当すると「子も log も出ない」になる。**捨てずに待ってから実行**
  する形（`revealInFlight` の Promise チェーン）に変えた。
- テスト: `InstanceParseRetryTests`（2 件）
  - **同じ instance を 2 回 expand して 2 回とも子が出る**
  - fallback した node が**刻印されず再試行される**（level が正しいまま）
- **正直な補足**: 最初に書いたテストは**バグを検出できなかった**
  （`ParseInstanceNode` が成功する通常経路では stamp の有無で差が出ない）。
  失敗経路を再現するのは難しく、テストは**「2 回目の expand が壊れない」**
  という観測可能な性質に寄せてある。修正の根拠は**コードの読み**であって、
  テストが旧コードで落ちることの確認ではない。

### parse log は key で出す (確定)

- **要件**: parse log の 1 行を **投入日時・key・所要時間**だけにし、
  **edit parse / node クリック時 parse / simsetup 時 parse** でも出す。
- **表示形式**: `<mode> <key> <n> ms`（例 `edit pt_mid.sv:modA 12 ms`）。
  日時は**ホストが付ける**（`Global.AppendLog` が書いた時刻を
  `LogEntry.TimeMilliseconds` に持ち、client の `formatTime` が
  `HH:mm:ss.mmm` にする）。サーバは**メッセージ本文に時刻を入れない**
  （入れると二重になり、flush が遅れた時に嘘になる）。
- **error / warning 件数を削除した理由**: それは Messages ペインと診断が
  既に出している。このログが答えるのは「**何を parse して、どれだけ
  かかったか**」で、件数は timing を読みにくくするだけだった。
- **ファイル名ではなく key**。1 ファイルが複数 module を宣言でき、しかも
  **instance クリックは「その module として」parse する**ので、ファイル名
  だけでは 3 回の parse が同じ行に見える。key は
  `ParsedDocument.KeyGenerator` = **parse キャッシュの同一性そのもの**
  （`project/path[:module[:PARAM=value,...]]`）なので、ログの行と parse
  結果を推測なしで対応づけられる。
- **`mode` は残した**。index parse と full parse は**同じ key** なので、
  mode が無いと「ヘッダだけ読んだ」を「全部 parse した」と誤読する。
  `index` / `load` / `edit` / `hierarchy` / `block` / `parse`。
- **3 経路の拾い方（重要）**:
  - **file の parse**（edit / load / index / hierarchy）は
    `BuildSymbols` → `LogParseResult` が 1 箇所で出す。`Rebuild`
    （didChange）も `EnsureBuilt` 経由でここを通る。
  - **instance の parse**（node クリック / expand / 背景 walk /
    **simsetup の walk**）は **`ParseEngine.ParseInstanceAsync`** が 1 箇所で
    出す。呼び出し元が 4 つあるので、**呼び出し側ではなく engine に置いた**
    （simsetup だけ出ない、という抜けを作らないため）。
- テスト: `ParseLogLineTests`（6 件、`MenuCatalogCollection`）
  - 行が `<mode> <key> <n> ms` で、**`error(s)` / `warning(s)` を含まない**
  - instance の行が **`:modB`** を含む（1 ファイル 1 行に潰れない）
  - 別 module の 2 instance が**別の行**になる
  - **edit** で出る / **simsetup の walk** で modA/modB/modC が出る /
    **index pass** が `index` で出る
- **`Global` はプロセス全体の静的状態**なので、このクラスは
  `MenuCatalogCollection` に入れる（`GlobalLogTests` と同じ）。
  入れないと**単独では通るのに全体では落ちる**（他のテストの
  `Global.Reset()` が書き込みと読み出しの間に入る）。実際に踏んだ。
- **テストで踏んだ罠 2 つ**:
  - index pass は **`initialize` のワークスペーススキャン**で走るので、
    ファイルは `CreateHandler()` **より前**に作り、その後に `Reset` しない。
  - `rtl/hierarchyMenuInvoke` の**メニュー id は `id`**（`menuId` ではない）、
    値は `simulationSetup`（`MenuId.SimulationSetup`）。

### uiRenderer のテンプレートリテラルにバッククォートを書かない (確定)

- **症状**: Messages ペインが wait のまま。**何を直しても変わらない**。
  起動ログに 2 行:
  ```
  require(./messageView): uiRenderer.js:120
    // `multiLine` is the only difference between the two shapes; ...
  SyntaxError: Unexpected identifier 'multiLine'
  Message view disabled: Unexpected identifier 'multiLine'
  ...
  auto-connect command NOT registered (uiView.js failed to load)
  ```
- **原因**: `uiRenderer.js` の `buildRendererScript` は**レンダラの
  ソースをテンプレートリテラルで組み立てる**。そのリテラル**内側の
  コメント**に、識別子を囲む**裸のバッククォート**が 6 個あった。
  偶数個なので「対応は取れている」が、**リテラルが 120 行目で閉じて
  別の文字列が始まる**ため、ファイル全体が別物として解釈される。
- **影響が大きい理由**: `messageView.js` と `uiView.js` が**両方**
  `require('./uiRenderer')` している。よって
  **Messages ペインと auto-connect / 全フォームが同時に死ぬ**。
  しかも拡張は `try/catch` で握って**起動を続ける**ので、
  ログを読まない限り「機能が無い」ようにしか見えない。
- **`01fe63e` (Render text fields and open forms that have no document) から
  壊れていた**。以後の「Messages が空」の調査は、**この壊れた土台の上で
  ペインの順序を直していた**ことになる（だから何も変わらなかった）。
- **修正**: リテラル内のコメントからバッククォートを外す（識別子は
  そのまま書く）。`//` コメントでも**リテラル内なら区切り文字**になる。
- **検出**: `WebviewScriptTests.TheGeneratedRendererScript_ContainsNoBacktick`
  - **生成されるソース**（`return \`` 〜 最初の `` \n`; ``）を取り出し、
    **バッククォートを含まない**ことを固定。生成物は素の JS なので、
    バッククォートは 1 個でも構文エラー。
  - **バッククォートの「数」を数える検査では検出できない**（元は 6 個＝偶数）。
    実際に最初に書いた対応検査は**素通りした**。
  - `TheGeneratedRendererScript_HasBalancedBrackets` も追加（**生成物**に
    対して括弧検査。ファイル全体に対する既存検査はリテラルに吸われて
    何も見えていなかった）。
  - **バグを戻すと落ちることを確認済み**（`// \`multiLine\`` を戻すと
    `TheGeneratedRendererScript_ContainsNoBacktick` が失敗）。
- **教訓**:
  - **コードを文字列として組み立てる時、その中に区切り文字を書かない**。
    コメントも文字列の一部なので、`//` でも区切りになる。
  - モジュールを `try/catch` で握って起動を続ける設計は**正しい**が、
    **握った側で必ずログに出す**こと（今回は出ていた。読めば一発だった）。
  - 「ペインが出ない」を**ペインのコードだけ**で追うと、**require が
    失敗している**可能性を見落とす。**起動ログの先頭**を見る。

### Messages は同期でページを出し、届かない tree を保持する (確定)

- **症状**: `uiRenderer.js` に `ready` の送信を足した後も、Messages は
  **wait のまま何も出ず、ログにも 1 行も出ない**（= 要求が走っていない）。
- **原因は 3 つで、すべて順序**:
  1. **受信者を付ける前にページを読み込んでいた**。`resolveWebviewView` が
     `webview.html = ...` を設定してから `onDidReceiveMessage` を付けていた。
     ページは `ready` を**最後の 1 文**で投げるので、受信者が居ない瞬間に
     投げると **VS Code はその message を落とす**（購読が無い message は
     捨てられる）。よって `refresh()` が一度も走らなかった。
  2. **`webview.postMessage` はキューしない**。ページの script が動く前の
     送信は `false` を返して**破棄**される。受信者を先に付けても、
     `refresh()` の応答は**ページのロードと競争**するので、最初の tree は
     ほぼ確実に捨てられる。捨てられた後は誰も再要求しない。
  3. **`resolveWebviewView` が `await` を挟んでいた（この回で踏んだ罠）**。
     「先にサーバへ問い合わせ、返った tree を埋め込んでから `html` を代入」
     という形にしたら、**応答が返るまでページが存在しない**。サーバが
     答えない / 遅いと、ペインは**空のまま**でログにも何も出ない。
- **最終形（3 つを同時に満たす）**:
  - `resolveWebviewView` は **`async` にしない**。`await` を 1 つも挟まず
    **同期で `html` を代入**する（VS Code が期待する形）。中身は
    `buildWaitingTree()`（「Collecting messages...」）。
  - `onDidReceiveMessage` は **`html` より前**に付ける。
  - 応答は `requestFirstPaint()`（await するが**ページの後**）が取り、
    `post(tree, tones)` に渡す。`post` は `pageReady` でない /
    `postMessage` が `false` を返した tree を **`pendingTree` に保持**し、
    `ready` で送り直す。
  - `post` は `postMessage` の**戻り値（Promise<boolean>）も見る**。
    「ページが入れ替わった」場合をフラグだけでは拾えないため。
  - サーバが tree を返さない / 例外なら **理由を書いたツリー**を出す
    （`buildErrorTree`）。空のペインは原因を隠す。
- **`git:` document を active として無視する**。ログに
  `didOpen: git:/d%3A/.../pt_mid.sv.git?{...}` が出ていた。diff ビュー等の
  **file でない document** が active になると、`active` スコープの照合
  （`file.Id` との**完全一致**）が必ず外れる。`setActiveUri` は
  **`file:` scheme 以外を無視**し、最後の実ファイルを保つ。
- **ログを足した**: `messages: resolveWebviewView called` / `page assigned` /
  `open scope=... uri=...` / `open returned tree=... panelId=...` /
  `page ready` / `refresh skipped (view=... client=...)`。
  「空のペイン」が **view が作られていない** / **要求していない** /
  **応答が捨てられた** のどれなのかをログだけで切り分けられる。
- テスト: `TextMateGrammarTests
  .TheMessagesPane_AssignsAPageThenDeliversTheTreeSafely`
  - `resolveWebviewView` が **`async` でない**こと（= await を挟まない）
  - `html` 代入の**前**に `await` が無いこと
  - listener が `html` より**前**
  - `pendingTree` / `pageReady` / `post(` / `pendingTree = { tree, tones }`
  **旧コード（async + 埋め込み）では落ちることを確認済み**。
- **教訓**:
  - webview は「送った」と「届いた」が違う。**購読を先に付け、届かなかった
    ものは保持して再送する**。`postMessage` の戻り値を無視すると、失敗が
    ログにも出ないまま機能だけが消える。
  - **`resolveWebviewView` で `await` してはいけない**。ページが無い間は
    「待機中」すら表示できない。**必ず同期でページを出し、データは後から**。

### Messages の ready (確定)

- **症状**: SystemVerilog Messages が**ずっと wait 状態**で何も出ない。
- **原因**: `messageView.js` は `tree: null` でページを作り、
  **`{ type: 'ready' }` を待ってから**最初の `rtl/ui/open` を投げる。
  ところが **`uiRenderer.js` は `ready` を一度も送っていなかった**
  （`ready` の送信元が 0 件）。よって `refresh()` が走らない。
- **修正**: `uiRenderer.js` の末尾で `vscode.postMessage({ type: 'ready' })`。
  コマンドから開くフォームは tree を最初から持つので、この余分な message は
  `type` 判定で無視される（害なし）。
- テスト: `TextMateGrammarTests.TheRenderer_AnnouncesReady_SoTheMessagesPaneCanAsk`
  （**送信側と受信側の両方**を固定）。

### instance の同一性は TreeItem.id (確定)

- **症状**: 1 ファイルに module A,B,C、別ファイルから A,B,C を instance すると
  **3 つとも同じシンタックスハイライト**（A のもの）になり、
  **expand/collapse 状態も共有**される。
- **server は正しかった（実測）**: 3 node は label / detail / instancePath が
  別々（`u_a/modA`、`u_b/modB`、`u_c/modC`）で、クリックすると
  `u_a→modA` / `u_b→modB` / `u_c→modC` と**各自の block だけ**を parse する。
- **真因はクライアント**: VS Code は `TreeItem` の同一性を
  **`id` → `resourceUri` → label** の順で決める。`resourceUri` は
  **cross-project の時だけ**付けていたので、通常の instance 行は
  **id も resourceUri も無く**、ラベルだけで解決されていた。
  結果、VS Code は 3 行を**同じ item** とみなし、expand 状態も描画も共有。
- **修正**: `item.id = nodeKey(element)` を**全ノード**に付ける。
  `nodeKey` は kind + 所有 file + instance path で、`expandedKeys` /
  `caretByKey` が既に使っている**ツリー自身の同一性**。
- **要件 (4) の「instance していない module は初期 collapse」はこれで成立**:
  `getTreeItem` は `expandedKeys` に**入っている時だけ** `Expanded` を返すので、
  まだ展開していない node は `Collapsed`。id が共有されている間は
  「1 つ開くと全部開く」だった。
- テスト: `MultiBlockInstanceIdentityTests`（4 件）
  - 3 node が**区別できる**（label / detail / instancePath）
  - クリックごとに**その module** を parse する（parse 結果は 1 block だけ）
  - クライアントが**全ノードに id を付ける**
  - 未展開 node は `Collapsed`（`expandedKeys.has(nodeKey(...))` で分岐）
  - `item.id` を外すと落ちることを確認済み。

### Minimum File Open のちらつき (確定)

- **症状**: Minimum File Open で RtlHierarchy の新しい node をクリックすると、
  **いったん別のファイル/タブが見えてから**新しいファイルが出る。
- **原因は順序**: `openAt` が
  `openTextDocument` → `closeOtherEditors` → `showTextDocument` の順だった。
  **active なタブを閉じると VS Code は別のタブへフォールバック**するので、
  その 1 フレームが画面に出ていた。
- **修正**: **read → show → close**。新しい editor を先に active にしてから
  掃除するので、間に何も描かれない。**read が先**なのは維持
  （開けなかった時に旧タブを壊さない）。caret 復元は close の後なので影響なし。
- テスト: `WebviewScriptTests.MinimalFileOpen_ShowsTheNewEditorBeforeClosingTheOld`
  （`openTextDocument` < `showTextDocument` < `closeOtherEditors` の順を固定）。

### caret / 選択 / expand は item 単位 (確定)

- **要件**: caret 位置・選択範囲・expand/collapse を **VerilogItem 単位**で保持し、
  RtlHierarchy で item を切り替えたら**前に選んだ位置を復元**する。
- **キーは `nodeKey()`**（kind + 所有 file + instance path）。ツリーが既に
  decoration の同一性に使っている値で、**redraw を跨いで安定**する。
  **file 単位にしない**: 同じ file を開く 2 つの instance node は
  **別々の場所**を持つべき。
- **保持するもの**（`HierarchyProvider`）:
  - `caretByKey: Map<key, {anchor, active}>` — **点ではなく範囲**も持つ
    （ユーザーが範囲選択していたらそれも「居た場所」）。
  - `expandedKeys: Set<key>` — `getTreeItem` が `Expanded` を返すため。
  - `expandedNodes: Set<item>` — `refreshTree` が **fire する対象**。
    **2 つ要る**: fire は object、復元は key。
- **保存**: `onDidChangeTextEditorSelection` が `provider.activeItem`
  （クリックで設定）に対して記録する。**同じ uri の editor の時だけ**
  （無関係なタブの caret で上書きしない）。
- **復元**: `revealAndReparse` が `provider.caretOf(node)` を引き、
  **あれば node の宣言位置より優先**する。`openAt` に
  `savedSelection` を渡して `Selection(anchor, active)` を作る。
- **踏んだ罠**: `getTreeItem` で `expandedNodes.has(nodeKey(...))` と書いて
  しまい（item の Set に key を問い合わせる）、**常に false** で復元しなかった。
  テストが検出。**item 用と key 用を分けている**ことが要点。
- テスト: `WebviewScriptTests.CaretAndExpansion_AreRememberedPerItem`。
- **限界**: これは**クライアント側の view 状態**。server は
  「どの caret に居たか」を知り得ないので、保持はホストの責務（設計方針どおり）。

### TextMate は parser のパレットに揃える (確定)

- **症状 2 つ**:
  1. TextMate の色が parser の色と**違う**ので、server の答えが来た瞬間に
     **色が変わる**（変な色に見える）。
  2. **invalid（グレー）が見えない**。
- **症状 1 の原因**: `contributes.configurationDefaults` に
  `tokenColorCustomizations` が**無かった**ので、grammar の scope は
  **ユーザーのテーマ**が塗っていた。semantic token の規則
  (`semanticTokenColorCustomizations`) は server のパレットなので、**2 つの出所**。
- **修正**: `editor.tokenColorCustomizations.textMateRules` を追加し、
  keyword / comment / string / number / system task / directive を
  **`VerilogColorPalette` の値**に揃えた。palette は semantic token と
  hover label が既に使っている**同じ表**。
- **症状 2 の真因は TextMate ではなく parser**: `Root.skipBlock` が
  **`module` keyword を塗らずに `MoveNext()` していた**（開始が keyword の後）し、
  **`endmodule` は loop が `break` した後に素通り**していた。よって
  グレー block の**最初と最後だけ青**く残り、「壊れて見える」状態だった。
  → `skipBlock` で **keyword と `endmodule` も `Inactivated`** にする。
- **実測（probe、6 行の file）**: 修正前 line3 は `keyword@0+6` + inactive が
  7 以降、line5 は `keyword@0+9`。修正後は **line3 inactive 38/44 chars
  （keyword 含む）、line5 9/9**、競合 token 0。
- **`InactivateOtherBlocks` は不要だった（撤回）**。instance parse 後の
  `Root.BuildingBlocks` には**選択した block しか入っていない**ので
  ループが空振りしていた（probe で判明）。グレーは**parser が出している**。
  跡地にその旨をコメントで残した。
- テスト:
  - `TextMateGrammarTests.TheTextMateRules_UseTheParsersPalette`
    （keyword / comment / number が palette と一致、`Inactivated` の色を
    grammar が塗っていないこと）
  - `InstanceClickParsedDocumentTests.ClickingAnInstance_GreysOutTheOtherBlocks`
    に「**`module` / `endmodule` の offset が inactive**」を追加。
    `skipBlock` の修正を戻すと落ちることを確認済み。

### instance 表示 / parsedDocument / 折り畳み (確定)

#### (1) instance node は `instance 名 + module 名`

- **症状**: `instance name instance name` と出る。
- **原因**: `DescribeTreeNode` が instance に対して `node.Name`（= instance 名）
  を返しており、それが **`Detail`** に入っていた。VS Code は
  **label の後ろに detail を薄く同じ行へ**描くので、instance 名が 2 回続き、
  **module 名はどこにも出ていなかった**。
- **修正**: `DescribeNodeDetail` を追加し、instance なら
  **`InstancedBuildingBlock.Name`（解決済み）または
  `InstancedBuildingBlockName`** を返す。`Label` は **instance 名のまま**。
- **label を変えなかった理由**: ツリーの住所系（expand token、
  `instancePathSegments`、`selectHierarchyNode` の連鎖）は**名前で子を照合する**。
  ラベルに module 名を混ぜると、その照合が表示形式に依存する。
  最初 `Label = "<instance> <module>"` で実装したら **31 件**落ちて判明した。

#### (2) instance クリック → その key の parsedDocument + 他 block をグレーアウト

- クリック経路（`rtl/reparse` → `RebuildAsInstance` → `ParseAndApplyInstance`）は
  **既にその key で parse していた**（`SelectedInstance` に override ごと記録）。
  足りなかったのは **他の block のグレーアウト**。
- **`VerilogColorType.Inactivated`（`#969696`）はパレットにあったが、
  semantic token に写す経路が無かった**（`_ => Reference` に落ちていた）。
- **修正**:
  1. `TokenTypes.Inactive`（= 14、**legend の最後**）と
     `("inactive", Inactivated)` を追加。
  2. `ParseAndApplyInstance` が `InactivateOtherBlocks` を呼び、
     **選択した module 以外**の block 範囲（`NameReference` 〜
     `LastIndexReference`）を buffer の色表に `Inactivated` で塗る。
  3. `NormalizeTokens` に **`Inactive` は「上書きする cover」** の規則を追加
     （`DropCovered`）。既存 token と重なるので、素の「重なりは捨てる」規則だと
     **グレーアウトが丸ごと消える**。`TokenTypePriority` も **-1** にして
     同一開始位置で**最初に**来るようにした。
- **踏んだ罠（2 つ）**:
  - `TokenTypePriority` が `Inactive` を `_ => 12` に落としていたため、
    同一開始位置で**負けて捨てられていた**。
  - **legend 配列の順序 = wire の index**。`inactive` を `annotation` の**前**に
    挿したら、以降の index が 1 つずれて **token が別の型として復号**された
    （グレーが消え、annotation の色も動く）。**必ず最後に置く**。
    `TheLegend_MatchesTheTokenTypesEnum` が enum 値と配列を突き合わせて固定。
- テスト: `InstanceClickParsedDocumentTests`（4 件）
  - クリック後に**他の module が `inactive`**、**選択した module は違う**
  - 選択した block は**色が残る**（全部グレーにする実装を弾く）
  - **override 付きの key** で parse される（`SelectedInstance` に override）
  - legend と enum の一致

#### (3) block 指定での折り畳み

- **既に効いていた**。parser が building block ごとに `AppendBlock` を呼んでおり
  （`Module.cs` / `Interface.cs` / `Package.cs` / `Class.cs` / `Program.cs` /
  `Primitive.cs` / `Checker.cs`）、`GetFoldRegions()` に
  `module .. endmodule` が入っている。
  **block 範囲を足すループを実装してみたが、外しても fold 範囲が 1 つも
  変わらなかった**ので**採用しなかった**（重複の元になるだけ）。
- **代わりに見つかった実バグ**: **同じ (start, end) の fold が 2 つ**出ていた
  （module が自分の領域と body の領域の両方を積む）。VS Code は 1 範囲 1 矢印
  なので**同じ行に矢印が 2 つ**出る。`DeduplicateFoldRanges` で**完全一致のみ**
  除去（入れ子の fold は別物なので残す）。除去を外すと
  `Ranges_AreNotDuplicated` が落ちることを確認済み。
- **parser の制約（未対応・別件）**: **文レベルの `begin/end` は記録されない**
  （named `begin : label` でも）。したがって always ブロックの中は折り畳めない。
  fold 側の問題ではなく parser が `AppendBlock` を呼んでいないため。
- テスト: `FoldingRangeTests`（5 件）: 2 module で 2 fold / function body の
  fold が module と共存 / **重複なし** / 1 行 fold を返さない・文書外を指さない /
  package も fold する。
- **教訓**: 「機能が無い」と決める前に**外して確認する**。block fold は
  parser 側に既にあり、足したコードは不要だった（テストも通ってしまうので、
  外して差が出ないことで判断した）。

**3 件まとめて実施中。途中で切れたらここから再開する。**

#### (1) instance node のラベルが逆

- 症状: `instance name instance name` と出る。あるべきは
  **`instance name module name`**。
- 原因（調査済み）: `InMemorySystemVerilogCore.CreateTreeNodeDescriptor` が
  `Label = node.Name`（= instance 名）とし、`Detail = DescribeTreeNode(node)` を
  別フィールドにしている。VS Code の tree は **label の後ろに detail を薄く出す**
  ので、instance 名が 2 回続いて見える。module 名が**どこにも出ていない**。
- 修正方針: **instance node の Label を `"<instance> <module>"`** にする。
  `Detail` はパス系のまま（file の相対パス）。module 名は
  `VerilogInstanceItem.InstancedBuildingBlockName`（解決前でも入る）から取る。
  解決済みなら `InstancedBuildingBlock.Name` を優先。
- 対象: `SystemVerilogLanguageServer/Server/InMemorySystemVerilogCore.cs`
  の `CreateTreeNodeDescriptor`。
- 影響: `Label` をキーにする箇所（`FindNode` 系テスト、`ExpandToken` は
  **名前で辿る**）に注意。expand token は `child.Name` を使うので
  **ラベルを変えても壊れない**（確認済み）。

#### (2) instance node クリック時の parsedDocument

- 要件: instance node をクリックしたら**その key 用の parsedDocument** を呼ぶ。
  複数 module を定義した file の node をクリックしたときは
  **instantiate された module の parsedDocument** が使われ、
  **それ以外の module は invalid color（グレーアウト）** であるべき。
- 現状（調査済み）:
  - クリックは `rtl/reparse` → `RebuildAsInstance` → `ParseAndApplyInstance` で
    **instance の key で parse し直す**ところまでは出来ている。
  - ただし `ParseEngine.ParseInstanceAsync` は
    **その module だけ**を parse する。file に他の module があっても
    それらは**色が付かない**（＝無色のまま）。「グレーアウト」にはなっていない。
  - `VerilogColorType.Inactivated`（`#969696`）は**パレットにある**が、
    `ColorTypeToTokenType` の `_ => TokenTypes.Reference` に落ちており、
    **semantic token としてグレーにならない**。
- 修正方針:
  1. `Inactivated` 用の token type（`inactive`）を legend に足し、
     `TokenMap` で `#969696` を割り当てる。
  2. instance として parse したとき、**対象 module 以外の block** の範囲を
     `Inactivated` で塗る（parse 結果に色スパンとして載せる）。
- 対象: `Server/LspHandler.Theme.cs`（legend / TokenColorMap）、
  `Server/InMemorySystemVerilogCore.cs`（`ColorTypeToTokenType`、
  `ParseAndApplyInstance` で対象外 block を不活化）。

#### (3) block 指定での折り畳み

- 要件: **parsedDocument の block 指定に基づいて**折り畳める。
- 現状（調査済み）: `GetFoldingRanges` は
  `_parsedDocument.VerilogDocument.GetFoldRegions()` を見ている。これは
  **parser が `AppendBlock` で積んだ領域**で、`begin/end` などの
  **構文ブロック**であり、**building block（module/interface/...）の範囲ではない**。
- 修正方針: `ParsedDocument.Root.BuildingBlocks` の各 block の
  `NameReference.Index` 〜 block の終端から**module 範囲の fold** を作り、
  既存の fold と**マージ**する（重複は除外）。block の終端は
  `BuildingBlock` が持つ最後の `IndexReference`（`LastIndexReference`）で取る。
- 対象: `Server/InMemorySystemVerilogCore.GetFoldingRanges`。
- 注意: `FoldingRange.Kind` は LSP では `comment` / `region` / `imports` のみ。
  今は parser の name をそのまま入れているので、**未知の kind は送らない**
  （クライアントが無視する）。`region` に寄せる。

### メニュー: Remove from Workspace / group 集約

- **Remove from Workspace**（`MenuId.RemoveFromWorkspace` /
  `ActionKind.RemoveFromWorkspace`）。**Project ノードだけ**に出る。
  サブフォルダ / ファイルは root 経由で workspace に属するので「外す」の意味が
  曖昧（消す？隠す？）であり、削除は既存の Delete 行が担う。
- **サーバは何も消さない**。`ClientOperation { Kind = "removeWorkspaceFolder" }`
  を返し、ホストが `vscode.workspace.updateWorkspaceFolders` で外す。
  **開いている folder 一覧を知っているのはホストだけ**なので、これは
  create / delete 行と同じ分担。`delete` と**別の kind** にして
  「ディスクは触らない」ことを型で表している。
- **クライアント**: `hierarchy.js` の `executeClientOperation` に
  `removeWorkspaceFolder` を追加（`workspace.fs.delete` は**呼ばない**）。
- **行間が広すぎる件の原因は行間ではない**。VS Code の context menu は
  **`group` が変わるたびに区切り線と余白**を描く。トップレベルの group が
  `010/015/020/040/050/060/070` の **7 個**あったので、10 行程度のメニューに
  区切りが 6 本入っていた。**`010/020/040/060` の 4 個に集約**
  （add / 設計操作 / 見る・コピー / 削除系）。行の高さ自体は VS Code が
  決めるので触れない。
- テスト: `RemoveFromWorkspaceTests`（6 件）
  - Project にだけ出る（他は**一覧に出ない**。グレーではなく不在）
  - 実行すると `removeWorkspaceFolder` を返す（`delete` ではない）
  - path が無い Project は拒否
  - クライアントが `updateWorkspaceFolders` を呼び `workspace.fs.delete` を
    呼ばない
  - **トップレベルの group が 4 以下**（区切りの本数を固定）
    → 7 に戻すと落ちる

### parse log は専用スレッドで回す (確定)

- **症状**: Initialize や Simulation Setup の間、SystemVerilog Parse Log が
  沈黙し、**完了時にドバっと出る**。
- **原因はバッチではなく thread pool の枯渇**。pump は
  `Task.Run` + `await Task.Delay(120ms)` で、**flush のたびに pool の
  ワーカーが要る**。workspace parse が全コアを埋めると、タイマーの継続が
  **スケジュールされない**ので flush できない。行はその間ずっと queue にある。
- **実測**（120 ファイル）: 最初の 105 行が +246 ms、そこから
  **2091 ms 沈黙**、parse 終了時に残りが一括。→ 修正後は
  **最大空白 147 ms**、24 回の push が parse 中に分散（3.1 s の parse）。
- **修正**: `Thread`（`IsBackground = true`）+
  `cancellationToken.WaitHandle.WaitOne(interval)`。継続も pool hop も無いので、
  pool が埋まっていても目覚める。スレッド 1 本のコストで済む。
- **テスト**: `LogPumpTimingTests`（2 件）
  - `TheLogStillArrives_WhileTheThreadPoolIsStarved`: **pool を 1 本に固定して
    占有**し、その状態で pump が flush することを見る。**時間計測に依存しない**
    のでマシン速度でフレーキーにならない。
  - `ThePump_DoesNotRunOnTheThreadPool`: ソースが `Thread` +
    `IsBackground` で、`Task.Delay(LogFlushInterval` / `Task.Run(async` が
    **無い**ことを固定。
  - どちらも pool 実装に戻すと落ちることを確認済み。
- **最初に書いたテストは撤回**: 実際の `initialize` の経過時間で gap を測る方式は
  **フルスイートで不安定**だった（他のテストが並列で parse するので機械全体が
  飽和し、専用スレッドでも即座に走れない）。**pool を枯渇させる**方式に変えて
  決定論的にした。

### クリック→編集で子が出ない (確定)

- **症状**: RTL Hierarchy で Module Instance をクリックし、その module を編集
  （中に instance を追加）しても、**クリックした node の子が増えない**。
  collapse / expand し直すと出る。
- **原因は 2 つあり、両方直した**（片方だけでは直らない）:
  1. **サーバ側**: listing (`BuildFileNodes`) は
     `GetHierarchyChildrenFromCurrentParse` = **既にある parse 結果から答える**。
     instance node は**自分専用の override 付き parse を node にキャッシュ**しており、
     その key に**テキストが入らない**。よって編集後もキャッシュは古い。
     `didChange` は push していたが、**push の時点で level は古いまま**だったので、
     クライアントは古い結果を取り直して終わっていた（誰も再要求しない）。
  2. **クライアント側**: `refreshTree()` が
     `_onDidChangeTreeData.fire(undefined)` = **root だけ**を invalidate。
     VS Code は `getChildren(undefined)` だけを再要求し、**展開済みの node は
     キャッシュした子のまま**。編集対象の node は何階層も下なので**一度も
     再要求されない**。
- **修正（サーバ）**: `didChange` の shape 比較で push する直前に
  `RefreshInstanceLevels(file)`。編集された file が**宣言する** block の
  instance node を `ReparseRequested` にして `ParseIfNeeded` を呼ぶ
  （= 既存の re-parse-request 機構をそのまま使う）。
- **【重要】判定は `InstancedBuildingBlock.File`**（宣言側の file）。
  `SourceItem` は**instantiation が書かれた file**（親から継承）なので、
  それで比較すると**何も refresh されない**（実測で level が変わらなかった）。
- **修正（クライアント）**: `expandedNodes`（`Set`）を持ち、
  `onDidExpandElement` で追加 / `onDidCollapseElement` で削除。
  `refreshTree()` が **root + 展開済み node 全部**を fire する。
  VS Code は「展開済み node 一覧」を返す API を持たないので、こちらで覚えるしかない。
- **実測（修正前→後）**: 追加した instance が
  `afterImmediate=[u_leaf_a]` → `[u_leaf_a,u_leaf_b]`。
  テストは**編集直後の 1 回目の listing** で assert する（後から直る実装を弾くため）。
- テスト:
  - `ClickThenEditHierarchyTests`（5 件）: 追加が即座に出る / invalidation は出る /
    **構造が変わらない編集では push しない**（キーストロークごとの再取得を防ぐ
    ガードの維持）/ 削除も反映 / **2 つの親**から使われる module は両方更新。
    `RefreshInstanceLevels` を外すと 3 件落ちることを確認済み。
  - `WebviewScriptTests.HierarchyRefresh_InvalidatesEveryExpandedNode`。
    `for (const node of this.expandedNodes)` を外すと落ちることを確認済み。

### 強調表示は 2 層 (確定)

- **層の順序が全て**: VS Code は semantic token を **TextMate の上に**描く。
  だから TextMate を「下敷き」に置くと、
  1. **ファイルを開いた瞬間** = TextMate（ローカルで完結、往復なし）
  2. **parser の答えが来た後** = semantic token（権威）
  と自然に切り替わる。**オフにする設定は要らない**（同じ語の色が後から
  上書きされるだけ）。
- **下敷きは浅く保つ**。色付けするのは **キーワード / コメント / 文字列 / 数値**
  だけ。**識別子・型・ポート・パラメータは色付けしない**。
  理由は hover grammar を廃止した理由と同じ: net か register かは
  **parser が解決した結果でしか決まらない**ので、text から推測すると
  **間違った色 → 後で正しい色に変わる**（画面でチラつく）。
- **grammar は言語ごとに分ける**（`source.systemverilog.lightweight` /
  `source.verilog.lightweight`）。1 つを共用すると `.v` で `logic` や
  `always_ff` がキーワード扱いになり、parser と食い違う。
- **scope 名に `lightweight` を入れる**。semantic token の型名
  (`keyword` / `comment` / ...) と**同じ名前にしない**。
  `editor.semanticTokenColorCustomizations` は**名前で**照合するので、
  同名にすると 2 層が区別できず「どちらの色か」が分からなくなる。
- **`language-configuration.json` も登録**。これが無いと `Ctrl+/` が効かず
  （server はコメント設定を提供していない）、括弧整合も効かない。
  同じ「server の答えより前」の層。
- **`TextMateGrammarTests`（7 件）が契約を固定**:
  grammar が宣言され**ファイルが存在して JSON として読める**（パス誤りは
  VS Code が黙って無視する = 「機能を足していない」のと同じ見え方になる）、
  **正規表現が全部コンパイルできる**、キーワードが**語境界を守る**
  （`my_module_x` に `module` が当たらない）、Verilog grammar が
  SystemVerilog 専用語を**持たない**、scope 名が token 型名でない、
  両言語にコメント設定がある。
- **正規表現は実際に検証した**（一時 probe）: `8'hFF` / `4'b10x0` / `32'd1_000` /
  `12'sd5` が literal に当たり、`my_signal` は当たらない。`/* */` は複数行に
  跨り、`//` は改行で止まる。**probe は確認後に削除**。
- **`package.json` の generator は無関係**: `HierarchyMenuManifest` は
  `commands` / `submenus` / `menus` だけを splice するので、
  `grammars` / `languages` / `configurationDefaults` は触られない
  （`--check-hierarchy-menu-manifest` が up to date のままであることで確認）。

### ParseTest は parse の入力 (確定)

- **目的**: parse / RTL Hierarchy / semantic colour / hover / Messages を
  実地で叩くための**入力**。設計ではない（合成もシミュレーションもしない）。
  `SampleRtl/testRtl.code-workspace` の **4 つ目のフォルダ** = 4 つ目の project。
- **規模**: `SampleRtl/ParseTest/rtl/` に 11 ファイル、**module 98 + package 2 +
  interface 2 + class 1 + program 1**。実測で **instance 113 個**を walk が parse。
- **構成**（どのファイルが何を担うかは `SampleRtl/ParseTest/README.md` の表）:
  leaf / mid（generate）/ blocks（非 module 種別）/ alu / fsm / mem_family /
  periph / dsp / misc / top + `pt_defs.vh`。
- **【重要】エラー 0 件を保つ**。warning / information は**意図した内容**
  （Messages と hover の材料）だが、error は「parser が受け付けない構文」なので
   fixture の意味が無くなる。実測: 最終状態で **errors=0 / warnings=69 / info=58**。
- **parser が受け付けない構文**（fixture を作る過程で判明。README にも表で記載）:
  - generate block 内で **instantiation の後に宣言** → `illegal module item`
    （さらに `endgenerate missing` で**後続が総崩れ**する。これが一番厄介）
  - 同じ net を **instance port と `assign` の両方**から駆動 → multiple driver
  - generate の**別分岐が同じ出力**を駆動 → multiple driver（elaborate 前に見る）
  - generate の `case (PARAMETER)` → `illegal constant expression`
  - generate 分岐内の `WIDTH'(expr)` サイズキャスト → 同上
  - property の `##[1:8]`（range）/ `##N`（cycle delay）/ `|=>` → 構文エラー。
    **`|->` は通る**
  - unpacked array の **port**（`input logic [W-1:0] v [N]`）→ 非対応
  - → 回避策は fixture 側で吸収し、**構文そのものは残す**（if-generate で代替 等）。
    parser 側が直ったら**その構文を戻す**のがこの fixture の使い方。
- **検証手順**: `rtl/hierarchy` で `pt_top.sv` の子が ~13（include header +
  top instance）出ること、Messages に **error が無い**こと。
  一時的な probe テストで `WalkAllHierarchiesToLeaves` を回して
  errors=0 / modules≈100 を機械的に確認した（probe は確認後に削除）。

### フォームは Wrapper が足せる (確定)

- **要件**: SystemVerilogLanguageServerWrapper 側でいろいろな拡張をしたい。
  そのために **フォーム生成フックを公開**し、**未知のフォーム名を Wrapper に委譲**し、
  **フォルダ対象**（ソースファイルが無い）でも開けるようにする。
- **`LspServerOptions.FormFactory`**（`Func<UiFormRequest, IUiController?>`）。
  `IMenuContribution` と**同じ形**にしてある:
  - 組み込みの switch（`autoConnect` / `messages` / `snippetForm` /
    `nodeProperty`）を**先に**通し、どれでもない名前だけが factory に来る。
    → **ホストはフォームを「足す」ことしかできない**（組み込みを乗っ取り／破壊できない）。
  - factory が null を返したら、サーバは従来どおり
    `unknown form kind: <name>` を返す（空のパネルを開かない）。
  - factory が投げても**サーバは落ちない**。理由を `message` にして返し、次の要求は普通に通る。
- **返すのは `IUiController`（ツリーではない）**。これが「既存のセッション管理・
  イベント配送・終了処理へ登録」の実体で、`rtl/ui/open` / `rtl/ui/event` /
  `rtl/ui/close` は**ホストのフォームを一切特別扱いしない**。プロトコル変更ゼロ。
- **`UiFormRequest` は公開型だけ**で構成する（`InMemoryFile` / `JsonElement` を渡さない
  = ホストがサーバ実装に結合しない）。持つもの:
  `FormName` / `NodeKind` / `NodeLabel` / `File`（**null 可**）/ `DirectoryPath` /
  `ProjectRoot` / `RelativePath` / `FsPath` / `InstancePath` / `Arguments`。
- **folder / project を解決するのはサーバ**。`ResolveMenuDirPath`（folder は自身、
  file / instance は親）と `FindProjectForPath`（**最長一致**）をそのまま使うので、
  フォームの「どこ」がメニューの Add 行と一致する。ホストに再実装させない。
- **`Arguments`（`IReadOnlyDictionary<string,string>`）** はそのまま素通し。
  1 つのフォーム名で複数の入口を賄える。**string 以外の値は捨てる**（`"True"` に化けさせない）。
- **クライアント側**: `uiView.showUiForm` に **`documentFree`** を足した。
  node も document も無いフォーム（設定画面）を開けるようにするため。
  既存の `nodeScoped` と同じく `doc = null` になり、編集系の host action は来ない前提。
- **実例**: `WrapperFormContribution`（wrapper）。設定フォームを 1 つ持ち、
  メニュー行 `wrapperForm.settings` から開く。**全ノード種別**（folder / project 含む）に
  出る。行は `InvokeResult.FormKind` を返すだけ（Property 行と同じ機構）。
  `WrapperServerOptions.Build` が `FormFactory` を**無条件で**登録する
  （設定行だけ登録して factory が無い、という死んだ行を作らないため）。
- テスト:
  - `ContributedFormTests`（10 件）: 未知名が factory に届く / **組み込み名は届かない**
    （factory を switch の前に出すと落ちることを確認済み）/ null を返すと
    `unknown form kind` / factory 無しで従来どおり / **イベントが host controller に届く** /
    close でセッションが消える / **folder で document 無しで開ける** /
    file では file と**親**ディレクトリ / 引数が届く / **factory が投げても落ちない**。
  - `WrapperFormContributionTests`（9 件）: 自分の名前だけ受ける / 組み込み 4 名は拒否 /
    対象が**readOnly の入力欄**で出る / 編集可能な 1 行＋複数行があり**打鍵が往復する** /
    Apply は入力があるまで無効。

### 入力部品は UiInput 1 つ (確定)

- **`UiInput`（wire）/ `UiInputItem`（保持型）**。プロパティは
  `label` / `value` / `readOnly` / `multiLine` / `enabled` / `placeholder`。
- **1 行と複数行で型を分けない**。違いは**箱の高さだけ**なので `multiLine` フラグ。
  分けると全ホストが「focus / 編集 / 変更通知 / commit」を 2 回実装することになる。
- **`readOnly` と `enabled: false` は別物**。readOnly は**選択・コピーできる**
  （解決済みパスや組み立てたコマンドラインはコピーしたい）。disabled は「今は適用外」。
- **`readOnly` はサーバ側でも編集を拒否する**。クライアントが送ってこない前提にせず、
  `UiInputItem.ApplyInput` が readOnly / disabled なら捨てる（値はサーバが解決した事実）。
- **イベント型は増やしていない**。`UiEvent` の `kind: "input"` + `value` を再利用。
  `UiForm.Handle` が `input` を **`DispatchInput`** に分岐し、
  `UiInputItem.Value` を更新してから `Changed` を呼ぶ。
  **click とは別経路**（打鍵は「行を activate した」ではない）。
  `input` が入力欄**以外**に来たら従来どおり `Clicked` に流す
  （Messages の scope 切替が壊れないように）。
- **webview**: `uiRenderer.js` に `renderInput`。`input` / `textarea` を
  `multiLine` で選び、`readOnly` / `disabled` を分けて設定、
  **`input` イベント**（`change` は blur まで来ない）で
  `{ kind:'input', value }` を送る。**keydown は stopPropagation**
  （入力欄の Enter を「行の activate」にしない）。
- テスト: `UiFormTests` の入力系 6 件 + `WebviewScriptTests`
  `Renderer_DrawsAnEditableFieldAndReportsTyping`。
  語彙テスト `OnlyTheExistingNodeTypesAreEmitted` に `UiInput` を追加（**閉じたリストのまま**）。

### Project Node は常に出す (確定)

- **症状**: folder を 1 つだけ workspace に load すると、RTL Hierarchy に
  **Project Node が出ない**（複数 folder の時は出る）。
- **原因**: `BuildWorkspaceNodes` / `BuildFolderNodes` に
  **「root が 1 つなら中身を直接並べる」**という特例があった。
  複数 root の時だけ root をノードにしていた。
- **修正**: `BuildRootNodes` に切り出し、**root が 1 つでも必ず project node を出す**。
  ノードは `Kind = Folder` + `Icon = "project"` のまま
  （**実体は directory** なので、展開・Add など folder 系の挙動はそのまま効く。
  見分けるのは icon だけ = editor の ProjectNode / FolderNode と同じ区別）。
- **テストの直し方**: 「top level = workspace の中身」を前提にしていた 20 件は
  `QueryProjectContents`（**server が発行した token で project node を降りる**）
  に置き換えた。テストが前提を組むのではなく、実プロトコルを辿る形にしてある。
  `Query` に `expandToken` の受け口を足した（テストが組めない token を通すため）。
- 新規: `SingleFolderWindow_ShowsItsProjectNode`（1 root でも project node が 1 つ出て、
  展開すると中身が並ぶ）。

### expand は即答して parse は後から (確定)

- **症状**: Verilog file / module instance を expand しても、
  **長時間 parse が走っている間 node が更新されない**（何も起きないように見える）。
- **原因**: `GetHierarchyChildren` が先頭で `EnsureBuiltForResolve()` を呼び、
  index-only の file を**フル parse に昇格**させていた。instance はさらに
  `ParseInstanceItem` で**パラメータ override 付きの parse** を待つ。
  どちらも listing の応答前に走るので、**応答が parse の完了に縛られていた**。
- **修正は 2 段階**:
  1. **即答**: listing は
     `GetHierarchyChildrenFromCurrentParse`（= `parseIfNeeded: false`）を使い、
     **既にある parse 結果だけ**から子を作る。index parse でも
     **building block の名前**は分かるので、file の第 1 レベルは即座に出る。
  2. **後追い**: 応答後に `ScheduleLevelParse` →
     `ReparseLevelInBackground` が `MaterializeHierarchyLevel`
     （= listing と同じ builder）で parse し、`PresentationChanged` →
     `rtl/hierarchyInvalidated` でクライアントが取り直す。
- **`VerilogTreeUpdater.Update` に `parseIfNeeded` を追加**。
  `false` のとき `ParseIfNeeded` を呼ばない（= parse を始めない）。
- **instance レベルは 1 回目は空**。それが正しい: 空を即刻返し、parse 後に
  本当の子が push される。**「待ってから返す」より「空でも即返す」**が要件。
- **`WaitForPendingLevelParses`** を追加（テスト用）。expand が 2 段階になったので、
  テストは「1 回目で parse が始まる → 待つ → 2 回目で本当のレベル」を踏む。
  実クライアントは `rtl/hierarchyInvalidated` で取り直すので、これは
  **通知 sender を持たないテストのための待ち合わせ**。
- **テスト**: `HierarchyExpandTwoPhaseTests`（4 件）
  - `ExpandingAFile_AnswersBeforeTheInstanceLevelIsParsed`
  - `AnInstanceLevel_IsEmptyFirst_ThenFilledInByTheFollowUpParse`
    （**同期実装に戻すと落ちる**ことを確認済み）
  - `Expanding_DoesNotWaitForALargeModuleParse`（4000 行の module。
    **待つ実装だと 479 ms / 待たない実装だと 0 ms** を実測。固定の ms 予算ではなく
    **「parse に要した時間との比」**で判定するので、マシン速度に依存しない）
  - `TheFollowUpParse_IsWhatFillsInTheLevel`（**parse を飛ばす実装**を弾く）
  - 既存テスト 7 件は「1 回目 → 待つ → 2 回目」に直した。**直さないと落ちる**
    ので、この 2 段階が実際に効いていることの証拠になっている。

### re-parse は要求された item だけ (確定)

- **目的**: 全設計 walk が毎回ツリー全体を作り直すのを止める。パース自体は
  key 単位キャッシュで安いが、**走査と再導出**が高い。
- **フラグは item が持つ** (`VerilogItem.ReparseRequested`)。parse 結果は 1 file を
  表すが、walk が訪れるのは **item**。file ノードと、その下の instance は別物。
  既定は **true**（まだ誰も parse していない item は古い）。
- **file への弱参照 (`VerilogItem.SourceItem`)**: `Parent` と逆向きに、item から
  **parse 元の file** を指す（`Parent` と同じ理由で弱参照。閉じた file を
  item が生かしてはいけない）。`VerilogItemFactory.Adopt` が
  `parent.SourceItem ?? parent` を継承するので、入れ子 instance の file は
  **連鎖の起点**になる。これが無いと編集の伝搬が「ツリー全体を探す」になる。
- **伝搬**: `InMemoryFile.SetText` → `RequestReparseForItems()` が file と
  配下の全 item に立てる。**過剰に立てる方を選ぶ**（誤って立てる = parse 1 回の
  無駄、誤って消す = 古いツリーが残る）。
- **skip の条件は「印」であって「子に要求が無い」ではない (重要)**。
  最初 `HasRequestedItemBelow` で書いたが、**葉モジュール（子が無い）と
  未展開の file が区別できず**、深い連鎖が 1 file で止まった
  (`NestedBuildDepthTests.ADeepChain_WalksToTheLeaves` が 199 → 1)。
  `InMemoryFile.IsInstanceTreeCurrent` = 「この file を現在のテキストで
  **末端まで歩いた**」印にした。`WalkFileToLeaves` の最後（キャンセルされて
  いない時だけ）に立てる。
- **印は世代で失効させる**。instance の parse 元は**宣言側の別 file**なので、
  その file を編集しても、インスタンスしている側の file のテキストもフラグも
  動かない。よって `InMemoryProject._textChangeGeneration` を
  `InvalidateInstanceTrees()` で進め、印は世代一致でのみ有効。
  進めるのは **`SetText` / `AddOrUpdateFile`（新規 file）/ `RemoveFile`**。
  file の増減も「unfound module」の解決結果を変えるため。
- **世代は project 単位（重要）**。最初プロセス全体の static にしたら、
  **並列実行のテストが互いを無効化して落ちた**（`0 file しか歩かない` が
  1 になる）。実害も同じで、workspace を 2 つ開くと片方の打鍵がもう片方の
  節約を消す。project は名前空間の単位なので、その中だけが「編集で解決結果が
  変わりうる」範囲。`// @project` 越しの参照は見えないが、それは
  **Parse All Items のための既知の取りこぼし**で、安全側（古いツリーが残る）に倒れる。
- **escape hatch = Parse All Items**。伝搬は完全にできない（export が変わる編集、
  後から parse された project、後から作られた node）ので、
  `HierarchyMenuCatalog.MenuId.ParseAllItems` の行を足し、
  `NavigateNodeMenuContext.ParseAllItemsText`（`SimulationSetupText` と同じ形の
  host callback）で `WalkAllHierarchiesToLeaves(..., parseAllItems: true)` を呼ぶ。
  この pass は `InMemoryFile.IgnoreReparseRequest`（**AsyncLocal**）で
  - file の skip、
  - instance の skip (`IsInstanceParseCurrent`)、
  - **key 単位のインスタンス parse キャッシュ**
  の 3 つすべてを外す。「テキストが変わっていない」という結論自体を信じない行なので、
  キャッシュを残すと意味が無い。
- **`LastWalkFileCount`** を追加（テスト用）。節約は「走査を飛ばす」ことであって
  「parse を飛ばす」ことではないので、**instance parse 回数では検証できない**
  （キャッシュが効いて同じ数になる）。実際にこれを入れるまで、skip を外しても
  テストが通ってしまった。
- **`HierarchyMenuManifest.OffersToVsCode` から `ContributedByHost` の除外を撤回**。
  前回のセッションで「run time に行が足されるから manifest に書かない」として
  除外したが、**VS Code は `contributes` を起動時に一度しか読まない**ので、
  除外すると **wrapper の Simulation 行が package.json から消える**（実際に消えた）。
  manifest を書くのは **wrapper 自身**（settings を適用した binary）なので、
  そこに載る行はその binary が提供する行。機械固有の settings 行を commit しないのは
  **settings 無しの build で check する**ことで担保する。
- テスト:
  - `InstanceParseCacheTests`（8 件）: 変更なしの 2 回目は **0 file しか歩かない** /
    Parse All Items は歩く / **依存を編集**するとインスタンスしている側も歩く /
    **file が増えても**他の file を歩き直す。skip を外すと 1 件落ちる。
  - `ParseAllItemsMenuTests`（5 件）: file / folder / instance の**全 kind** で行が出る /
    実行すると parse して件数を報告する / **2 回目も歩く**。
    `parseAllItems: false` に戻すと落ちる。
  - `ReparseRequestTests`（4 件）: フラグの初期値 / 編集の伝搬 / `SourceItem` /
    Parse All Items。

### Add はフォルダの中に作る (確定)

- **症状**: RTL Hierarchy のフォルダノードを右クリック → Add でファイルを足すと、
  **そのフォルダの下ではなく親**に作られる。
- **原因**: `NavigateNodeMenuContext.DirPath`（= その行が作用するディレクトリ）を
  **全ノードで `Path.GetDirectoryName(fsPath)`** にしていた。フォルダにとっての
  `GetDirectoryName` は**親**なので、フォルダを右クリックしても親が対象になった。
  該当箇所は **3 つ**（`LspHandler.HierarchyMenu.cs` の `rtl/hierarchyMenu` と
  `rtl/hierarchyMenuInvoke`、`LspHandler.Ui.cs` の `BuildNodeMenuContext`）。
  **1 つ直しても他が残る**（ファイルを分けて持っているため）。
- **修正**: `ResolveMenuDirPath(kind, fsPath)` を追加し、
  `folder` / `project` は **`fsPath` 自身**、それ以外は親を返す。
  `NavigateNodeMenuContext.KindFromName` が返す名前で判定している。
- **file / instance は従来どおり親**: ファイルの中には作れないので隣に置く。
- テスト: `HierarchyMenuCreatePathTests`（4 件）
  - `CreateFile_OnAFolder_GoesInsideIt`（**報告そのもの**）
  - `CreateFile_OnAFile_GoesBesideIt`（**逆方向**。全部フォルダ扱いにすると
    `<root>/top.sv/newfile` という不正なパスになる）
  - `CreateFile_OnANestedFolder_GoesInsideThatFolder`（深いフォルダ。
    最上位だけ特別扱いする修正を弾く）
  - `CreateFolder_OnAFolder_GoesInsideIt`（**別の行**。同じ `DirPath` を通るので、
    ファイル側だけ直すと残る）
  - **判定を外すと 3 件落ちる**ことを確認済み。
- **メニュー id は `MenuId.*` の値**（`"addBlankFile"` / `"addFolder"`）。
  `"createFile"` は **ActionKind の名前**で、id として渡すと
  `unknown menu entry` になる。テストを書くときの注意。

### include は起点ファイルの root 内だけ (確定)

- **症状**: `` `include `` が **project を跨いで参照できてしまう**。
- **原因**: 1 つの `InMemoryProject` が**複数の `WorkspaceRoots`** を持てる
  （multi-root workspace で folder を同じ project に足した時）。
  `GetProjectRelativePath` が**全 root を走査**するので、
  `B/b.sv` の `` `include "defs.vh" `` が **`A/defs.vh` を「相対パス defs.vh」として
  一致**させていた。**project-relative path は 1 つの root の中でしか一意でない**。
- **実測**: `A/defs.vh` と `B/b.sv`（`` `include "defs.vh" ``）を 1 project に置くと
  `source=A/defs.vh` に解決された。修正後は `IncludeFiles=0` + `illegal file`。
- **修正**: `ResolveIncludeSourceFile` を**起点ファイルの root 内**に限定する。
  - 起点 root は `InMemoryProject.GetOwningRoot(absolutePath)`。
    **最も深い root が勝つ**（入れ子 root があるため）。
  - パース中だけ有効にするので `AsyncLocal<string?> _includeRoot`
    （`InMemoryProject.BeginIncludeRoot`）。`BuildSymbols` の冒頭で張る。
    複数ファイルが並列にパースされるのでフィールドでは駄目。
  - root が null（パース外）なら**絞らない**。何も基準が無い状態で全 include を
    拒否する方が害が大きい。
- テスト: `CrossRootIncludeTests`（2 件）
  - `AnInclude_DoesNotCrossRoots`（**root 絞りを外すと落ちる**ことを確認済み）
  - `AnInclude_InTheSameRoot_StillResolves`（**逆方向**。両 root に同名の
    `defs.vh` を置き、**B 側が選ばれる**こと。絞り先を間違えると落ちる）

### 未パースは「子なし」ではない (確定)

- **症状**: `WorkspaceHierarchyTests.ExpandBeforeBackgroundParseFinishes_ShowsInstances`
  が**並列実行で頻繁に落ちる**（単独では必ず合格）。
  `hasChildren` が false になり、展開矢印が出ない。
- **原因**: `HasTreeNodeChildren` が
  - `InstancedBuildingBlock` が null → `return false`
  - `InstancedBuildingBlock` はあるが body 未パース → `HasResolvableChildInstantiation`
    が 0 件を返す → false

  どちらも**「まだ分からない」を「子が無い」と答えていた**。
  背景パースが依存に追いつく前は普通の状態なので、クリック直後の一覧で
  **展開矢印が消える**。**並列化で背景パースのタイミングが変わり頻度が上がった**。
- **修正**: 未解決 / body 未パースは **true**（expandable）を返す。
  これは `HasHierarchyChildren` が **file に対して既にやっている規則**と同じ
  （未パースの body は expandable と答え、展開が parse のきっかけになる）。
  - `IsBuildingBlockBodyParsed(block)` が `IsIndexOnly` を見る。
    **index parse も parse 結果を持つ**ので、「結果があるか」では判定できない。
- **副作用（正しい）**: 本当に子が無い未パースのノードも矢印が出る。
  展開すると空の階層が出るだけで、**開けなくなるより良い**。

### クリックは selection と expand の両方で拾う (確定)

- **症状**: RTL Hierarchy で **Verilog file をクリックすると reparse が走る**が、
  **module instance をクリックしても走らない**。
- **原因**: クライアントが `view.onDidChangeSelection` **だけ**で駆動していた。
  - **file ノードは葉**なので、クリックで選択が変わり発火する。
  - **instance は子を持つ**ので、VS Code はクリックで**展開**する。展開は
    選択を変えないことがある（特に既に選択済みのノード）ので発火しない。
  - `TreeItem.command` も**expandable ノードでは実行されない**（VS Code が
    トグルを優先する）。既存コメントにも書いてあったが、
    `onDidChangeSelection` で足りるという前提が誤りだった。
- **サーバ側は正常**: `rtl/reparse` は `instancePathSegments` / `parentUri` を
  受けて `RebuildAsInstance` を呼ぶ実装が既にある。**クライアントが送って
  いなかっただけ**。
- **修正**: `view.onDidExpandElement` を追加し、**両方から同じ
  `revealAndReparse(node)`** を呼ぶ。処理を 2 つ書くと片方だけ直る事故になる
  （今回のバグがまさにそれ）。
- **collapse は拾わない**: 折りたたみは宣言へのクリックではない。
- テスト: `WebviewScriptTests.Hierarchy_ReparsesOnExpand_AsWellAsOnSelection`
  - `onDidChangeSelection` と `onDidExpandElement` の**両方**があること
  - `await revealAndReparse(` の呼び出しが **2 箇所以上**あること
  - その先が `reparseAndRefresh` であること
  - **`onDidExpandElement` を外すと落ちる**ことを確認済み。

### 階層ロックと build ロックの順序 (確定)

- **症状**: Simulation Setup を実行すると**結果が返ってこない**ことがある。
- **原因**: **ABBA デッドロック**。2 つのロックがある:
  - `_hierarchyUpdateSemaphore` … **プロセス全体**。階層の列挙
    (`GetTreeNodeChildren`) が取る。
  - `_buildLock` … **ファイル単位**。シンボル再構築中に保持。
  ```
  listing : semaphore -> ParseInstanceItem -> EnsureBuiltForResolve -> _buildLock
  parser  : _buildLock -> BuildSymbols -> FindInstanceItem -> semaphore
  ```
  列挙は semaphore を持ったまま**インスタンスを parse**するので `_buildLock` に入る。
  parser は `_buildLock` を持ったまま `FindInstanceItem` で**列挙経路**に入っていた。
  Simulation Setup の行は**要求スレッドで設計全体を歩く**ため、**待たされる側**に
  なる（これが「実行したまま返らない」）。
- **修正**: `FindInstanceItem` は `GetTreeNodeChildrenNoLock` を使う
  （**semaphore を取らない同じ builder**）。安全な理由は列挙経路に無い性質:
  **このスレッドが既に `_buildLock` を持っている**ので、他のスレッドが
  シンボル表を再構築していることはない。semaphore は**同時列挙の直列化**の
  ためのもので、このスレッドに同時列挙は存在しない。
- `GetTreeNodeChildren` はロックを保持したまま、本体を `BuildChildrenCore` に
  切り出して `takeLock` で分岐。**2 経路が実装で乖離しない**ようにするため。
- **テストの教訓**: デッドロックは**公開経路では再現しにくい**（2 スレッドが
  同時に第 1 クリティカルセクションに居る必要がある）。`HierarchyLockOrderTests`
  は両方の順序を**意図的に**ぶつけ（行と列挙を並走、繰り返し）、加えて
  **構造**を固定する（`FindInstanceItem` が no-lock 経路を使い、locked 経路を
  呼ばない）。**修正を戻すと構造テストが落ちる**ことを確認済み。
- **注意**: 一度「既存の子を読むだけ」（`GetExistingChildren`）にしたら、
  `InstanceClick_RegistersInstanceParsedDocuments` が落ちた。
  parser は**ビルドされた子**を必要とする（インスタンスの parse 結果が要る）ので、
  **読むだけでは足りない**。builder を走らせたうえでロックを外すのが正解。

### workspace は読みながら push する (確定)

- **症状**: initialize 直後、RTL Hierarchy が**長い時間 空のまま**。
- **原因**: `ScanWorkspaceFiles` が**全ファイルを登録してから**
  `PushHierarchyInvalidated("workspaceScanned")` を **1 回だけ**呼んでいた。
  大きな checkout では**走査が終わるまで木が出ない**。index pass も同じで、
  走り終えるまで何も変わらないように見えた。
- **修正**: **2 段階とも走りながら push** する。
  - 走査: `ScanPushBatchSize`（25 件）ごとに
    `PushHierarchyInvalidated("workspaceScanning")` + `PushWorkspaceState()`。
  - index: `RunPerFile(..., onProgress)` を追加。`Interlocked.Increment` で
    完了数を数え、同じ境界で `PushHierarchyInvalidated("workspaceIndexing")`。
- **なぜバッチか**: 木は**ディレクトリ一覧**から描かれるので、push 1 回ごとに
  クライアントは**展開済みフォルダを再取得**する。1 ファイル 1 push だと要求が
  溢れる。25 件なら**要求数は workspace の規模に比例**（ファイル数 × 深さに
  比例しない）。
- **`RunPerFile` は static のまま**: `IndexFilesForTest` が**約 40 箇所**から
  static で呼ばれている。インスタンスメソッドにすると全部壊れる（実際に一度
  壊して戻した）。進捗は**コールバックで渡す**。
- **テスト**: `ProgressiveWorkspacePublishTests`
  - 200 ファイルの workspace で `rtl/hierarchyInvalidated` が **2 回より多い**
    （修正前は実測 **2**。修正を戻すと落ちることを確認済み）。
  - 準備中でも `rtl/hierarchy` が答え、後から**減らない**。

### クリックは必ず parse する (確定)

- **要件**: ノードクリック時は**必ず parse して walk**。walk は**要求された階層を
  parse**。**parse する/しないに関わらず下層探索は続ける**。
- **以前の設計と、なぜ変えたか**: クリックの重複を **selection stamp**
  （`IsSelectionApplied` = selection + version + generation）で判定して
  skip していた。stamp は**「テキストが同じ」と「プロジェクト世代が同じ」しか
  見ない**ので、それ以外の理由で結果が古い場合に**クリックしても直せない**。
  ユーザーから見ると「クリックしたのに何も起きない」であり、**壊れた木と
  区別がつかない**。ユーザーが明示的に指した 1 ノードなので、**必ず parse する**。
- **コストは内容キャッシュが吸収する**: `ParseInstanceNode` は
  `ParsedDocument.KeyGenerator`（file + module + overrides）で照合するので、
  **内容が同じなら parse せず lookup で返る**。「常に parse」は
  「常に高コスト」ではない。
- **実装は 2 箇所だけ**:
  - `HandleReparse`: `force` 分岐を削除し、**常に** `ForceRebuildAsInstance`
    （＝ `RebuildAsInstance(..., force: true)`）/ `Rebuild`。`force` は
    **受理して無視**（後方互換）。
  - `MaterializeHierarchyLevel`: 鎖を辿って到達した**要求ノード**に
    `RequestReparse()` を立てる。`ParseInstanceItem` は
    `if (!instance.ReparseRequested && IsInstanceParseCurrent(...)) return;`
    なので、**フラグを立てるだけで stamp をバイパス**できる。parse 経路に
    特別扱いを足さないのが要点。
- **下層は変えない**: アイテム単位の判断（current なら parse しない）は維持。
  ただし **`return` するだけで子へは進む**ので、探索は必ず続く。
  ファイル単位のスキップは前回撤去済み（`WalkFileToLeaves` は常に歩く）。
- **テスト**:
  - `ReparseDecisionTests.EveryClickOnTheSameNode_Parses`（旧
    `..._DoNotParseAgain` を**反転**。`InstanceParseCount` が増えることを固定）
  - `ClickAlwaysParsesTests`（3 件）: 2 回歩いても visit する／要求ノードは
    `RequestReparse` でマークされる／current なアイテムが降下を止めない

### prune は open ロックの中で行う (確定)

- **症状**: 走査が削除候補を列挙した後、削除前に `didOpen` が届くと
  **編集中のファイルがプロジェクトから取り除かれる**。
- **原因**: `PruneDeletedWorkspaceFiles` が
  1. `IsOpenUri()` で判定（**ロックを取ってすぐ離す**）
  2. ループで `project.RemoveFile()`
  の**2 つのクリティカルセクション**だった。間に `didOpen` が入れる。
- **修正**: `RemoveUnlessOpen(candidates, remove)` を追加し、
  **判定と削除を同じ `_openUrisLock` の中で**行う（`WithOpenUriRegistration`
  と同じロック）。`didOpen` が先なら skip、後なら再登録されるので**どちらでも
  バッファが勝つ**。
- **テストの教訓（重要）**: この種の TOCTOU は**並走テストでは捕まらない**。
  `rescan` と `didOpen` を同時に走らせるテストを書いたが、**バグを戻しても
  通った**（窓が数命令幅）。→ `PruneUnderTheOpenLockTests` で**構造**を固定:
  同一 `lock` 内／判定が削除より前／prune が `RemoveFile` を直接呼ばない。
  **修正を戻すとこのテストは落ちる**ことを確認済み。
- `DeletedFileVsDidOpenTests` は振る舞い側（open は残る／closed は消える／
  交互実行で不変条件）。

### フォームは未確認入力を保持する (確定)

- **症状**: フォーム入力中に**古い応答で入力値とカーソル位置が巻き戻る**。
- **原因**: 1 打鍵ごとに要求を出し、応答は**順不同で返り得る**。`uiRenderer.js`
  は応答ごとに `render()` で **DOM を全破棄→再構築**し、
  `field.value = node.value`（サーバ値）を書いていた。よって
  **最後の打鍵より前に作られた応答**が古いテキストを書き戻し、caret も
  末尾へ飛ぶ。
- **修正**（`uiRenderer.js`）:
  - `PENDING_INPUT[nodeId] = { value, selectionStart, selectionEnd }` を
    `input` で記録し、**サーバ値より優先**して復元。サーバ値と一致したら破棄
    （往復が追いついた合図）。
  - `FOCUSED_INPUT` を再構築**前**に覚え、**後**に `.focus()` と caret を復元。
  - `RENDER_SEQ`: `message.seq` が画面のツリーより古ければ**捨てる**
    （seq は任意。無いホストは常に最新として扱う＝ワイヤの新要件にしない）。
- **タイトル**: `uiView.js` が `params.title` を
  **`documentFree` 分岐の中だけで**設定していたため、node 経由・editor 経由の
  起動でタイトルが落ちていた。→ **分岐より前**で設定。

### メニュー id は実行時に取得する (確定)

- **症状**: wrapper が足したメニュー行をクリックすると
  **"command not found"**。
- **原因**: `hierarchy.js` が `GENERATED_HIERARCHY_MENU_IDS` を**手書き**で持ち、
  テストが C# カタログと比較していた。リポジトリ外（wrapper の設定）が行を
  足すと、`package.json` には載るが**クライアントは command を登録しない**。
- **修正**: **実行時に取得**する。
  - サーバ: `rtl/hierarchyMenuCommandIds` → `HierarchyMenuManifest.CommandIds()`。
  - CLI: `--hierarchy-menu-command-ids`（server / wrapper 共通の
    `LspManifestTools`）。
  - クライアント: `registerGeneratedMenuCommands()` が取得して登録。
    取得は**非同期・非ブロッキング**で、失敗しても QuickPick フォールバック
    （"Show Menu…"）で行は動く。成功するまで push のたびに再試行。
  - `GENERATED_HIERARCHY_MENU_IDS` は**撤去**。テストは
    「コピーを持たない／要求する／応答が manifest と一致する」に反転。

### push はファクトリで購読する (確定)

- **症状**: ModuleInstance をクリックしても RtlHierarchy の下層が展開されない。
- **真因**: `VerilogItem.PresentationChanged` は**アイテム上のイベント**。
  `LspHandler` は `core.PresentationChangedNotification = ...` と**代入しただけ**で、
  **どのノードのイベントにも購読していなかった**。`PresentationChanged +=` は
  リポジトリ全体で **0 件**。`NotifyPresentationChanged()` は
  **空の購読リストに発火**し、`rtl/hierarchyInvalidated` は**一度も飛ばなかった**。
  `VerilogTreeUpdater` のドキュメントは「language server は LspHandler から
  購読する」と書いており、**実装漏れ**（コメントだけが先にあった）。
- **修正**: `VerilogItemFactory` のコンストラクタに `presentationChanged` を追加し、
  `Adopt()`（**全ノードが通る唯一の場所**）で購読する。
  新しいノード種別が購読を忘れることが**構造的に不可能**になる。
- **同期で push する**。`LspStreamWriter` がフレームを直列化するので追加スレッド不要。
  **非同期（`Task.Run` + 遅延）にすると壊れる**：テストが通知を素の
  `List<string>` に集めており、`List.Add` はスレッドセーフでないため
  取りこぼし/破損が起きる（実測: `RuleSetTests` が落ちた）。
- **間引かない**。「もう push したから」と落とすのが、まさにレベルが見えない原因。
  クライアント（VS Code）側が tree change event をまとめるので、burst は 1 回の再描画。
- テスト: `HierarchyPushTests.ALevelThatLandsDuringAClick_ReachesTheClient`
  - **クリック前の件数から数える**（`initialize` が既に 2 回 push するので、
    「0 件でない」では購読を外しても通ってしまう — 実際に最初は見逃した）。
  - 購読を外すと**落ちる**ことを確認済み。

### 要求は並行、通知は順序どおり (確定)

- **症状**: parse に入っている間、他のコマンドを受け付けない。
- **真因**: `LspServerHost` の `while` ループが `TryHandleRequest` を**同期呼び出し**。
  ハンドラが返るまで次のメッセージを**読まない**。
  さらに `rtl/reparse` の Phase 1 が**要求スレッドで** parse していた。
- **修正**:
  - `initialize` / `shutdown` **以外のリクエストを `Task.Run` で並行実行**。
    この 2 つだけは「何も走る前に答える」必要があるので**インライン**。
  - **通知はインラインのまま**。`didChange` → その parse という**順序が意味を持つ**。
  - `rtl/reparse` の Phase 1 を**背景化**（`ReparseLevelInBackgroundFor`）。
    応答は即返り、レベルは push で届く。`TryMaterializeClickedLevel` は削除。
- **テスト側の追随**: Phase 1 が同期でなくなったので、
  `WaitForPendingLevelParses()` を挟む（`InstanceParseRetryTests` 2 件 /
  `HierarchyWalkPhasesTests` 2 件）。実クライアントは push で知るので待たない。

### ノード列挙でワークスペース索引を回さない (確定)

- **症状**: 要素が多いと 1 parse 1ms でも秒間数十 parse しか出ない。
- **真因**: `GetTreeNodeChildren` が**ノード 1 つにつき 1 回**
  `EnsureWorkspaceIndexed()` を呼び、それが `project.Files` を**全走査**していた。
  しかも `InMemoryProject.Files` は **get のたびに `new List<>`** する実装。
  → **O(ノード数 × ファイル数)** + ノード数ぶんの List 確保。
  1000 ファイル / 1000 ノードで 100 万回の辞書引き。
- **修正**: ノード列挙から `EnsureWorkspaceIndexed()` を**撤去**。
  索引は**ワークスペースレベルの出来事**（ファイル出現 / root 判明）で行う:
  `IndexFiles`（initialize / rescan）、`LoadWorkspaceFiles`。
  個々のファイルは `EnsureBuiltForResolve()` が歩く経路で昇格させる。
  `EnsureProjectIndexed` は `FilesInternal` を直接回すよう変更（アロケーション無し）。
- **注意**: これを `Rebuild()` の中に置くと**フル parse の 2 パス目が壊れる**
  （前方参照が全部未解決になる）。触るなら `HandleReparse` 側で。

### walk の parse 判断 (確定)

- **4 つの規則**。3 つが「仕事をしない」話なので混同しやすい。区別して扱うこと。
  1. **内容の同一性は常に優先する**。`ParsedDocument.KeyGenerator`
     （file + module + parameter override）は**内容**を指すので、
     同じキー = 同じ parse 結果。**どのパスでも照合する**（All Items 含む）。
  2. **Parse 済み判定は parse を飛ばすだけで、下方探索は続ける**。
     「このノードは再 parse しない」と「この下は見ない」は**別の答え**。
  3. **クリックは置き換えた walk を cancel する**（別ファイルでも）。
     ユーザーの選択は 1 つしかない。
  4. **全体 re-parse は途中で止めない**。部分的な設計は「遅い」ではなく
     「間違った答え」（compile file list）。
- **① KeyGenerator は全パスで照合**
  - 以前: `ParseInstanceNode` の cache 照合が
    `if (!IgnoreReparseRequest && ... GetInstancedParsedDocument(key) ...)`。
    **All Items のときだけ無効化**されていた。
  - 誤りの理由: All Items が信じないのは**スタンプ**（「前回 parse から
    テキストが変わっていない」）であって、**内容の同一性ではない**。
    同じキーの再 parse は**同じ結果を出すだけ**で、ユーザーが頼んだことではない。
  - 結果: All Items でも**同じ内容は 1 回しか parse しない**。
    fan-out（`leaf u_a/u_b/u_c`）で `InstanceParseCount == 1` を固定。
    `IsInstanceParseFresh`（cache のテキスト比較）があるので、編集前の
    cache entry は再利用されない。
- **② skip は parse だけ、探索は続ける**
  - 以前: `WalkFileToLeaves` 冒頭に**ファイル単位**ガード
    （`!IsIndexOnly && !ReparseRequested && IsInstanceTreeCurrent`）があり、
    **`return 0` で下方を打ち切っていた**。
  - 粒度が誤り: そのファイルは歩いたが**下のノードだけ stale**、という状態を
    表現できない。「ここに来たことがある」しか言えないガードは、
    必要な仕事を隠すだけでなく**探索ごと止める**。
  - 撤去して、判断は**ノード単位**（`ParseInstanceItem` の
    `IsInstanceParseCurrent`）だけにした。`return` しても呼び出し側は子へ進む。
  - All Items では stamp を信じず（正しい）、**cache から引き直して再スタンプ**する
    （`ParseInstanceNode` は cache hit なら lookup だけ）。
- **③ クリックの cancel 単位は「置き換えた walk 全部」**
  - 以前: `StartHierarchyWalk` の既定キーが **`root.Uri`** だったので、
    **別ファイルのノードをクリックしても前の walk が生き残った**。
  - 修正: キー無し（＝クリック）は `CancelAllHierarchyWalksLocked()` で
    **走っている walk を全部 cancel**。キー付きはグループ単位（従来どおり）。
  - 理由: ユーザーの選択は 1 つ。放棄した walk は誰も待っていないのに、
    新しい walk と **parse semaphore を取り合う** = 「いつまでも終わらない」。
  - **撤回した案**: 「別ファイルの walk は殺さない」。`:501-513` のコメントは
    この判断だったが、ユーザー要件（別 Node クリックで cancel）と逆なので撤回。
    複数 walk を本当に並走させたい呼び出し（テスト・全体パス）はキーで言う。
- **④ 全体 re-parse は止めない**
  - `AnalyzeHierarchyFor` → `WalkAllHierarchiesToLeaves` は
    `CancellationToken.None` で**同期実行**。クリックの cancel は届かない。
  - `AnalyzeHierarchy` が `OperationCanceledException` を握るのは
    「呼び出し側がトークンを渡した場合」の保険。
- テスト:
  - `HierarchyWalkDecisionTests`（4 件）: skip しても下方に届く / All Items でも
    cache を使う / fan-out は 1 parse / 全体パスはクリックで止まらない。
  - `HierarchyWalkKeyTests`: `AClick_CancelsTheWalkItReplaced_EvenInAnotherFile` /
    `WalksOnDifferentKeys_DoNotCancelEachOther` に置き換え。
  - `InstanceParseCacheTests` / `ReparseRequestTests`: 「All Items は parse 回数が
    増える」から「**visit はするが parse 回数は増えない**」に反転。

### 行のテキストは「読める場所」に出す (確定 — 上の Parse All Items の修正を訂正)

- **症状**: RTL Hierarchy 右クリック → Simulation → **Simulation Setup (files)**
  でファイルリストが**表示されなくなった**。
- **原因**: 上の「Parse All Items の結果はログへ」で `hierarchy.js` の
  `result.text` 分岐を **`provider.log(...)` だけ**にした。この分岐は
  **Simulation Setup と共用**なので、こちらまで
  **OutputChannel に書くだけ**になった。OutputChannel は**開かないと見えない**ので、
  行は「何も起きない」ように見えた。
  **教訓**: 「ログに出す」は「表示する」ではない。**共用の分岐を片方の都合で
  握りつぶすと、もう片方が無反応になる**。
- **2 つの誤案（両方とも実際に踏んだ）**:
  1. `openTextDocument({ content })` … **untitled をアクティブ列に開く**ので、
     作業中のファイルが**置き換わる**（元のバグ）。
  2. `provider.log(...)` だけ … **見えない**ので行が無反応（今回のバグ）。
- **正解**: **読み取り専用ドキュメントを「隣」に出す**。
  - `TextDocumentContentProvider`（scheme `systemverilog-result`）で提供する。
    VS Code は非 file scheme に書き込み経路を持たないので、**自然に読み取り専用**。
  - `showTextDocument(doc, { preview: true, viewColumn: ViewColumn.Beside })`。
    **beside** で作業中ファイルが残り、**preview** でタブが溜まらない。
  - 行ラベルから 1 ドキュメント（`/Simulation_Setup__files_`）なので、
    **同じ行を再度実行すると前の答えを置き換える**。
  - **ログ行も残す**（要求と結果を並べて読める）。
  - provider の登録は `registerHierarchy` の中（階層の唯一の入口なので、
    行が動けるときだけ provider が存在する）。登録しないと**全結果が空文字**に
    なり、また無反応に戻る。
- テスト: `WebviewScriptTests.Hierarchy_ShowsAMenuRowsTextInAReadOnlyDocumentBesideTheEditor`
  - `openTextDocument({` を含まない（untitled の再来を禁止）
  - `registerTextDocumentContentProvider` を含む
  - `await showResultText(result.title, result.text)` を含む（**表示**している）
  - helper 本体に `preview: true` と `ViewColumn.Beside` がある
  - `registerResultDocumentProvider(context)` で登録している

### Parse All Items の結果はログへ (確定)

- **症状**: Parse All Items を実行すると**テキストタブが開き**、作業中のファイルが
  置き換わる。
- **原因**: 行が複数行テキストを返し、クライアントが
  `openTextDocument({ content: result.text })` で **untitled を開いて**いた。
  「結果はドキュメントで見せる」という `hierarchy.js` の初期設計が残っていた。
- **修正**: **結果は OUTPUT** として扱う。
  - サーバは `Global.AppendLog` に要約を書く。行は**テキストを返さない**。
  - クライアントは `result.text` を**ログに出すだけ**。この分岐は
    **Simulation Setup 用に残す**ので、同じ問題が別の行から戻らない。
    > **⚠ この判断は誤りだった（訂正済み）。** 「ログに出す」は「表示する」では
    > ないので、**Simulation Setup のリストが消えた**。
    > 正しくは**読み取り専用ドキュメントを beside に出す**。
    > 上の「行のテキストは『読める場所』に出す (確定)」を見ること。
  - `NavigateNodeMenuBuilder` は、フックの**戻り値ではなく有無**で
    「このホストは re-parse できない」を判断する（**呼ぶこと自体が仕事**）。
- **テストの教訓（2 回踏んだ）**:
  1. `Global` のログキューは**プロセス全体**。あるテストが `Enabled = true` に
     したり `Drain` したりすると**並走する他のテストの観測を壊す**
     （実測: `ParseLogLineTests` が「walk が何も書かなかった」で落ちた）。
     → ログ内容は**構造**（ソースに `Global.AppendLog(` と
     `"Parse All Items: "` があること）で固定する。
  2. 新しいテストが既存のフレーキーを誘発していないかは**全体実行で確認**する
     （単独実行だけで判断しない）。

### parse するかはサーバが決める (確定)

- **原則**: **クライアントは parse の連鎖・parse 済み判定に関わらない**。
  UI に徹し、**ノードクリック / 強制 reparse 要求時に parse request を送るだけ**。
  「parse すべきか / どう連鎖させるか / どう止めるか」は**全てサーバが握る**。
- **なぜクライアントでは正しくならないか**（3 つ、いずれも実害）:
  1. **parse cache が見えない**。サーバは `ParsedDocument.KeyGenerator`
     （`project/path:module:PARAM=value,...`）で parse 結果を共有するので、
     diamond / fan-out は**1 回の parse で足りる**。クライアントには
     「2 つのノードが同じ内容を指す」ことを知る手段が無い。
  2. **依存の世代が見えない**。`ResolutionGeneration`（project の
     `TextChangeGeneration`）は、あるファイルの追加・変更・削除が
     **別ファイルの解決結果**を変えることを捉える。version だけでは足りない。
  3. **親の編集が見えない**。印を「インスタンス先モジュールの version」で
     付けていたので、**親ファイルで parameter override を変えても印が古くならない**。
     再クリックで parse が skip され、**古い override の色/診断が残った**。
- **サーバ側の持ち物**:
  - `_appliedSelection`（selection の同一性）+ `_appliedSelectionVersion` +
    `_appliedSelectionGeneration`。`IsSelectionApplied(identity)` が
    「今のテキスト・今の世代で、この selection を既に表示しているか」を答える。
    **index parse は常に false**（body を読んでいないのでクリックを満たさない）。
  - selection の同一性は **`rtl/reparse` が運ぶ座標そのもの**:
    `"file"` または `"instance|parentUri|a.b"`。**module 名/override から
    逆算しない**（解決することがクリックの目的なので、解決しないと作れない
    同一性は「省くための判定」に使えない）。
  - 応答の `parseKey` は `KeyGenerator` の値（表示中の parse の実体）。
    **クライアントはこれで判断しない**。診断用。
- **強制 reparse**: `rtl/reparse` の `force`。ビュータイトルの refresh が送る。
  「変わっていない」という結論をユーザーが拒否している要求なので、
  サーバは cache も stamp も無視して parse する（`Parse All Items` と同じ理屈）。
- **罠（実測）**: 素の file parse のショートカットを **`Rebuild()` の中に置いてはいけない**。
  `Rebuild()` は**フル parse の 2 パス目**でもあり、そこは**変更のないテキストを
  再 parse して前方参照を解決する**のが役目。中に入れたら
  `ParallelFullParseTests` の 3 件が落ち、**前方参照が全部未解決**になった。
  置き場所はクリック経路（`HandleReparse`）。
- **クライアントに残るもの**: selection / `expandedKeys` / `caretByKey`（＝UI の状態）。
  `nodeKey` はこの 3 つと `TreeItem.id` / label URI にだけ使う。
- テスト: `ReparseDecisionTests`（4 件）
  - 同じノードの連続クリックは parse しない（parse 回数と `parseKey` で固定）
  - **別ノードのクリックは必ず parse する**
  - `force` は変化が無くても parse する
  - file ノードのクリックは重複を skip するが、**編集後は parse する**
  `WebviewScriptTests.HierarchyClient_SendsTheClickAndKeepsNoParseState` が
  **クライアント側の parse 状態の再来を禁止**する（`DoesNotContain`）。
- **あわせて既存のフレーキーを 1 件修正**: `CrossProjectInstanceParseTests` だけが
  `WorkspacePreparationTestWait.WaitForPrepared` を呼んでおらず、**背景の
  workspace scan とクリックが競合**していた（クラス単独では合格、同時実行で
  3 件中 1 件が毎回違うテストで落ちる）。待つようにして決定化。

### 再 parse はノード単位でまとめる (撤回 — 上の「parse するかはサーバが決める」が正)

- **症状**: rtl hierarchy のノードをクリックすると**同じものが何度も parse され、
  なかなか終わらない**。
- **原因は 2 段**。どちらも「1 クリック = 1 parse」を壊していた:
  1. **1 クリックが再 parse 経路に 3 回届く**。`onDidChangeSelection` /
     `onDidExpandElement`（子を持つノードは**expand と選択の両方**が起きる）/
     `TreeItem.command`（`openHierarchyNode` / `revealInEditor`）が
     それぞれ `rtl/reparse` を送っていた。
  2. **自分の出力で自分が再起動する**。`reparseAndRefresh` の末尾の
     `refreshTree()` が選択を動かし、それが同じノードとして戻ってくる。
     経路 1 を塞いでもこれが残ると**止まらない**。
- **旧実装の誤り**: `revealInFlight` の**直列チェーン**で対処していた。
  重複を減らすどころか、**別ノードのクリックまで前のノードの parse を待たせて**いた。
  「他のノードの操作は引き続き処理する」という要件を満たしていなかった。
- **修正（ゲートはキー単位、グローバルロックにしない）**:
  - `_reparseInFlight`（node key → 実行中 promise）: 実行中なら**その promise に合流**。
    二重送信しない。**合流した側は再描画もしない**（再描画が再入の元なので）。
  - `reparsedKeys`（node key → **その parse を始めた文書 version**）:
    同じ version なら**何もせず return**（再描画もしない）。これが再入ループを切る。
    値が version なのは、**編集したら自動的に古くなる**ようにするため。
    恒久的な「済み」フラグにすると、編集後のクリックが parse されなくなる。
  - 失敗時は**マークしない・再描画しない**（失敗した parse を「済み」にすると
    二度と取り直せない。`instance parse の失敗を current として刻印しない` と同じ罠）。
- **他ノードは待たせない**: ゲートはキー単位。ただし**同一ファイル内だけ**
  `_reparseChain`（uri → 直前の run）で直列化する。サーバは
  「そのインスタンスとして」parse するので、同一ファイルへの同時要求は
  **最後に終わった方の結果がビューに残り得る**。別ファイル同士は待たない。
- **折り畳んで再展開したら再 parse**: `onDidCollapseElement` で
  `invalidateReparse(element)`。**部分木ごと**消す（collapse は子も閉じるので、
  再展開したら子も parse し直す必要がある）。キーの prefix 一致で消す。
  明示 refresh（`refresh()`）は全消し。
- **撤回した案**: 「`refreshTree()` の再描画をやめる」。再描画は
  「クリック→編集で子が出ない」を直した機構そのものなので戻せない。
  再入は**再描画ではなく parse の側**で止める、というのが今回の結論。
- テスト: `WebviewScriptTests.HierarchyReparse_IsCoalescedPerNode_AndReParsesAfterCollapse`
  - `_reparseInFlight` / `reparsedKeys` があり、キーが `nodeKey()` であること
  - `reparseAndRefresh` が**ノードを受ける**こと、ゲートが 2 つあること
  - **`client.request('rtl/reparse'` が本体に 1 回だけ**であること
  - `refresh()` が `invalidateReparse()` を呼ぶこと
  - collapse が `invalidateReparse(e.element)` を呼ぶこと
  - 部分木の削除が `startsWith(` であること
- テスト **718 件合格**、`dotnet build` 0 エラー。
  `WorkspaceHierarchyTests.ExpandBeforeBackgroundParseFinishes_ShowsInstances` は
  **変更を退避した状態でも落ちる**既存フレーキー（単独実行では合格）。

### 行クリックは該当 word を選択する (確定)

- **要件**: Connection Check の行をクリックしたとき、text を開くだけでなく
  **該当する word を選択状態**にする。
- **原因**: `reveal` アクションが `Line` / `Character` しか運んでおらず、
  ホストは `editor.selection = new Selection(pos, pos)` で
  **キャレットを置くだけ**だった。1 行に識別子が複数ある行
  （`assign net = other;`）では、どれを指しているのか見て分からず、
  **次の打鍵が別の識別子を編集する**。
- **修正**: **長さを 4 層に通す**。層ごとに別の型なので、途中で落ちやすい。
  | 層 | 追加したもの |
  |---|---|
  | パーサ | `ConnectionCheckEndpoint.Length` ← `WordReference.Length` |
  | UI 契約 | `HostAction.Length` |
  | wire | `UiWireAction.Length` + `ToWireActions` の転送 |
  | client | `reveal(..., length)` → `openAt(..., length)` → `Selection(start, end)` |
- **テキストから語境界を再導出しない**: パーサが**その参照の長さ**を既に持っている。
  ホスト側で識別子文字を走査すると、`\escaped` 名や `$` を含む名前で
  パーサと食い違う第 2 の意見になる。
- **罠（実測）**: `new vscode.Position(line, character + length)` は
  **行末を超えると例外**を投げる。フォームは**古い parse** から作られているので、
  その後にファイルが縮んでいることがある。必ず
  `Math.min(start.character + length, doc.lineAt(line).text.length)` で
  **クランプ**する。古い長さは「先頭にキャレット」へ**縮退**させ、例外にしない。
  （コメントに「クランプする」と書きながら実装を忘れており、テストで気づいた。）
- **注意**: `openAt` の引数が 7 個になった。**末尾に足す**こと
  （`savedSelection` / `viewColumn` の位置を動かすと、階層側の既存呼び出しが
  別の意味でコンパイルを通ってしまう）。

### フォームの行はエディタ列に開く／ナビゲーション行は状態を持たない (確定)

- **症状 ①**: Connection Check は Form と text が**横並び**で開くのに、
  **行をクリックすると 1 列に潰れる**（Form が消える）。
- **原因 ①**: `openAt` が `showTextDocument(doc, { preview: false })` と
  **列を指定していなかった**。VS Code の既定は**アクティブ列**で、フォームは
  `ViewColumn.Beside` で開いた直後なので**アクティブ列＝フォームの列**。
  結果 text がフォームを置き換えた。
- **修正 ①**: `openAt(..., viewColumn)` を追加 → コマンドが `target.viewColumn`
  を転送 → `uiView.js` の `textColumn(panel)` が**パネルの 1 つ左**を返す
  （エディタはパネルの左にいる）。
  > **罠（実測）**: `ViewColumn.Beside` を返してはいけない。Beside は
  > 「**アクティブ列の隣**」で、クリック後のアクティブ列は**パネル自身**。
  > よって 3 列目ができて、横並びは直らないまま列だけ増える。
  > **列はパネルの `viewColumn` から導出する**。
- **症状 ②**: 行の色が**薄い**。
- **原因 ②**: `UiSelectionModel.StateOf(currentValue, result)` が
  `UiState.Empty` を返し、CSS `.state-empty { opacity: 0.5 }` が
  **行全体（色付き run を含む）**を半透明にしていた。
  `StateOf` は「今書かれている値」と「書く値」を比べる＝
  **書き込む行にしか答えられない質問**。移動先でしかない行は
  `CurrentValue` も候補も無いので必ず `Empty` になっていた。
- **修正 ②**: ナビゲーション行は `UiState.None`（`UiState` の
  「状態を持たない行」）。`None` は CSS クラスに落ちないので減光されない。
  `StateOf` 自体は**変えない**: 決定行（auto-connect / port connection）では
  正しい規則なので、呼び出し側で「決定行かどうか」を分ける。
- テスト:
  - `UiSelectionViewTests.ANavigationRow_HasNoDecisionState`
    （`select:0` の state が Empty/Rejected/Kept の**どれでもない**、
    かつ run の `Tone` が残っている）
  - `WebviewScriptTests.Form_OpensTextInTheEditorColumn_SoTheLayoutStaysSideBySide`
    （`openAt` が column を受け取る / `textColumn(panel)` / `own - 1` /
    `return vscode.ViewColumn.Beside;` を**含まない**）
- **`Assert.Null(row.State)` にしないこと**: `None` は `UiState.None` として
  **値を持つ**（`null` ではない）。「減光される状態か」を問うのが正しい。

### フォームの行クリックは階層ノードのクリックと同じ経路を通す (確定)

- **要件**: Connection Check の行をクリックしたとき、
  ① 新しい tab ではなく **RtlHierarchy のノードクリックと同じ挙動**
  ② `minimalFileOpen` なら**単一ファイル**
  ③ **RtlHierarchy 上でもそのインスタンスが選択状態**
  ④ テキストを開いても**フォーカスはフォームに残る**
  ⑤ 行の**色をコードと同じ**に
- **① ② の修正: 開く経路を 2 本にしない。**
  フォームは `reveal()` で自前の `showTextDocument` をしていた。これを
  **`systemverilogLsp.openAt` コマンド**（`hierarchy.js`）に置き換えた。
  `openAt` は既に minimal open（`closeOtherEditors`）/ caret 復元 / 再 parse を
  持っているので、**呼ぶだけで 3 つとも揃う**。
  > **教訓**: 「同じ挙動にしたい」と言われたら、**同じ関数を呼ぶ**のが正解。
  > 3 つの挙動をフォーム側に写すと、必ずどれかが取り残される
  > （実際 `minimalFileOpen` だけが効いていなかった）。
- **③** は既存の `selectHierarchyNode` が既に満たしていた
  （`view.reveal(node, { select: true, focus: false, expand: true })`）。
  **`focus: false` は意図的**: ここで tree にフォーカスを渡すと ④ と衝突する。
- **④ の修正: アクションの「後」にフォーカスを戻す。**
  `panel.reveal(panel.viewColumn, false)` をアクションループの後に置く。
  **前に置いても効かない**（エディタを開くのがフォーカスを奪う操作そのもの）。
  `closePanel` の行は `return` してから抜ける（破棄済み panel を reveal しない）。
  `reveal` の第 2 引数 `false` は「フォーカスを移すが、タブはアクティブにしない」。
- **⑤ の設計: 文字列では色の切れ目を運べない。**
  `UiSelectionForm.RenderRow` は `Func<UiSelectionRow, string?, string>` で、
  **1 本の文字列**しか返せない。`DRIVER assign top.u_mid mid.sv:42` は
  4 種類の色を持つので、文字列から run に戻す＝**パーサが済ませた
  トークン化をやり直す**ことになる。そこで:
  - `UiSelectionForm.RichRow`（`Func<UiSelectionRow, UiNode?>`）を新設。
    `UiSelectionView` は **`RichRow` → `RenderRow` の順**に試す（色の方が情報が多い）。
  - `ConnectionCheckForm.BuildRichRow` が run を組む。
    `UiText.Tone` は `VerilogColorType`（パーサのパレットそのもの）。
  - **色は推測しない**。signal の色は `ConnectionCheckBuilder.ColorAt` が
    `IVerilogTextDocument.GetColorSpans()` から**その位置を覆う span** を読む。
    `VerilogColorType` をテキストから決めると、エディタの強調表示と
    食い違う第 2 の意見になる。
  - `RenderRow` は**残す**（色を描けないホスト用）。両者が**同じ語順**に
    なるよう、同じ 4 片から組む。
- **テストの落とし穴（実測）**: `ConnectionCheckTests.cs` は
  `PluginVerilogAvailable != true` のチェックアウトで **`<Compile Remove>` される**。
  そこに足したテストは**ビルドも実行もされない**（`--list-tests` に出ない）。
  実効のあるテストは **`UiProtocolTests`**（ハンドラ経由）と
  **`WebviewScriptTests`**（JS 構造）に置いた。

### typedef は unresolved に出さない (確定)

- **症状**: Simulation Setup (files) の `unresolved` に **typedef した type 名**が出る。
  実測（`SimulationSetupTypedefTests` を直す前に走らせた出力）:
  ```
  module top;
    typedef struct packed { logic a; } payload_t;
    payload_t payload;
  endmodule
  ```
  → `unresolved: ["top.sv:payload_t"]`。`typedef logic [7:0] byte_t;` も
  `["top.sv:byte_t"]`、`typedef byte_t word_t;` も `["top.sv:word_t"]`。
- **原因**: `SimulationSetup.AppendClassInstance` が
  `UserDefinedVariable.DataType is UserDefinedType` を**クラス参照と同じ枝**で扱い、
  `UserDefinedType.Typedef.Name`（**別名**）を `UnitNameSpace` に問い合わせていた。
  - `UnitNameSpace` が持つのは **コンパイル単位スコープの宣言だけ**
    （`VerilogParser.RegisterRootElements` が root の要素を入れる）。
    モジュール / インタフェース / クラス**内**の typedef は**決して入らない**。
  - 見つからない → `AddUnfoundModule` → `unresolved`。
    つまり**モジュール内 typedef は 100% 誤報**だった。
  - 加えて struct / enum / vector の typedef は**別のコンパイル単位を指さない**。
    別名はコンパイル中のファイル内で完結するので、集める対象も報告する対象も無い。
- **修正**: `AppendTypedefTarget` を新設し、**別名の先の型**まで辿る。
  | 別名の先 | すること |
  |---|---|
  | `Class` / `InterfaceClass` | その**クラス自身の名前**で `AppendClass` |
  | 別の `UserDefinedType` | 再帰（`visited` で循環を止める） |
  | それ以外（struct / enum / vector / event） | **何もしない（報告もしない）** |
- **罠（実測で踏んだ）**: クラスを typedef したとき、`AppendClass` に
  **別名を渡してはいけない**。`typedef c c_alias_t;` で `c_alias_t` を引くと
  また `UnitNameSpace` に無いので `top.sv:c_alias_t` が残る。
  **クラス側の名前**（`c`）を渡す。
- **「報告しない」が正しい理由**: typedef はパーサが**宣言を見て作った**ものなので
  必ず解決している。「未解決の名前」には**なり得ない**。
  報告すべきは**別名の先のクラス**だけで、それは `AppendClass` が担当する。
- テスト `SimulationSetupTypedefTests`（6 件）:
  1. module 内 struct typedef → unresolved なし
  2. module 内 vector typedef → unresolved なし
  3. 連鎖 typedef → unresolved なし
  4. **クラス型の変数**はクラスファイルを集める（既存の目的を壊していない）
  5. **クラスを typedef した変数**もクラスファイルを集める
  6. **本当に無いモジュール**は今も報告する（報告自体を殺していない）
  4〜6 が「直しすぎ」を防ぐ向き。**765 件合格**、`dotnet build` 0 エラー。
- **全体実行で 1 件落ちる件は今回の退行ではない（実測で確認）**:
  全体実行のたびに**違う 1 件**が落ちる（`FanOutDescentTests` /
  `InstanceParseCacheTests` / `ExpandBeforeBackgroundParseFinishes` /
  `DidChangeWatchedFiles_PushesHierarchyInvalidated`）。いずれも**単独実行では合格**。
  **`SimulationSetup.cs` の修正を戻して全体実行**すると
  `ExpandBeforeBackgroundParseFinishes_ShowsInstances` が**同じように落ちた**
  （同時に typedef の新テスト 5 件が落ちて、テストがバグを捉えていることも確認）。
  つまり**並列実行時の既存フレーキー**で、この修正とは無関係。
  迷ったら「修正を戻して全体実行」で切り分けるのが確実（単独実行だけでは判断できない）。

### Simulation Setup の unresolved は 2 パス目で消す (確定)

- **症状**: RTL Hierarchy の右クリック → Simulation → Simulation Setup(files) で
  **`unresolved` が大量に出る**（実在するモジュールまで）。
- **原因**: `ParsedDocument.UnfoundModules` は**パース時に記録され、後で解決されて
  も消えない**。消えるのは**新しい parse 結果に置き換わった時だけ**。
  依存より先にパースされたファイルは、初回パースで未登録の名前を記録し、
  **セッション中ずっと**その一覧を保持する。`SimulationSetup` はそれをそのまま
  表示する。
- **walk だけでは直らない**: `WalkFileToLeaves` は `EnsureBuiltForResolve` を呼ぶが、
  **full parse 済みのファイルには no-op**。だから walk が後から依存をパースしても、
  先にパースされたファイルの unfound 一覧は誰も見直さない。
- **修正**: `WalkAllHierarchiesToLeaves` の**最後**に `ReparseUnresolved` を追加。
  全ファイルを歩き終えた後（= 全宣言が登録済み）、`UnfoundModules` を持つファイルを
  `Rebuild()` する。**workspace parse (`ParseFiles`) の 2 パス目と同じ考え方**を、
  順序が依存順でない walk に適用したもの。
- **実測**: index pass なしで `top → mid → leaf` を依存順（`top` が先）に置くと、
  修正なしで **`top.sv still reports unfound: [mid]`**、修正ありで **0 件**。
- **`PeekParsedDocument` を使う**: `ParsedDocument` getter は build するので、
  このパスが自分で parse を始めてしまう。
- **本当に無いモジュールは報告され続ける**（`AReallyMissingModule_IsStillReported`）。
  無条件にクリアすると壊れた設計を隠すので、**再パースで自然に消える**形にした。
- テスト: `SimulationSetupUnfoundTests`（2 件）
  - `AChain_ReportsNoUnresolvedModules`（**index pass なし**が再現条件。
    index pass があると名前が先に登録されて unfound が出ない）
  - `AReallyMissingModule_IsStillReported`（逆方向）
- **注意**: `ParseEngine` は同一ファイル内で 2 パス回すが、**他ファイルの登録は
  待たない**。だからファイル間の順序問題はエンジンでは解けず、呼び出し側の
  2 パス目が要る。

### walk はパス上の循環で止める (確定)

- **症状**: `WalkBelow(...)` のフレームが延々続いてハングする（ユーザー報告の
  スタックトレース）。スタックが尽きれば **Stack overflow でプロセスが落ちる**。
- **原因**: **インスタンスツリーが無限**になりうる。SystemVerilog は
  再帰インスタンスを許す:
  - 直接: `module a; a u_a(); endmodule`
  - 連鎖: `m0 → m1 → m0`
  再帰モジュールは**パラメータ化した深さの構造を作る正規の手法**なので、
  パーサが通すのは正しい。`WalkBelow` は深さ優先で無条件に再帰するため止まらない。
- **パースの問題ではない**: key 単位キャッシュにより**パースは 1 回**で済む。
  これは**走査**の問題。
- **修正**: `HashSet<string> ancestors` を持ち回り、
  **現在のパス上の identity** が既にあれば降りない。
  - identity は `IVerilogTreeNode.InstanceKey`（= path + module + overrides）。
    `ParsedDocument.KeyGenerator` と同じものなので、**「同じ内容 = 同じ
    identity」**という既存の規則をそのまま使う。
  - **パス上だけ**（全訪問済みではない）。兄弟で同じモジュールを 2 回
    instantiate するのは正常で、**2 回とも歩く必要がある**。
  - `try/finally` で `Remove` するので、戻った後は兄弟に影響しない。
  - ノードが instance でない場合は `RelativePath + "|" + Name` にフォールバック。
- **再帰が正当に停止する場合を切らない**: パラメータが毎段変わる再帰
  （`a #(.N(2))` → `a #(.N(1))`）は **identity が違う**ので歩き続ける。
  切るのは**完全一致の繰り返し**（= 本当に無限な instantiation）だけ。
- **実測**: ガードを外すと
  `Stack overflow at WalkNodeIdentity → InstanceKey → KeyGenerator` で
  **テストホストが落ちる**（= 報告された症状と一致）。入れると 4 件とも完走。
- テスト: `RecursiveWalkTests`（4 件）
  - `ASelfInstantiatingModule_WalkReturns`（`module a; a u_self(); endmodule`）
  - `ATwoModuleCycle_WalkReturns`（`m0 → m1 → m0`）
  - `ASiblingInstantiationOfTheSameModule_IsStillWalked`（**逆方向**。全訪問済み
    集合だとこれが落ちる）
  - `ABoundedRecursion_IsWalkedToItsEnd`（パラメータが縮む再帰を切らないこと）
- **注意**: 走査は**専用スレッド**で回している。スタックオーバーフローは
  プロセスを巻き込むので、テストホストごと落ちないようにするため。

### インスタンスパースは key 単位でキャッシュする (確定)

- **症状**: parse が延々終わらない。**二重投入ではない**（ノード数・パース回数は
  `1 ノード = 1 パース` で整合していた）。
- **原因**: `instanceParsedDocuments`（キー = `ParsedDocument.KeyGenerator` =
  **path + module + overrides**）は `RegisterInstanceParsedDocument` で
  **書かれていたが、読まれていなかった**。`GetInstancedParsedDocument` の
  呼び出し元が 0 件で、`ParseInstanceNode` が毎回 `ParseInstanceAsync` を
  呼んでいた。つまり**同じ内容をノードごとに再パース**していた。
- **rtleditor の設計**（ユーザー指摘）: key 単位で 1 つの parsedDocument を
  sourceFile に登録し、**同じ key は二度パースしない**。ノードは別でも
  parsedDocument は共有。循環もこの key で管理していた。
- **修正**: `ParseInstanceNode` が key を作り、
  `GetInstancedParsedDocument(key)` を**先に読む**。fresh ならそれを返す。
- **fresh 判定は必須**: key に**テキストが含まれない**ので、依存を編集しても
  key は同じ。`IsInstanceParseFresh` が `cached.VerilogDocument.CreateString()`
  と現在のテキストを比較する。無いと編集が反映されない。
- **実測（ファンアウト 4×4 = 84 ノード、キーは 3）**:
  | | インスタンスパース回数 |
  |---|---|
  | 修正前 | **84** |
  | 修正後 | **3** |
  | キャッシュ読みを外す | **108**（テストが退行を検出） |
- **テスト**: `InstanceParseCacheTests`（4 件）
  - `AFanOutDesign_ParsesOncePerKey_NotOncePerNode`（84 ノード → 3 パース）
  - `TwoInstancesWithTheSameOverrides_ShareOneParse`
  - `TwoInstancesWithDifferentOverrides_EachParse`（**逆方向**。key に
    overrides が入っていることの固定。ファイル単位キャッシュだと通ってしまう）
  - `AnEditedDependency_IsParsedAgain`（fresh 判定）
- **罠**: `SetText(text)`（version 無し）は**バージョンを据え置く**（「既に持って
  いるテキスト」用、format-on-save など）。編集を模すときは
  `SetText(text, version)` を使う。据え置き版で書くと `didChange` が送らない
  状態をテストしてしまう。

### 背景 walk のキャンセルはキー単位 (確定)

- **症状（実測）**: `a0→…→a149` の背景 walk を走らせている最中に、
  **無関係な** `b0→…→b149` の walk を始めると、**A が中断**され
  `a149` が index-only のまま残る（`A finished = False` / `B finished = True`）。
  A と B は**ファイルを共有しない**ので、打ち消す理由が無い。
- **原因**: `_hierarchyWalkCancellation` が**グローバル 1 本**で、
  `StartHierarchyWalk` が**どんな walk でも**前の 1 本をキャンセルしていた。
- **修正**: `Dictionary<string, CancellationTokenSource> _hierarchyWalkCancellations`
  にし、**同じキーの walk だけ**を打ち消す。
  ```csharp
  internal void StartHierarchyWalk(HierarchyWalkRoot root, string? cancelKey = null)
  {
      string key = string.IsNullOrEmpty(cancelKey) ? root.Uri : cancelKey;
      lock (_hierarchyWalkLock)
      {
          if (_hierarchyWalkCancellations.TryGetValue(key, out var previous))
          { previous.Cancel(); previous.Dispose(); }
          cancellation = new();
          _hierarchyWalkCancellations[key] = cancellation;
      }
      ...
  ```
- **既定キーは root URI**。クリックの打ち消し単位は「同じファイルの木」なので、
  1 ファイル 1 walk が自然。**同一キーでの打ち消しは維持**（深い木を
  クリックで辿る時、打ち消さないと walk が積み上がる）。
- **`CancelHierarchyWalk()` はキーを見ない**（全 walk を止める）。
  これは「テキストが変わった」経路なので、**どの walk も stale**。
- **後始末は自分のエントリだけ消す**: 新しい walk が同じキーを置き換えている
  場合、無条件に消すと**走っている walk のハンドルを失う**（キャンセル不能）。
  `ReferenceEquals` で確認してから `Remove`。
- **テスト**: `HierarchyWalkKeyTests`（4 件）
  - `AnUnrelatedWalk_DoesNotCancelTheFirst`（**キーを無視すると 30s で落ちる**
    ことを確認済み。これが報告された不具合そのもの）
  - `WalksOnTheSameKey_SupersedeEachOther`（打ち消しを落としていないこと。
    こちらを入れないと「1 本しか走らせない」実装でも上のテストが通る）
  - `RepeatedWalksOnOneKey_LeaveOneRegistration`（辞書が増えないこと）
  - `AnEditCancelsEveryWalk`（`CancelHierarchyWalk` はキーを見ないこと）
- **`RunningHierarchyWalkCount`** を追加（テスト用）。

### 入れ子 build は深さで制限する (確定)

- **前回の誤り**: 「入れ子 build の禁止」を**並列パスのワーカー内だけ**に
  限定した（前景の展開を壊さないため）。だが **Simulation Setup の walk
  (`WalkAllHierarchiesToLeaves`) は並列パスではない**のでガードが効かず、
  連鎖が**無制限に再帰**した。実測:
  | 深さ | 結果 |
  |---|---|
  | 20 | ✅ 正常（`parsed=19`） |
  | **200** | ❌ **Stack overflow でプロセス落ち** |
  スタックトレースは
  `FindRootNamedElement → EnsureBuilt → BuildSymbols → parse → DataTypeFactory → DefinitionNameSpace.Get → FindRootNamedElement → …`
  の再帰。**並列かどうかと無関係に危険**で、症状が違うだけ（並列＝デッドロック /
  逐次＝スタックオーバーフロー）。
- **修正**: `AsyncLocal<int> _nestedBuildDepth` で**再入の深さ**を数え、
  `MaxNestedBuildDepth = 1` を超えたら build しない。
  ```csharp
  private bool MayBuildNow =>
      _buildingFile.Value is not { } outer      // 何も build していない
      || ReferenceEquals(outer, this)           // 自分自身（Rebuild→EnsureBuilt）
      || _nestedBuildDepth.Value < MaxNestedBuildDepth;   // 1 段までは許可
  ```
  **`_inParallelPass` は削除**（深さ制限が上位互換）。`RunAsBuild` が
  深さを増減する。
- **なぜ 1 段か**: 前景の展開は「`top` の子を出す = `mid` を解決する」ために
  **1 段必要**（0 にすると `WorkspaceHierarchyTests
  .ExpandBeforeBackgroundParseFinishes_ShowsInstances` が落ちる）。1 段で
  足り、かつ深い連鎖でもスタックを溢れさせない。
- **Simulation Setup は止めない（実測で確認）**: 200 段の連鎖を
  `WalkAllHierarchiesToLeaves(..., CancellationToken.None)` で歩いている最中に
  `CancelHierarchyWalk()` を呼んでも **`parsed=199` で完走、キャンセル 0 件**。
  Simulation Setup は `CancellationToken.None` を渡しており、`_walkToken` は
  AsyncLocal なので**別スレッドの walk には漏れない**。
  （`CancelHierarchyWalk` が止めるのは `StartHierarchyWalk` の背景 walk だけ。）
- **キャンセルの契約**: `WalkAllHierarchiesToLeaves` はキャンセル時に
  **`OperationCanceledException` を投げる**（部分的な件数を返さない）。
  呼び出し側（`LspHandler.HierarchyMenu.cs`）が捕捉して、parse 済みの範囲で
  collector を走らせる。
- テスト: `NestedBuildDepthTests`（4 件）
  - `ADeepChain_WalksToTheLeaves`（**深さ 200**。修正前はプロセスが落ちる）
  - `ADeepChain_EndsUpFullyParsed`（深さ制限で途中で止まらないこと）
  - `OneLevelOfNesting_IsStillAllowed`（前景の展開が壊れないこと）
  - `ACancelledWalk_StopsEarly`（例外契約と、最後まで到達しないこと）
- **教訓**: 再帰の危険を「スレッド構成」で判断しない。**再入の深さ**で
  判断する。並列 / 逐次で症状（デッドロック / スタックオーバーフロー）が
  変わるだけで、危険自体は同じ。

### フル parse の並列化とガードの適用範囲 (確定)

- **何を並列化したか**: `LspHandler.ParseFiles` の 2 パスとも。
  `RunPerFile`（index / parse / re-parse で共通）が `Parallel.For` で回す。
  並列度は `min(ファイル数, ProcessorCount)`。
- **なぜパス 1 を並列にしてよいか**: 「順序で解決結果が変わる」は**結果**の話で、
  **2 パス構成が吸収する**。パス 1 は未解決を残してよく、全ファイル登録後に走る
  パス 2（`RebuildIfHasErrors`）が解決する。**順序は最終結果を決めない。**
  - パス 2 は**依存順ではなくファイル単位で並列**。editor の `ParseHierarchy` は
    依存順の「上昇パス」で 1 回で解決するが、こちらは 2 回で収束する。順序を
    維持するより安く、逐次版がもともとやっていたことでもある。
- **【重要】ガードの適用範囲を並列パスのワーカー内だけに限定した**。
  最初は無条件に「build 中は別ファイルを build しない」にしたが、
  `WorkspaceHierarchyTests.ExpandBeforeBackgroundParseFinishes_ShowsInstances`
  が落ちた。**前景の展開は入れ子 build が必要**（`top` を parse 中に `mid` を
  build しないと、その階層が空になる）。単独実行では背景パースが先に終わって
  通ってしまい、**フルスイートで初めて露見**した。
  - デッドロックは**両側とも入れ子 builder**（同じパスの 2 ワーカー）でのみ起きる。
    だからガードはパスのワーカーにだけ要る。
  - 実装: `AsyncLocal<bool> _inParallelPass`。`InMemoryFile.BeginParallelPass()`
    を `RunPerFile` のワーカー本体で張る。`MayBuildNow` は
    `!_inParallelPass.Value || 入れ子なし || 自分自身` のとき true。
  - **前景（hover / 補完 / 定義 / 展開）はガードの外**なので、遅延 build は無傷。
- **テストの書き方で踏んだ罠**: ガードをテストする時、生のスレッドで
  `EnsureBuiltForResolve` を呼ぶだけでは**ガードが効かない**（`_inParallelPass`
  が立たない）。実契約どおり `BeginParallelPass()` を張る必要がある。
  張らずに書くと「ガードを外してもテストが通る」状態になり、検証にならない。
- **`TheSecondPass_IsWhatResolvesAForwardReference` は決定論的に書く**。
  `ParseFiles` のパス 1 は並列なので、コア数によっては `b` が `a` より先に終わり
  **パス 1 だけで解決してしまう**（＝パス 2 を外してもテストが通る）。
  そこでパス 1 を**手で最悪順に**駆動し、`UnfoundModules` に `b` が残ることを
  確認してからパス 2 を回す。**パス 2 を外すとこのテストは落ちる**（確認済み）。
- テスト:
  - `ParallelFullParseTests`（7 件）: 2 パスで全体解決 / 順序非依存 /
    循環でもハングしない / 全ファイルが full parse になる / 空 / キャンセル /
    **パス 2 が forward reference を解決する（決定論的）**
  - `ParallelParseGuardTests`（5 件）: デッドロックしない（2/4/8）/
    前景の遅延 build 維持 / build 中のファイルが結果を失わない
  - **ガードを外すと count=8 でデッドロック**、**パス 2 を外すと決定論的テストが
    落ちる**ことを、どちらも実際に確認済み。

### 並列 parse は入れ子 build を禁じて解決 (確定)

- **前提**: 切り離した rtleditor 側は**並列非同期 parse 前提**で設計されていた
  (`ParseHierarchy` のワークキュー + ワーカープール + `completeIds` +
  `cancelKey` 単位のキャンセル + 下降/上昇の 2 パス)。現行は `foreach` 逐次。
- **実測でわかったこと（推測ではない）**:
  | 実験 | 結果 |
  |---|---|
  | フル parse を 2 スレッド並列（index pass なし） | ✅ 145 ms |
  | **index pass 後**にフル parse を 2 スレッド並列 | ❌ **15s デッドロック** |
  | 上記 + `FindRootNamedElement` を peek 版に変更 | ✅ 175 ms |
- **真の原因**: `ModuleInstantiation` などが
  `DefinitionNameSpace.Get(name)` → `RegisterNameSpace.Get` →
  `IVerilogNameSpaceFile.FindRootNamedElement` → **`ParsedDocument` getter**
  → `EnsureBuilt` を呼ぶ。index-only ファイルは `EnsureBuilt` から見て
  「built ではない」ので、**相手ファイルのフル parse を入れ子で起動**する。
  互いを instantiate する 2 ファイルで ABBA デッドロック。
  **index pass を入れた瞬間に、この経路が必ず発火するようになった**のが引き金
  （index pass 前は引きが単に miss するので入れ子 build が起きない）。
- **前回の分析（`GetAwaiter().GetResult()` が障壁）は誤り**。同期のまま 2 スレッドで
  デッドロックを再現し、`FindRootNamedElement` を 1 箇所変えるだけで解消した。
  **非同期化は原因でも解でもない**。
- **rtleditor が踏まなかった理由**: `ParseHierarchy` に
  `parseSemaphore` があり、**呼び出し同士を直列化**していた（ワーカー間だけ並列）。
  つまり「無条件に並列化」ではなく、**名前空間を共有する単位で直列**にしていた。
- **採った解決（遅延 build は残す）**: `AsyncLocal<InMemoryFile?> _buildingFile`
  で「今 build 中のファイル」を持ち、`EnsureBuilt` / `EnsureIndexBuilt` /
  `Rebuild` の冒頭で `MayBuildNow`（= 何も build していない or 自分自身）を判定。
  **別ファイルの build 中は、そのファイルを build せず今持っている結果を返す**。
  - build の外（hover / 補完 / 定義 / 展開）は**従来どおり遅延 build する**。
  - 変わるのは**入れ子のときだけ**で、その場合外側のパスがどのみちそのファイルを
    parse する。
  - `AsyncLocal` にするのは `_walkToken` と同じ理由（スレッド単位だと他スレッドまで
    「build 中」に見える）。
  - `RunAsBuild(Action)` でスコープを張り、例外 / キャンセルでも必ず戻す。
- **`Rebuild` は clears の前に判定する（重要）**。この関数は表を空にしてから
  `EnsureBuilt` で埋め直すので、build を飛ばすと**空のまま残る**。
  入れ子の呼び出しは前回の結果を読む（どのみちそう読むはずだった）。
- **コスト**: 未 build のファイルが宣言するモジュールへの参照は、そのパスでは
  「unfound module」になる。**2 パス目 (`RebuildIfHasErrors`) が拾う**ので最終結果は
  同じで、解決する**時期**がずれるだけ。
- **残っている危険（未対処）**: `Rebuild` が同じファイルを別スレッドで build 中の
  場合、`_buildLock` を待ってから**自分で再 build** する（無駄な 2 回目）。
  デッドロックではない。2 パス目の `RebuildIfHasErrors` を並列化するなら要対処。
- テスト: `ParallelParseGuardTests`（5 件）
  - `ParallelFullParse_AfterTheIndexPass_DoesNotDeadlock`（2 / 4 / 8。
    **ガードを外すと count=8 で 20s デッドロック**することを確認済み）
  - `ALookupOutsideABuild_StillParsesTheDeclaringFile`（遅延 build の維持）
  - `TheFileBeingBuilt_KeepsItsParseResult`（clears の順序）
- **教訓**: 並列化は**最小ケース（2 件）で先に回す**。`Parallel.For` は 2 反復を
  1 スレッドに載せてバグを隠すことがあるので、**テストは明示的に 2 スレッド**で書く。

### LoadParse の並列化は build の再入でデッドロックした (確定)

- **症状**: 初期インデックス走査（`LspHandler.IndexFiles`）を `Parallel.For` に
  したら、**ファイル 2 個でも** `dotnet test` が 1400s で終わらなかった。
- **計測**: `Global.AppendLog`（lock フリー）にロック遷移と
  `Environment.StackTrace` を出して確定させた。観測されたのは:
  ```
  t13 index-hold m0.sv / t17 index-hold m1.sv      <- それぞれ _buildLock を保持
  t13 ensure-hold m0.sv built=True indexOnly=True  <- 同じスレッドで再入（再帰 lock）
  t17 ensure-hold m1.sv built=True indexOnly=True
  t13 PROMOTE m0.sv ... t13 ensure-wait m1.sv      <- 相手の lock を待つ
  t17 PROMOTE m1.sv ... t17 ensure-wait m0.sv      <- 相互待ち = ABBA
  ```
  ファイルは 2 つで十分。`IsIndexOnly` が両方 `false` になっていたのが
  「index parse の内側でフル parse が走った」証拠。
- **原因は build の再入**: `BuildSymbols` の末尾が
  `BuildSymbolsFromParsedDocument` → `AppendReferences` → **`FindDeclarationByName`**
  を呼ぶ。`FindDeclarationByName` は `EnsureBuilt()` を通り、`EnsureBuilt` は
  **index-only を「built ではない」と扱う**（`if (_built && !_indexOnly) return;`）
  ので、**index parse の中から 2 回目のフル parse が走る**。
  フル parse は名前空間越しに他ファイルを解決し、その
  `ParsedDocument` getter が**相手を build** する。互いを instantiate する
  2 ファイルで、それぞれが自分の `_buildLock` を持ったまま相手を待つ。
- **なぜ以前のコメントが間違っていたか**: 「LoadParse はヘッダで止まるので
  他ファイルを解決しない」という主張は**パーサについては正しい**が、
  **index parse の後に走る参照走査**を見落としていた。ここが
  `EnsureBuilt` を呼ぶので、モードの話は無関係だった。
- **修正**: 参照走査を**表だけ見る** `FindDeclarationInTable` に変える。
  `FindDeclarationByName` は `EnsureBuilt()` + `FindDeclarationInTable()` に
  分解し、**build の内側からは table-only を呼ぶ**。ロックは増減していない。
- **不変条件（今後守る）**: **`BuildSymbols` の中から build する getter を
  呼ばない**。並列化を安全にしているのは「index parse が自分のファイルしか
  触らない」ことであって、「パースモードが本体を飛ばす」ことではない。
- **`PeekParsedDocument` を追加**。`ParsedDocument` は getter が parse するので、
  **index parse の結果を検査したい読者はそれを使ってはいけない**
  （読むことが状態を変える）。`TreeShape` と同じ規則。
  `InitialIndexPassTests` はこれを読む（旧 `ParsedDocument` だと
  テスト自身が promote してしまい、`IsIndexOnly` の assert が落ちる）。
- テスト: `InitialIndexPassTests`（7 件）。**修正を戻すと 2 ファイルでハング**する。
  実測 1400s+ タイムアウト → **293 ms**。全 **549 件合格**。
- **教訓**: 並列化したら**最小ケース（2 件）でまず回す**。40 件で試すと
  「たまたま 1 本のスレッドに載って通る」ことがあり、原因を見落とす。

### 名前空間のロックはファイル呼び出しを跨がない (確定)

- **報告は 2 つ、原因は 1 つ**:
  1. `// @project` の module instance を含むファイルを**編集**すると、
     色が消え、RTL Hierarchy からも子ノードが消える。**ノードをクリックした
     場合は正しく parse される**。
  2. `RegisterNameSpace.Register` の `EnterWriteLock` で**デッドロックする**。
- **原因**: `RegisterNameSpace` が**読み取りロックを持ったままファイルを呼んで
  いた**。`IVerilogNameSpaceFile.FindRootNamedElement` は parse 結果を読むが、
  未 parse のファイルでは**その読みが parse そのもの**。parse は最後に
  `VerilogParser.RegisterRootElements` → `Register` を呼ぶので、
  **同じ名前空間の書き込みロック**を取りに行く:
  - 同一スレッド → `LockRecursionPolicy.NoRecursion` なので
    `LockRecursionException`（parse が途中で落ちる）
  - 別スレッド → 素のデッドロック（こちらの待つ `_buildLock` を、相手が
    書き込みロック待ちのまま握っている）
- **`// @project` が引き金になる理由**: `ModuleInstantiation` は
  **target project の** `DefinitionNameSpace.Get(moduleName)` を引く
  (`ModuleInstantiation.cs:276`)。その読みが target のファイルを build する。
- **編集で出て、クリックで出ない理由**: クリック経路 (`HandleReparse` →
  `RebuildAsInstance` → `ParseAndApplyInstance`) は名前空間ロックを取らずに
  1 ファイルだけ parse する。編集経路 (`didChange` → `Rebuild`) は
  名前空間引きを経由する。`Rebuild` は parse の**前に** `_allElements` /
  `_buildingBlocks` / `_members` を消しているので、例外で抜けると
  以降の読み手は空ファイルを見る:
  - `GetTokens()` → `EnsureBuilt()` が投げる ⇒ **semantic tokens が空（色が消える）**
  - `GetTreeNodeChildren` → `EnsureBuiltForResolve()` → `Rebuild()` が投げ、
    `InMemorySystemVerilogCore.cs:2182` で catch ⇒ 空スナップショット ⇒
    **子ノードが消える**
- **修正**: ロックは**表の引き込みだけ**に使い、`FindRootNamedElement` /
  述語の適用は**ロックを離してから**行う。
  - `Get(name)`: `GetFile(name)`（表引き）→ ロック解放 → ファイルを読む
  - `GetNameList(pred)`: キー一覧をコピー → ロック解放 → 各名前を `Get` →
    述語を適用
  - `GetFile` は表引きだけなのでロック内でよい（不変条件をコメントに明記）
- **テスト**:
  - `RegisterNameSpaceLockTests`（Core のロック規約を直接固定。旧コードでは
    `LockRecursionException` で落ちる）
  - `CrossProjectHierarchyTests.EditingWithoutAClickFirst_KeepsColoursAndChildren`
    （報告そのもの。旧コードで再現することを確認済み）
- **再現に要る条件（重要）**: 既定の `MaxEagerParseFiles` (200) 以下だと
  `initialize` で**全ファイルが full parse される**ので、依存は既に build
  済みで入れ子 parse が起きない。テストは `MaxEagerParseFiles = 0` にした上で
  **依存ファイルを `SetText` で未 build に戻して**再現を確定させている
  （背景 parse との競合でフレーキーにしないため）。

### 編集で instance が変わったら自動 push (確定)

- **症状**: module のテキストに instance を足しても、RTL Hierarchy をクリックするか
  保存するまで下層が更新されなかった。
- **原因は通知漏れだけだった**。`didChange` は `file.Rebuild()` で re-parse して
  いたが、`PushHierarchyInvalidated` を呼んでいなかった。push していたのは
  `didSave` / `didChangeWatchedFiles` / `didChangeWorkspaceFolders` /
  `workspaceRootInferred` の 4 つだけ。
- **無条件に push しない**理由: `didChange` は**キーストロークごと**に来る。
  push するとクライアントは展開済みノードを全部取り直すので、`assign` を 1 文字
  打つたびにツリー全体を再取得することになる。
- **判定は「instance 列の指紋」** (`SystemVerilogCore.Tree.VerilogTreeShape`)。
  re-parse の**前後**で `InMemoryFile.TreeShape` を比べ、違う時だけ push する
  (`reason: "didChange"`)。指紋は building block 名 / instance 名 /
  instantiate 先 / instance 配列の要素数 / **parameter override**。
  override を入れているのは、それが**ノードの同一性**だから
  (`child #(.W(4)) u(...)` と `child u(...)` は別ノードで、下の generate 分岐も
  変わる。builder もこの key でノードを作り直す)。
- **指紋は Core に置いた**。「このファイルは何を子に持つか」は parse 結果に関する
  規則で、`VerilogTreeBuilder` と同じ種類のもの。host ごとに描画済みツリーから
  再導出させない。比較専用なので、parser が辞書順で埋める collection は
  **ソートしてから**書く (同じテキスト → 同じ文字列)。
- **`TreeShape` は `_parsedDocument` を直接読む**。`ParsedDocument` getter は
  `EnsureBuilt()` を呼ぶので、指紋を訊いたことが parse のきっかけになってしまう。
  未 parse と「parse したが instance 無し」はどちらも空文字列で、両方
  「子が無い」なので等しい。
- テスト: `DidChange_AddingAnInstance_PushesHierarchyInvalidated` /
  `DidChange_WithoutAnInstanceChange_DoesNotPush` /
  `DidChange_RenamingAnInstance_PushesHierarchyInvalidated`。

### RTL Hierarchy の段階パース (確定)

- **ファイル / Instance が多いと初回が遅い**のが出発点。原因は
  `GetHierarchyChildren` が展開のたびに `EnsureProjectBuilt` で
  **ワークスペース全体をフルパース**していたこと。250 ファイル程度でも
  初回展開に数百 ms かかっていた。
- **3 つのモードに分けた** (`VerilogParseMode`):
  - `LoadParse` = **インデックス構築**。各 building block のヘッダだけ読み、
    本体は飛ばす。**初回読み込みはこれだけ** (`ParseEngine.ParseIndexAsync`)。
  - `EditParse` = **クリック時の 1 階層**。従来どおり `rtl/reparse` が走らせ、
    診断もこれを根拠にする。
  - `HierarchyParse` = **背景の下方全走査** (`ParseEngine.ParseHierarchyAsync`)。
    `CancellationToken` がパーサまで届く (`WordScanner.CheckCancelToken`) ので、
    打ち切られた走査は数トークンで止まる。
- **走査は 1 本だけ** (`InMemorySystemVerilogCore.StartHierarchyWalk`)。新しい
  クリックが前の走査を `Cancel` してから始める。`HierarchyWalkRoot`
  (`Uri` + `InstancePath`) が起点で、`rtl/hierarchy` の住所系と同じ。
- **`InMemoryFile._indexOnly`** が「インデックスだけ」を表す。`EnsureBuilt` は
  index-only を**昇格**させる（補完 / hover / 定義は本体が要る）。
  `GetHierarchyChildren` は展開された 1 ファイルだけ `EnsureBuiltForResolve`。
  `HasHierarchyChildren` は index-only なら **true**（矢印を消さない）。
- **走査は既定で無効** (`BackgroundHierarchyWalkEnabled`)。有効化するのは
  `LspServerHost.RunLoopAsync` のみ。テスト / ヘッドレスで背景がパース結果を
  書き換えるとアサーションと競合するため。無効でも各階層は展開時に
  オンデマンドでパースされるので機能は失われない。
- **見た目の変化は都度 push**: 走査は階層ごとに
  `NotifyPresentationChanged` → `rtl/hierarchyInvalidated`。クライアントは
  受信して `refreshTree()` するだけ（`extension.js`）。
- 実測: テストは変更前 3 失敗 / 419 合格 → 変更後 2 失敗 / 420 合格。
  残る失敗は `SimulationSetupCrossProjectTests` の並列実行時のみの
  既存フレーキー（単体では合格）。

### 行フォームは 1 つの汎用エンジン (確定)

- 対話モデル (accept / reject / keep、矢印キー、選択、state glyph) は
  **`SystemVerilogCore.Ui.UiSelectionFormController`** の 1 実装。
  `AutoConnectFormController` は **`UiSelectionForm` を組み立てるだけ**の薄い層。
- フォームは **`UiSelectionForm`** (Title / Subtitle / Rows / Apply コールバック) で記述する。
  row は `UiSelectionRow` (Key / Label / Direction / Group / CurrentValue / Candidates /
  KeepsExistingValue)。**Key が apply の dictionary キー**。
- **2 種類の行がある**。増やしたのは「意味」だけで、対話モデルは 1 つのまま:
  - **decision 行** (autoConnect / portConnectionCreate): accept / reject / apply。
  - **navigation 行** (connectionCheck): 行が行き先。`UiSelectionForm.Activate` を
    設定すると、クリック / Enter が**その行の HostAction** を返し、accept / reject
    ボタンと apply ボタンは描かれない。`RenderRow` で行の文言も差し替える。
    閉じない (複数行を見比べるため)。
- 新しい snippet が行フォームを持ちたい時は
  **`SystemVerilogCore.Snippets.SnippetFormBuilder.Describe(...)`** に足す。
  クライアントは `rtl/ui/open` の `kind: "snippetForm"` + `snippet: <id>` を渡すだけ
  (webview のコードは増えない)。
- 実装済み: `portConnectionCreate` (Fill Port Connections) /
  `connectionCheck` (Connection Check)。拡張のコマンドは
  `systemverilogLsp.snippet.portConnectionsForm` / `...connectionCheckForm`。

### autoConnect の字下げはインスタンスから取る (確定)

- **症状**: port 行に caret を置いて autoConnect → accept を繰り返すと、
  port 行の字下げが**1 回ごとに 1 段深くなる**。module 宣言行から始めた時は
  起きない。
- **原因**: 字下げを**caret の行**から取っていた (`GetLineIndent`)。
  caret は通常 **port 行**にあり、その行は既に**文より 1 段深い**。
  その深さを次の再生成の `indent` として渡すので、accept のたびに 1 段増える。
  module 宣言行では caret の字下げ＝文の字下げなので露見しなかった。
- **修正**: `AutoConnectBuilder.Apply` が**インスタンスの先頭行**から字下げを取る
  (`GetInstantiationIndent`)。`indent` 引数は**廃止**した
  （ホストが渡せる形だと、また caret 由来の値を渡されて同じバグになる）。
  `AutoConnectFormController` の `getIndent` コールバックも削除。
  - 変更: `AutoConnectBuilder.Apply(parsed, index, selections)` /
    `AutoConnectFormController(parsed, index, resolveIndex)` /
    `InMemoryFile.ApplyAutoConnect(index, selections)` /
    `LspHandler.HandleAutoConnectApply` は `GetLineIndent` を呼ばない。
- **教訓**: **再生成の入力に caret の位置を使ってはいけない**。
  caret は「どのインスタンスか」を決めるためだけのもの。
  整形の材料は**対象のソース**から取る（そうすれば操作は冪等になる）。
- テスト: `AutoConnectApply_FromAPortRow_DoesNotDeepenTheIndent`
  （caret を `.DATA_I` 行に置いて apply し、`\n  \t\t` が出ないこと）。
  `AutoConnectApply_RebuildsTheInstantiation` は `\n  \t.clk\t` と
  末尾 `\n  );` も固定。

### caret 移動でも hover を出す (確定)

- **症状**: error message の popup が**マウスオーバーでしか出ない**。
  caret を診断の上に置いても何も出ない。
- **server 側は既に対応済み**: `textDocument/hover` は
  `ParsedDocument.GetHintContent` を一次情報にしていて、その位置の
  **パーサのメッセージ**（`▲ bit width mismatch ...` など）を返す。
  足りないのは**クライアントが要求を出していない**こと。
  VS Code は hover provider を**マウスオーバーでしか呼ばない**。
- **修正（クライアント）**: 既存の caret 移動 listener
  (`onDidChangeTextEditorSelection`) から、**診断が caret を覆っている時**
  `editor.action.showHover` を実行する。VS Code のコマンドなので
  popup の見た目・閉じ方はマウスオーバーと同一で、中身は server が出す。
- **【重要】即時呼び出しではダメ（チカチカする）**。VS Code は
  **cursor selection が変わるたびに hover widget を閉じる**ので、
  caret 移動ごとに `showHover` を呼ぶと **「閉じる→開く」が毎回**起きる。
  矢印キーを押すたびに popup が明滅する。
- **対策: debounce（`scheduleDiagnosticHover`）**。caret が
  **`DIAGNOSTIC_HOVER_DELAY_MS` = 350ms 止まった時だけ** 1 回要求する。
  - 連続移動は**最後の 1 回**に集約されるので、popup は 1 回だけ出て残る。
  - **タイマー発火時に全部再検証**する（`activeTextEditor` / URI /
    `selection.isEmpty` / `hasDiagnosticAt`）。待っている間に caret が
    動いた・編集した・エディタを切り替えた場合に古い位置へ出さないため。
  - **`onDidChangeTextDocument` でキャンセル**する。入力中に popup が
    テキストの上へ出るのを防ぐ。
- 診断は `getDiagnosticCollection()` が持つ**サーバ発行のもの**を見る
  (`hasDiagnosticAt`)。「そこに説明すべきものがあるか」だけを判定し、
  **何を出すかは server が決める**（hover を呼ぶだけ）。
  範囲が 0 長の診断があるので `contains` だけでは足りず、
  `start.isEqual` / `end.isEqual` も見る。
- **要求条件は `wantsHoverAt`** = `hasDiagnosticAt` **または**
  `isInsideArgumentList`。後者は**引数 hint が hover に移った**ため
  （「引数 hint は hover に統合 (確定)」）。引数リスト内で caret を止めると
  port 説明が出る。
- **検討したが採らなかった案**:
  - 「診断の上にいる間は再要求しない」: popup が閉じた後（Esc / フォーカス
    移動）に戻ってきた時も出なくなる。
  - 独自 webview で popup を描く: マウスオーバーと見た目・位置・
    閉じ方が二重実装になる（設計方針に反する）。
  - 遅延なし + 「位置が変わった時だけ」要求: VS Code が閉じる挙動自体は
    変わらないので、同じ診断内を動くだけで明滅する。
- テスト: `WebviewScriptTests.Hover_IsRequestedWhenTheCaretMovesOntoADiagnostic`
  （listener が `scheduleDiagnosticHover` を呼ぶこと、scheduler が
  `showHover` / `DIAGNOSTIC_HOVER_DELAY_MS` / `activeTextEditor` を持つこと、
  `onDidChangeTextDocument` が `cancelDiagnosticHover` を呼ぶこと）。

### 引数 hint は hover に統合 (確定)

- **症状**: `aa` の位置（`.DATA_I ( aa )`）に caret を置くと、まず
  `input [7:0] DATA_I` が**モノクロ**で出て、次にエラー説明がそれを消して出る。
  全部を色付きの 1 つの popup にしたい。
- **モノクロの原因**: `textDocument/signatureHelp` の
  **`SignatureInformation.label` はプレーンテキスト**（LSP 仕様）。
  parser は `VerilogLabel`（text run + palette index）で hint を持っているのに、
  signature help に載せた時点で色が落ちていた。**規格上、色は付けられない**。
- **修正: 同じデータを hover に載せる**。hover は inline HTML なので
  palette index をそのまま `style` に埋められる。
  - `SignatureHelpProvider.GetSignatureLabels(...)` を新設（`VerilogLabel` を返す）。
    `GetSignatures` は**その射影**（text 化）にしたので 2 つは食い違わない。
  - `InMemoryFile.GetSignatureLabels(index)` → `LspHandler.BuildSignatureHintBlock`
    が `VerilogLabelHtml.ToHtml` で HTML 化し、hover 本文に `\n\n` 区切りで足す。
  - **クライアントは `registerSignatureHelpProvider` を削除**。`provideSignatureHelp` /
    `toSignatureHelp` / `requestParameterHints` も削除。**popup は 1 つ**になる。
- **`wantsHoverAt` を新設**（`hasDiagnosticAt` **または** `isInsideArgumentList`）。
  hover を要求するかの判定だけを行う安いテキスト判定で、**何を出すかは server が決める**
  （何も無ければ null）。引数リストを条件に入れているのは、hint が hover に移った以上
  「`(` `,` を打った時だけ」では caret 移動で出なくなるため。
- **`signatureHelp` の server 実装は残した**（`HandleSignatureHelp` /
  `GetSignatures` / `StandardLspFeatureTests` の 4 件）。LSP の標準機能として
  正しい応答を返し続ける方が、ホストの都合で規格を削るより良い。
  クライアントが要求しないので**実機では popup にならない**。
- テスト:
  - `Hover_CarriesTheArgumentHintInColour`（hover に `DATA_I` / `[7:0]` が入り、
    `<span style="color:` を持つ）。**修正を外すと落ちることを確認済み**。
  - `TheArgumentHintIsServedByTheHoverOnly`（`registerSignatureHelpProvider` と
    `triggerParameterHints` が**無い**こと、`wantsHoverAt` が
    `isInsideArgumentList` を見ること）。
  - `TheArgumentHint_IsRequestedOnCaretMove`（旧 `SignatureHelp_IsReRequestedOnCaretMove`）。
  - `Hover_NamedPortConnection_ExpressionStillResolvesToItsOwnSignal` は
    **最初の段落**だけを見るよう変更（2 段落目が引数 hint になったため）。

### UI フレームワークは保持型 + wire 型の 2 層 (確定)

- **目的**: Snippet の UI を Native の UI framework に近い書き味にする。ただし
  **判断・知識は C# 側**（設計方針）。`UiForm.Contents` に `UiItem` を足すと UI が
  でき、item のイベントハンドラが挙動になる。
- **層は 2 つ。混ぜない（核心）**:
  ```
  UiForm / UiItem  ← 可変・保持型・イベントあり（C# の書き味）
        │ Build()
        ▼
  UiNode           ← 不変・既存・JSON になる（クライアントが描く）
  ```
  - **`UiNode` は絶対に可変にしない**。`init` 専用なのは「シリアライザの下で
    ツリーが変わると壊れる」から。ここを可変にすると wire 契約が壊れる。
  - **新しいノード型を足さない**。`UiItem` は stack / text / button / divider の
    4 種類しか emit しない（`UiFormTests.OnlyTheExistingNodeTypesAreEmitted`）。
    widget を増やすのは両側の変更なので、この層は**構築 API** であって語彙拡張ではない。
  - **`UiForm` は `UiNode` を継承しない**。ノードではなくノードを**作る**もの。
- **`UiForm` は `IUiController` を実装する**。これが「プロトコルを変えない
  リファクタ」である理由: `rtl/ui/open` / `rtl/ui/event` の JSON も、
  `uiRenderer.js` も、`LspHandler.Ui.cs` も無傷。
- **イベントは id 文字列を解析しない**。`UiItem.Clicked` は `Action<UiEvent>`
  （**イベントを渡す**ので `value` などの payload も使える）、`KeyPressed` は
  `Action<UiKeyEvent>`。ハンドラは必要なデータを閉じ込めるので、
  `"accept:3"` を割って `int.TryParse` する必要がない。
- **id はフレームワークが採番**。`UiItem.Id` を書かなければ `n<N>` が振られ、
  **item の生存中は変わらない**（位置ベースだと兄弟の挿入で別 item を指す）。
  カウンタは static なので 2 つのフォームが同じ id を作らない（古いパネルの
  イベントが新しいフォームの item に当たらない）。明示 `Id` は優先（テストが
  `Id == "sev:0"` を見ているので必須）。
- **キーボードは focus + bubbling**。`UiForm.Focused` の item → その祖先 →
  `UiForm.KeyDown` の順。`UiKeyEvent.Handled` を立てた所で止まる。
  focus の移動順は**描画順**（`Focusables()`）なので、レイアウトと別に順序を
  宣言しなくてよい。`MoveFocus` は両端でクランプ（wrap すると「押しっぱなしで
  端まで」が先頭に飛ぶ）。
- **再描画は毎回全体**。wire が毎回ツリー全体を運ぶので diff しても送信量は
  変わらない。`Handle` は**必ず `Build()` し直す**（ハンドラが状態を変えるので、
  dispatch 中に form が作ったツリーは**クリック前の状態**）。
- **`Handle` は dispatch 済みの form を使う**（`rendered` を保持）。作り直すと
  diagnostics をもう一度 collect することになり、ハンドラを「誰も見ていない
  item」から探すことになる。
- **例外は握りつぶす**。ハンドラが投げてもフォームは現状のツリーを返す
  （サーバを落とさせない）。
- 移行: **`MessageListController` 完了**。`BuildForm()` が item を組み、
  scope ボタンと行が `Clicked` を閉じ込める。`Handle` から
  `StartsWith("scope:")` / `RowPrefix` / `int.TryParse` が消えた。
  行のクリックは**自分の entry を閉じ込めて** `LastActions` に reveal を積む
  （`Action` は戻り値を返せないため）。
- **残り**: `NodePropertyFormBuilder`（`UiSelectionForm` のままで可）。
  `VerilogLabelUi.ToUi` は `UiLabel.SetLabel` に吸収できるが未着手。
- テスト: `UiFormTests`（18 件。順序 / 入れ子 / 不可視 / 語彙 / wire 形 /
  id 安定性 / id 一意性 / 明示 id / クリック / payload / 無ハンドラ /
  例外封じ込め / focus 移動とクランプ / bubbling と Handled / focus 無し /
  クリックで focus / close 2 経路）。

### Snippet のフォームは UiForm を直接組む (確定)

- **移行したもの**: `Snippets.AutoConnect.AutoConnectFormController` と
  `Snippets.ConnectionCheck.ConnectionCheckFormController`。どちらも
  **自分で `UiForm` を組む**（`UiSelectionForm` を組み立てて
  `UiSelectionFormController` に渡す形をやめた）。
- **層は 3 つに分かれた**:
  ```
  UiSelectionModel   ← 規則だけ（UI なし）。選択位置 / accept / reject / state
  UiSelectionView    ← UiForm を作る（レイアウト + キーボード + 行の描画）
  AutoConnectForm…   ← 自分で View を設定する（行の意味と apply だけ持つ）
  ConnectionCheck…   ← 同上（RenderRow と Activate を設定する）
  ```
  - `UiSelectionModel` は `UiNode` / `UiForm` を**参照しない**。だから規則を
    ホスト無しでテストできる（`UiSelectionViewTests` の `StateOf` / `accept`）。
  - `UiSelectionView` は **`IUiController` を実装する**。`rtl/ui/open` が
    要求する契約がそのまま満たせるので、アダプタを挟まない。
- **`UiSelectionForm` は残した**。`rtl/ui/open` の `snippetForm` 経路
  （`SnippetFormBuilder` → `UiSelectionFormController`）が**データ記述**として
  使っており、`UiSelectionFormController` はそれを `UiSelectionView` へ
  **適合させるだけ**の薄い層になった。プロトコルを変えないための境界。
- **id は維持**。`select:<i>` / `accept:<i>` / `reject:<i>` / `apply` /
  `cancel` / `rows` / `header` / `hint` / `marker:<i>` / `dir:<i>` /
  `state:<i>` / `expr:<i>` / `group:<i>` / `empty` / `error`。
  ハンドラは**行 index を閉じ込める**ので、id はもう解析されない
  （`UiSelectionViewTests.TheDocumentedNodeIds_AreStillEmitted` が id を、
  `ARowButton_DecidesItsOwnRow` が「解析していない」ことを固定）。
- **色付きラベルの埋め込み**: `UiSelectionRow.RichLabel` は `UiNode`（パーサの
  `VerilogLabelUi.ToUi` の出力）なので、item 層へ `UiItemImport.FromNode` で
  写す。**新しいノード型は増やしていない**（4 種類のまま）。
- **`Error` は View の状態**。apply が失敗した理由（stale / 再構築不能）を
  フォーム自身が持ち、`Handle` の冒頭でクリアする。前回の不満が残らない。
- テスト: `UiSelectionViewTests`（12 件。item で組む / id 維持 / 行ボタンが
  自分の行を決める / accept・reject と前進 / 式の保持 / クランプ / state 規則 /
  行の文言 / ナビゲーションリストは decision を描かない / 空フォーム）。
  既存の `UiSelectionFormControllerTests` / `UiLabelTests` /
  `AutoConnectFormControllerTests` / `ConnectionCheckTests` /
  `UiProtocolTests` は**無変更で合格**（wire 契約が変わっていない証拠）。

### Simulation Setup は末端まで parse する (確定)

- **要件**: menu から Simulation Setup を取る時、RTL Hierarchy の階層を
  **末端まで full parse してから**集める。
- **実装**: `BuildSimulationSetupText` の冒頭で
  `InMemorySystemVerilogCore.WalkAllHierarchiesToLeaves` を**同期で**呼ぶ。
  - クリックされた file を**最初に**、次に全 project の全 file。
    `// @project` で別 folder の file に届くので、1 project だけでは足りない。
  - `WalkBelow(..., yieldToForeground: false)` を使う。この呼び出し**自身**が
    foreground request なので、`WaitForForegroundHierarchy` で待つと**自分自身と
    デッドロック**する。
  - file の body は `EnsureBuiltForResolve` で先に parse する（index parse は
    名前だけで body を飛ばしているので、下に何も無い）。
- **menu を開くだけでは走らない**。walk は `BuildSimulationSetupText` にだけ
  あり、`ResolveHierarchyMenuFile` は**何も parse しない**。ここを間違えると
  「右クリックのたびに設計全体を parse」になる（実装中に一度そうなって直した）。
  固定: `SimulationSetupFullParseTests.OpeningTheMenu_DoesNotParseTheHierarchy`。
- **`EnsureProjectBuilt` を削除**。file を全部 full parse しても
  `VerilogInstanceItem.ParsedResult` は**展開するまで null** なので、instance
  ツリーを歩く collector には効かない（同じ間違いを繰り返さないよう、削除跡に
  その旨をコメントで残した）。
- **`WalkAllHierarchiesToLeaves` の戻り値**は parse した instance 数。ログ
  （`Global.AppendLog`）に出す。cancel / 失敗は**行を落とさず**、parse 済みの
  範囲で collector を走らせる。
- テスト: `SimulationSetupFullParseTests`（4 件。3 階層を**展開せずに**列挙 /
  instance node が parse される / 空設計でも答える / menu だけでは parse しない）。
- **正直な補足**: 現状の collector は `FindInstanceItem` 経由で instance を
  **遅延 parse** するので、この 4 件は**旧実装（file 単位 parse）でも通る**。
  つまりこの変更は「正しさの修正」ではなく「要求どおり末端まで parse してから
  集める」という**明示的な保証**への変更。`generate if` の枝は parser が
  解決しない（`rtl/hierarchy` が `nodes: []` を返す）ため、その形のテストは
  入れていない（別件の parser 側の制約）。

### フォーム行はパーサのラベルで色付け (確定)

- **目的**: Snippet のフォームをリッチにしたい。ただし**判断・知識は C# 側**に
  置いたまま（設計方針）。
- **調査結果**: `UiText` は **1 本の文字列**なので、`VerilogLabel` の run 境界と
  色を**そのままは運べない**。`UiTextKind` は重要度の 6 択（normal / muted /
  monospace / error / success / warning）で、`Keyword` / `Net` / `Register` を
  表現できない。renderer は `textContent` のみ（`innerHTML` 禁止がテストで固定）
  なので、HTML を `Text` に埋める案も不可。
- **採った形: 新しいノード型を作らず、`UiStack`（横・`Gap=0`）に run ごとの
  `UiText` を並べる**。renderer は既に stack と text を描けるので、**ホスト側の
  変更は「tone を塗る」1 点だけ**。`richText` ノードを足すと全ホストが第 2 の
  テキスト語彙を実装することになる。
- **`UiText.Tone` は `VerilogColorType` を再利用**（`Ui` 独自 enum を作らない）。
  `VerilogLabelRun.ColorType` が既にその型なので、**対応表が 1 つも要らない**。
  UI 側に写すと palette slot を足した時に 2 つが食い違う。
  - `Kind` とは**別の軸**（`NoWrap` と同じ理由）。`Kind` に混ぜると
    重要度の色が消える。
  - 直列化は **camelCase の名前**（`[JsonConverter(typeof(CamelCaseEnumConverter<...>))]`）。
    数値だと enum の順序にクライアントが縛られる（palette は並べ替え禁止）。
    `HighLightedComment` → `highLightedComment`（内側の大文字は残る。名前から
    機械的に作るので綴り表を持たない）。
- **変換は `SystemVerilogCore.Ui.VerilogLabelUi.ToUi(label, kind, idPrefix)`**
  1 箇所。run 1 個なら `UiStack` を挟まず `UiText` をそのまま返す。
  全 run に `NoWrap` を立てる（run 間で折り返すと色片が別行に落ちる）。
  `ToPlainText` は `CreateString()` に委譲（hover とフォームが食い違わない）。
- **色はサーバが送る**: `LspHandler.BuildToneTable()` が
  `VerilogColorPalette.All` を回して `tone名 → #RRGGBB` を作り、
  `rtl/theme` の `tones` と **`rtl/ui/open` / `rtl/ui/event` の `tones`** に載せる。
  webview は `editor.semanticTokenColorCustomizations` を**読めない**ので、
  クライアントに palette を持たせると「editor は変わるがフォームは変わらない」
  になる。webview は**ページに焼き込む**（`TONE_TABLE`）ので往復が増えない。
  Messages ペインは `tree: null` でページを作り後から `postMessage` するので、
  `mergeTones` で **render ごとに表を混ぜる**。
- **配線**: `UiSelectionRow.RichLabel`（`UiNode?`）と
  `UiSelectionRow.ValueTone`（`VerilogColorType?`）を追加。`RenderRow` が
  `null` のときだけ使う（`RenderRow` は行の文言を丸ごと差し替える契約なので
  奪わない）。
- **色付き行は「値」を落とさない（重要）**。plain 行は
  `.DATA_I( aa ) → bb` なので、色付き行も
  `<label>( <value> ) → <candidate>` を組み立てる。ラベルだけ描くと
  **ユーザが判断している接続先が消える**（実装当初そうなっていて、
  テストが `input DATA_I → bb` を検出した）。
  - ラベル = パーサの tone。**値と候補 = `ValueTone`**（どちらも signal 参照）。
    **括弧・矢印・`+N`・`(kept as written)` は muted**（フォーム自身の声）。
  - 装飾は `BuildRowSuffix` 1 箇所で作り、`AppendSuffix` が
    「矢印まで」/「候補名」/「`+N`」に**割って**色を当てる（形は 2 つしかない）。
  - `ValueTone` は **候補 [0]**（accept が書く signal）の `INamedElement.ColorType`
    から取る（`AutoConnectBuilder.ToneOfSignal`。`SnippetFormBuilder` も同じ
    関数を呼ぶので 2 つのフォームで色が食い違わない）。`Normal` は null に落とす。
- **`Id` / `State` は init 専用**なので、行のノードを**後から書き換えない**。
  `AppendToLabel(label, suffix, id, state)` が**組み直す**（呼び出し元の label は
  毎回の再構築で再利用されるので、破壊してはいけない）。
- 使っている場所: `SnippetFormBuilder`（Fill Port Connections）と
  `AutoConnectBuilder` → `AutoConnectPort.RichLabel` → `AutoConnectFormController`。
  どちらも `port.GetLabel()`（editor の hover と同じラベル）から作る。
- テスト: `UiLabelTests`（11 件。run 分割 / port 名の tone / 単一 run /
  `NoWrap` / 空 / plain 一致 / 直列化 / 表のキー一致 / **色付き行が値と候補も
  出す** / **値と候補が `ValueTone` を持ち括弧は持たない** / **kept 行の
  マーカーに tone が付かない**）と
  `WebviewScriptTests.Renderer_PaintsTheToneFromTheServerTable`
  （`TONE_TABLE` / `applyTone` / `node.tone` があり、クライアントに
  **hex 直書きが無い**こと）。
- **残り（未着手）**: アイコン（`VerilogLabel` は `AppendIconImage` が no-op で
  持てない）。`RenderRow` を `UiNode` 返しにする案は**不要になった**
  （行の組み立ては controller が持ち、`RichLabel` / `ValueTone` で足りる）。

### Hierarchy クリックは 2 段階 (確定)

- **症状**: RTL Hierarchy で Module / Module Instance をクリックすると、
  **wait マークが長く出てから**子要素が出る。
- **原因は量ではなく順序**。クリックの `rtl/reparse` は 1 レベルだけ parse し、
  その後 `StartHierarchyWalk` が **クリックしたノードから深さ優先**で全要素を
  parse していた。`PresentationChanged` の push でクライアントは
  `rtl/hierarchy` を投げるが、**その応答は「無関係な深いモジュール」の parse の
  後ろに並ぶ**。加えて `GetTreeNodeChildren` の
  `_hierarchyUpdateSemaphore`（process 全体で 1 本）は **公平ではない**ので、
  1 instance ごとに要求し続ける walk が **クライアントの 1 回の要求に勝ち続ける**。
- **修正は 2 段階 + 優先度**:
  1. **Phase 1（クリックの要求スレッド）**: `HandleReparse` が
     `MaterializeHierarchyLevel` を **その場で** 呼び、クリックした 1 レベルを
     parse して push する。**応答を返す前に**子が存在する。
  2. **Phase 2（背景）**: `StartHierarchyWalk` が **その下だけ** 深さ優先で埋める。
- **Phase 1 に渡す file は「チェーンの基点」**（`walkRoot.Uri` = `parentUri`）。
  クリックで再 parse した `file`（instantiate 先の module の source）とは
  **別の文書**。取り違えるとチェーンが解決できず**何も materialise しない**
  （テストで固定済み）。
- **Phase 2 は毎リクエストで降りる**: `BeginForegroundHierarchy` /
  `EndForegroundHierarchy` を `HandleHierarchy` が張り、walk は
  `WaitForForegroundHierarchy` で **instance parse の直前**に待つ。
  **片方向の優先度**（walk だけが譲る / 要求は walk を待たない）。
  待ちは 200ms 刻みで token を見るので、キャンセルにも即応する。
- **キャンセルは parse の中まで届く**（`CurrentWalkToken`）。walk の token を
  **AsyncLocal** に載せ、`ParseSystemVerilog` / `ParseInstanceNode` の既定 token に
  する。**フィールドにしてはいけない**: 前景の parse（クリック自身・expand）が
  walk の token を引き継ぎ、**今まさに待っている parse が中断される**。
  AsyncLocal は walk のタスクにしか流れない。
- **`EnsureBuilt` はキャンセルで `_built` を戻す**。`BuildSymbols` はテーブルを
  in-place で埋めるので、途中で止まると **空のテーブル + `_built = true`** が残り、
  以降の読み手が「parse 済みで何も無い」と誤認する。`OperationCanceledException`
  を捕まえて `_built = false` にしてから rethrow する。
- **`GetTreeNodeChildren` は `OperationCanceledException` を握りつぶさない**
  （他の例外は従来どおりログして空リスト）。握りつぶすと walk が半端なレベルで
  先へ進んでしまう。
- **設定**: `server.backgroundHierarchyWalk`（wrapper の `wrapper.settings.yaml`、
  既定 true）。Phase 1 は**設定にしない**（クリックしたレベルそのものなので、
  切ると「壊れる」）。切ってよいのは**投機的な Phase 2 だけ**。
- テスト: `HierarchyWalkPhasesTests`
  - `Reparse_MaterialisesTheClickedLevelBeforeTheWalk`（`rtl/hierarchy` を
    **一度も呼ばずに** item tree を見る。呼ぶと listing 自身がレベルを作って
    しまい 2 つの設計を区別できない。walk OFF で他が埋める余地を消す）
  - `HierarchyRequest_IsMarkedForegroundForTheWalk`（walk が park すること）
  - `CancellingAWalk_StopsItInsideTheParse`（walk の context だけが token を見る）
  - `TheWalk_StillFillsInTheLevelsBelowTheClick`（Phase 2 を落としていないこと）

### 最小ファイル open モード (確定)

- **設定**: `systemverilogLsp.minimalFileOpen`（boolean、**既定 false**）。
  `extension.js` の `isMinimalFileOpen()` が**使うたびに読む**（activation で
  キャッシュしない）ので、設定変更が reload 無しで効く。
- **症状**: RTL Hierarchy のノードをクリックするたびに tab が増え続ける。
- **動作**: `hierarchy.js` の `openAt` が、新しい document を開いた**後**・
  `showTextDocument` の**前**に `closeOtherEditors` を呼ぶ。
  順序に意味がある: 先に開けば**読み込み失敗時に古い tab を壊さない**、
  `showTextDocument` の前に閉じれば**2 つ並んでちらつかない**。
- **閉じるのは VS Code のエディタだけ／LSP のキャッシュは維持 (核心)**。
  editor を全部閉じると **document も閉じ**、`onDidCloseTextDocument` が
  `textDocument/didClose` を送って server が parse 結果・診断・階層の子を捨てる。
  そこで **`extension.js` の didClose handler が、このモードでは `didClose` を
  送らない**（`openedDocs` のキーも残す）。server はファイルを持ったままなので、
  戻った時に再 parse 不要。
- **例外 3 つ**:
  - **未保存 (`doc.isDirty`) は閉じない**。ユーザーの編集を捨てない。
    判定は **document 単位**（同じファイルが 2 グループに居ても、
    「そのファイルに未保存の編集があるか」だけを見る）。
  - **`.sv` / `.v` だけ**を対象にする。README や設定の tab は残す
    （溜まるのは Hierarchy が開いたものだけ）。
  - **preview tab は対象外**。VS Code 自身が 1 枚を使い回すので、
    こちらが閉じると機構と喧嘩する。
- **`minimalOpenProbe` は注入**。`registerHierarchy(..., minimalFileOpen)` で
  `extension.js` から渡す。設定を 2 箇所で読むと片方だけ直る事故になるため。
- テスト: `WebviewScriptTests.MinimalFileOpen_IsASettingThatBothHalvesRead`
  - 設定が boolean で既定 false
  - `isMinimalFileOpen()` が存在し `didClose` より**前**に判定される
  - `closeOtherEditors` が `tabGroups.close` / `isDirty` / `systemverilog` を持つ
  - `openAt` が `minimalOpenProbe()` と `closeOtherEditors` を呼ぶ

### portgroup コメントは文の字下げ (確定)

- **症状**: module 名の補完（Insert Module Instance）と autoFormat で
  **portgroup コメントの字下げが違う**。補完は字下げ無し、autoFormat は 1 タブ深い。
- **原因**: 生成経路が 2 つあり、コメントに渡す字下げが食い違っていた。
  - `SnippetBuilder.BuildInstantiationTemplate` … `indent`
  - `ModuleInstantiation.CreateString` / `ProgramInstantiation` /
    `InterfaceInstance` … `memberIndent`（= `indent + "\t"`）
- **修正**: **3 つの `CreateString` 側を `indent` に揃えた**。
  コメントは**接続リスト全体**に掛かるものなので、`);` と同じ
  **文の字下げ**が正しい。port 行は 1 タブ深いまま。
- **注意**: この 3 つは**同じツール群から呼ばれる**ので、片方だけ直すと
  対象を変えた瞬間に崩れる。`ProgramInstantiation` / `InterfaceInstance` も
  同時に直すこと（前回の「1 タブ深く」で 3 つ揃えたのと同じ理由）。
- テスト:
  - `Snippet_ModuleInstance_PortGroupCommentIsNotIndented`（補完側 = 基準）
  - `Snippet_AutoFormat_DoesNotIndentThePortGroupComment`（autoFormat 側）
  - `AutoFormat_PortGroupCommentIsAtTheStatementIndentForEveryKind`
    （`textDocument/formatting` 経由）
  - 修正を戻すと autoFormat 側の 2 件が落ちることを確認済み。

### インスタンスの整形は 1 タブ深く (確定)

- **インスタンスの `(` `)` の中身は、文の字下げ + 1 タブ**。文は caret の行の
  字下げに書くので、中身を同じ深さに置くと**兄弟文**に見えてしまう
  (下は字下げ 2 スペース、`[TAB]` はタブ 1 個):
  ```
  [2sp]leaf #(
  [2sp][TAB].P_WIDTH[TAB]( 4 )       <- 文の字下げ + 1 タブ
  [2sp]) u_leaf (                    <- ")" は文の字下げ
  [2sp][TAB].a[TAB]( sig ),
  [2sp][TAB].b[TAB]( out )
  [2sp]);
  ```
- **2 つの生成経路が食い違っていた**:
  - `SnippetBuilder.BuildInstantiationTemplate` (Insert Module Instance /
    Fill Port Connections) は最初から `indent + "\t"` を書いていた。
  - `ModuleInstantiation.CreateString(indent)` (**autoFormat** /
    `textDocument/formatting` / autoConnect の apply) は `indent` だけで、
    `)` は**列 0** に置いていた。結果、autoFormat すると
    **Insert Module Instance が正しく字下げしたものを平坦化**していた。
- 修正: `memberIndent = indent + "\t"` を導入し、parameter override /
  port connection / port group コメントをそれで書く。`#(` を閉じる `)` と
  最後の `);` は **`indent`** に戻す。
- **`ProgramInstantiation` / `InterfaceInstance` も同じ形に揃えた**。3 つは
  同じツール群から呼ばれるので、片方だけ直すと対象を変えた瞬間に崩れる。
- テスト: `Snippet_AutoFormat_ReformatsTheInstantiationAtTheCaret` (port 行と
  末尾 `);` の深さ) と `Snippet_AutoFormat_IndentsTheParameterOverrides`
  (parameter 行と `#(` を閉じる `)` の深さ)。
- **注意**: タブは**字下げの単位**として使い、列揃えには使わない
  (`. port` と `(` の間のタブは既存の出力で、そのまま)。

### ツールの置き場所 (確定)

- エディタのツールは**すべて `SystemVerilogCore.Snippets` 配下**に置く。
  `AutoConnect` も `Snippets.AutoConnect` に移した (`SnippetFormBuilder` が
  `AutoConnect.AutoConnectBuilder` を snippets 名前空間から参照する必要があり、
  別名前空間だと「別サブシステム」に見えていた)。型名は変えていない。

### Connection Check (driver / receiver の階層横断トレース)

- 実装: **`SystemVerilogCore.Snippets.ConnectionCheck`**
  (`ConnectionCheckBuilder` / `ConnectionCheckModel` / `ConnectionCheckFormController`)。
- トレースの根拠は **パーサの `AssignedReferences` / `UsedReferences`**。
  LSP の `textDocument/references` と同じデータなので、「参照を検索」と
  食い違わない。宣言位置 (`DefinedReference`) は除外する。
- 階層を越えるのは **port connection** 経由: `ModuleInstantiation.PortConnection`
  の式が対象 signal を指していれば、子の `Port.DataObject` を同じ signal として
  再帰する。`(block, dataObject)` の参照同一性で訪問済みを持つので、
  同じ net を複数の port に繋いでも停止する。
- 行は **`InstancePath` + `InstancePathSegments` / `BaseUri`** を持つ。
  これは `rtl/hierarchy` の `parentUri` / `instancePathSegments` と同じ住所系。
- 行のクリック / Enter は **HostAction 2 つ**: `selectHierarchyNode`
  (ツリーのノードを選ぶ) + `reveal` (駆動 / 受領箇所へ飛ぶ)。索引ではなく
  名前チェーンを送るのは、兄弟の挿入で別ノードを指さないため。
- クライアント側: `uiView.js` が `selectHierarchyNode` を
  `systemverilogLsp.selectHierarchyNode` に転送し、**`hierarchy.js` の
  `findNode(baseUri, segments)`** がツリーを辿って `view.reveal` する。
  フォームはツリーの作り方を知らない (二重実装を作らない)。
- `ToolMenuCatalog` の `connectionCheck` は **`DesktopOnly` を外した**
  (トレースが UI フリーになり、結果は両ホストが描ける行フォームになったため)。
  有効判定は `SnippetProvider.HasDataObjectAt` (ツール本体と同じ規則)。

### Cadence SKILL 対応 (進行中)

- **目的**: verilogout したネットリストを使い、analog 向け OCEAN script
  (`.il`) を**階層補完つき**で書く。RTL Hierarchy は**不要**、対象は
  **スタンドアロンの `.il`**。
- **重要な発見**: 「`I0.` でメンバー補完」は既存の Verilog 側
  (`CompletionContext.AppendSubElements`) が**すでにやっている**。
  SKILL 用にパーサを書き直す必要はなく、**新規は `.il` の字句/スコープ解析と
  「SKILL 変数 → Verilog インスタンス」の橋渡しだけ**。
- **今回の実装**: `SystemVerilogCore/Skill/` に
  `SkillLexer` / `SkillParser` / `SkillToken` / `SkillSyntax`。
  **補完はまだ入れていない** (LSP から呼ばれていない)。
- **未確定**: SKILL 変数名とネットリストのインスタンス名の**対応規則**。
  実例をもらって `NetlistBridge` を設計する。
- 詳細は **`memory/skill_support.md`**。

### インターフェースは「2 つ目の実装」がある時だけ (確定)

- **前提の変更**: RtlEditor (デスクトップ) との接続互換は**破棄**した。
  本リポジトリのホストは LSP 1 つだけ。よって「デスクトップも実装するから」
  という理由で作られた契約は、**実装が 1 つしかないなら不要**。
- 畳んだもの (詳細は `SystemVerilogCore/README.md` の表):
  - 実装 1 つ → 具象型: `ISystemVerilogCodeDocument` → `EditableTextDocument` /
    `ISystemVerilogAutocompleteItem` → `SystemVerilogAutocompleteItem` /
    `IVerilogPopupItem` → `VerilogLabel` /
    `IVerilogAutocompleteItem` + `VerilogSnippetCandidate` →
    `VerilogAutocompleteCandidate` (任意の `insertText` + 導出 `IsSnippet`) /
    `IVerilogSetupFileSettings` → `VerilogProjectSettings` のメソッド /
    `IVerilogParserSettings` + `Projects.IVerilogProjectSettings` →
    **`VerilogProjectSettings`**
  - 実装 1 つ → 具象型 (**RtlEditor2 破棄後**): `IVerilogIncludeFile` +
    `IVerilogIncludeFileFactory` → **`VerilogIncludeFile` /
    `VerilogIncludeFileFactory`** / `IVerilogItemTree` + `IVerilogItem` +
    `IVerilogItemList` → **`VerilogItemProject` / `VerilogItem`** /
    `IVerilogSourceFileParseCache` + `IVerilogSourceFileInstanceCache` +
    `IVerilogInstanceItemSource` + `IVerilogInstanceItemSourceProvider` →
    **`IVerilogSourceFile` のメンバー**
  - 実装 **0 個** (死んでいた): `IVerilogColorPalette` /
    `IVerilogHierarchyNode` / `IVerilogSourceFileInstanceView` /
    `IVerilogInstanceRecorder` / `IVerilogPresentationNotifier` /
    `IVerilogProjectResolver` / `IVerilogSerializableProjectSettings` /
    `IVerilogDiagnosticLog` / `IParsedDocumentMessagesProvider`
- **RtlEditor2 を破棄した**ので、以降「デスクトップ側の追従」は考慮しない。
  これで「editor の `ITextFile` と衝突するから member 名を変える」
  (`Id`→`ID`、`FileRelativePath`→`RelativePath`、`ChildItems`→`Items`) と
  いう理由も**すべて無効**になった。ただし名前の変更はまだ行っていない
  (機械的だが約 100 箇所。必要になったときにまとめて行う)。
- **include と item tree を畳んだ理由**: `IVerilogIncludeFile` は
  editor の `VerilogHeaderInstance` が別型だったため、同じ値を別名
  (`IncludeId` / `IncludeParsedDocument`) で持つ必要があった。
  唯一の実装が `VerilogIncludeFile` になったので契約ごと削除。
  `IVerilogItemTree` / `IVerilogItem` / `IVerilogItemList` も同じ理由で、
  ツリーが `Data.VerilogItem` に来た後は**クラスを包むだけ**だった
  (`VerilogItemList.AddOrUpdate` が `IVerilogItem` を受けて
  `VerilogItem` へキャストし直す、という無意味な往復があった)。
  LSP 側の `InMemoryItemTree` は `VerilogItemProject` の
  `FindByRelativePath` / `FindByName` の**2 つ目の実装**だったので削除。
- **`IVerilogSourceFile` は残した**。理由は「単一継承の都合」:
  唯一の実装 `InMemoryFile` は `VerilogItemFile` を継承しているので、
  クラス化すると `VerilogItemFile` の派生にできない。畳むなら
  `VerilogItemFile` にメンバーを足すことになるが、それは
  「バッファを持つ型」と「持たない型」の区別を壊すので保留。
  代わりに**キャッシュ系 4 契約をこの 1 本に統合**し、
  `as IVerilogSourceFileInstanceCache` のようなキャストを全廃した。

### パーサの重複を解消した (段階 A 完了)

- **`LightweightParser` (640 行) を削除**。パーサが `pluginVerilog` に
  あった時代に「LSP から参照できない」ため自前で書いたもの。Core に
  移った後も「念のため」残っていたが、**2 つの入口とも到達不能**だった:
  - `BuildSymbolsLightweight` は `ParseSystemVerilog` が null か
    `Root == null` を返した時だけ呼ばれる。`ParseEngine` が null を返すのは
    `text == null` / `file == null` だけで、呼び出し側はどちらも非 null。
    `VerilogParser` は `ParsedDocument.Root` を必ず設定してから返す。
  - `GetTokens` のフォールバックは「本物が色スパンを付けなかった」時だけ
    走る = パーサが「塗るものが無い」と判断した時。そこで別スキャナで
    塗り直すと**パース結果と食い違う**だけだった。
- 一緒に消えた型: `ParseResult` / `SymbolInfo` / `ReferenceInfo` /
  `DiagnosticInfo` / `Scope` / `ScopeKind` / `MemberKind` /
  `SystemVerilogNamedElementKindLocal`、および `KindTo*` マッピング。
- **`TokenTypes` / `TokenInfo` は残した**。これは
  `textDocument/semanticTokens` の**ワイヤ語彙** (`rtl/theme` の legend と
  トークン列が同じ語彙で表現される) であって、スキャナの一部ではない。
  ファイル名も `SemanticTokenTypes.cs` に改名。
- 合計 **768 行削除 / 85 行追加**。ビルド 0 エラー、テスト 422 件合格。

### パーサの重複: 残り (段階 B / C、未着手)

- **段階 B**: `ISystemVerilog*` 系 6 interface を Core の
  `Verilog.*` に寄せる。`InMemoryElement` は `Source` プロパティに
  本物の `INamedElement` を抱えており、LSP 側の型は「運搬用の殻」でしかない。
  ただしテストが `AddSymbol(ISystemVerilogNamedElement)` を 8 箇所で使う
  (`AdapterBehaviorTests` / `LspHandlerEndToEndTests` / `UnitTest1`)。
  これは「本物のパーサを通さずシンボルを注入する」フックで、
  `_manualSymbols` フラグが `EnsureBuilt` を止める仕組みもこれ前提。
  **テストフックの設計をやり直す必要がある**。
- ~~**段階 C**: 参照の二重管理~~ → **完了** (`d826093`)。
  `InMemoryElement` がパーサの解決結果 (`Declaration`) を持つようにし、
  `ResolveDeclaration` / `FindReferences` から**名前引き直しを廃止**した。
  以前は `FindDeclarationByName` → `FindDeclarationProjectWide` で
  名前一致していたため、スコープの違う同名 signal や別ファイルの宣言を
  区別できなかった (テストが 1 ファイル 1 名の例だけだったので露見せず)。
  これで `textDocument/references` と `ConnectionCheck` が
  **同じデータ源** (`DataObject.UsedReferences` / `AssignedReferences`) に
  なった (設計方針と一致)。
  副作用として判明したこと: `AppendReferences` が宣言要素を
  **二重に作っていた** (`BuildSymbolsFromParsedDocument` が既にメンバー分を
  登録済み)。参照は 2 つ目の要素にリンクされ、クエリが見る 1 つ目には
  何も付いていなかった。既存要素を再利用する形に修正。
  `FindDeclarationProjectWide` は呼び出し元が消えたので削除。
- **設定契約を畳んだ理由**: `IVerilogParserSettings` と
  `IVerilogProjectSettings` が 2 つあったのは「パーサが別アセンブリにあり、
  UI フリー側からパーサ型 (`SystemTaskParsers` / `SystemFunctions` /
  `GetInstancedBuildingBlock`) を名指しできなかった」ため。パーサが
  SystemVerilogCore に移り (`3b935d5`)、最後のホスト固有メンバー
  (`CreateInstanceItem`) も消えた (`e19d77d`) ので実装は 1 つだけになった。
  結果:
  - `IVerilogProject.Settings` / `IVerilogSourceFile.ProjectSettings` が
    `VerilogProjectSettings?` になり、`as IVerilogParserSettings` の
    キャスト約 30 箇所が消えた。
  - キャスト失敗時の `throw new Exception()` が `ProjectProperty`
    ゲッター群 (`NamedItem` / `WordScanner` / `InterfaceInstance` /
    `Object` / `VirtualInterface`) から消え、素直なプロパティになった。
  - 同じメンバーが 2 回 (可変 `Dictionary` と `IReadOnlyDictionary`) あった
    ものが 1 本になった。
  - `CreateModuleInstanceCandidate` / `CreateKeywordCandidate` /
    `AppendKeywordCandidates` / `GetAutoCompleteTarget` は public メソッド。
    **既定実装がある**ので、ホストは変えたい delegate だけ差す。
  - **ホスト差はインターフェースではなく delegate**
    (`RootPathProvider` / `RelativePathProvider` /
    `ModuleInstanceCandidateFactory` / `KeywordCandidateAppender` /
    `AutoCompleteTargetResolver`)。LSP 側の `InMemoryParserSettings` は
    差し替え対象が消えて死んでいた (宣言だけで `new` 無し) ので削除。
- **死んだ契約の扱い**: 実装 0 個のインターフェースへの `as` キャストは
  **常に null で、呼び出しは無音の no-op** だった。削除時に
  「呼ばれていたつもり」の処理を実際に動く形へ置き換えること:
  - `IVerilogInstanceRecorder.RecordInstance` →
    `IVerilogSourceFile.ChildItems?.AddOrUpdate(...)`
  - `IVerilogPresentationNotifier.NotifyPresentationChanged` →
    `(file as Data.VerilogItem)?.NotifyPresentationChanged()`
  - `IVerilogSourceFileInstanceView` の unwrap は**恒等**だったので削除のみ。
- **残す契約** (`IVerilogSourceFile` / `ISystemVerilogNamedElement` など) は
  「テストが実装する」「parser がホストのバッファ型を知ってはいけない」という
  **実際の 2 実装**があるため。判断は実装数を数えて行う。

### Simulation Setup は project を跨ぐ (確定)

- `SystemVerilogCore.Data.SimulationSetup` は **project を跨ぐ 1 つの compile**。
  `RootSetup.ProjectSetups` が project ごとに 1 setup を持ち、
  `ExternalProjectReferences` が「どの setup がどの setup を参照するか」(edge) を持つ。
- **top は edge ではなく project (setup) に持つ**: `SimulationSetup.EntryPoints`
  (`EntryPoint` = `TopName` / `TopFile` / `InstancePath` のリスト)。
  project A が project B の **別々の file の別々の module** を top として instance できる:
  ```
  B0 // @project B
  u_b0();
  B1 // @project B
  u_b1();
  ```
  B は 1 つの compile unit (setup は共有) で、**entry point は 2 つ**。
  以前は `TopName` / `TopFile` が単数で、しかも edge 側にも `InstancePath` を
  複製していたため、2 つ目以降の top が黙って落ちていた。
- `ExternalProjectReference` は **top を持たない** (Project と Setup だけ)。
  持たせると edge と setup が食い違う。
- **memoise の guard は `EntryPoints.Count`**: instance path 依存の情報なので、
  entry point を足しただけの walk を「何も足していない」と memoise すると
  2 つ目の path が飛ばされる (`CountExternalEntryInstances`)。
- `TopName` / `TopFile` は **先頭 entry point の読み取り専用 convenience**
  (host の "top: ..." 表示用)。全 top が要る時は `EntryPoints` を読む。
- 表示 (`LspHandler.BuildSimulationSetupText`) は **project ごとにセクション化**:
  ```
  === projA (root) ===
  root: <projA の絶対パス>
  top: top

  files (1):
    <projA>/top.sv

  === projB ===
  root: <projB の絶対パス>
  top: B0 (top.u_b0)
       B1 (top.u_b1)

  files (2):
    <projB>/b0.sv
    <projB>/b1.sv
  ```
  **project ごとに root が違う**ので、1 つの merged list にすると
  「どのパスがどの project のものか」が復元できなかった。
  section の中身は **その project 自身の** `EntryPoints` / `Files` /
  `IncludePaths` / `UnfoundModules` (従来の `GetAllFiles()` は参照先を先に
  並べた 1 本のリストで、project 境界が失われていた)。
  並びは root が先頭、以降は `ExternalProjectReferences` の深さ優先。
  `ProjectSetups` にしか居ない project (package / class 経由) は末尾に足す。
- `InMemoryProject.SetPluginRootPath` が `RootPath` を設定していなかったのを修正。
  継承元の `RootPath` が空のままだと project の絶対 root が出せない
  (`IVerilogProject.GetAbsolutePath("")` が null になる)。

### Property メニューはフォーム (確定)

- RTL Hierarchy の **Property** 行は、テキスト (read-only document) ではなく
  **`UiSelectionForm`** を返す。AutoConnect / portConnectionCreate /
  connectionCheck と**同じ機構**に載せている
  (`NodePropertyFormBuilder.Describe` → `UiSelectionFormController` →
  `rtl/ui/open`)。**対話モデルの実装は増やしていない**。
- 行は `name: value` (`kind: file`, `path: src/top.sv`, `errors: 0`, ...)。
  値は `UiSelectionRow.CurrentValue` に載せ、`RenderRow` が
  `name: value` に組み立てる。`Key` は property 名なので、将来
  「宣言へジャンプ」行を足す時もフォームの形を変えずに済む。
- **navigation 行として描く** (`Activate` を設定): property は事実であって
  選択ではないので accept / reject / apply は出さず、Esc で閉じる。
- 新しい form kind **`nodeProperty`** を `rtl/ui/open` に追加。`snippetForm` を
  使い回さないのは、これが **caret 位置ではなく node** のフォームだから
  (document offset が要らない)。
- ノードは `rtl/hierarchyMenuInvoke` の応答が **echo** する
  (`formKind` + `node`)。クライアントはそれをそのまま `rtl/ui/open` へ渡すので、
  「メニューを出したノード」と「フォームのノード」が構造的に一致する。
- `InvokeResult.Text` は Property では**空**。クライアントは
  `formKind` があれば form、無ければ従来どおり text を開く。
- クライアント: `hierarchy.js` の `showNodeForm` が `uiView.showUiForm` に
  委譲する (`require('./uiView')` を defensive に読み込み)。**2 つ目の webview は
  作らない**。`uiView.js` は `options.node` がある時 `nodeScoped` として扱い、
  アクティブエディタ無しでも開ける (RTL Hierarchy は file を開いていなくても使える)。
- `NodePropertyFormBuilder` は事実だけを出す: parse 結果が無ければ
  「parsed: no」と書き、`errors: 0` のような**嘘をつかない**。
  top module だけはホストの simulation setup text から `top:` 行を再利用する。
- **注意**: desktop エディタは別リポジトリ。`InvokeResult.FormKind` を解釈するのは
  まだ VS Code 側だけなので、desktop 側は追従が必要 (Text が空になる)。

### セーブで子ノードが一瞬消える問題 (修正済み)

- 症状: `// @project` で project 外 module を instance している file を
  **Ctrl+S** すると、RTL Hierarchy の子ノードがいったん消えて戻る。
- 原因は **2 つあり、両方直した**。
  1. **サーバ側の空 parse 結果の窓**。`SetText` / `Rebuild` が
     「古い parse 結果を捨ててから parse する」順序だったため、
     その間 `_parsedDocument == null` が見えた。`HasHierarchyChildren` は
     lock を取らずにこれを読む (安く保つため) ので子なしと答え、
     `RegisterNameSpace` 経由の定義解決も「未宣言」を返して
     cross-project instance が解決できなくなっていた。
     → 古い結果は**新しい結果が入るまで残す**。clear + parse 全体を
     `_buildLock` の中で行う (`Monitor` は再入可能なので `EnsureBuilt` を
     内側から呼んでよい)。**「parse 結果なし」を公開しない**のが不変条件。
  2. **クライアント側の描画順**。`send` は fire-and-forget なので、
     `didSave` 直後の `refreshTree()` はサーバの再 parse より先に走り、
     古い parse 結果でツリーを作り直していた。
     → `didSave` では**描画しない**。サーバが `didSave` 後に
     `rtl/hierarchyInvalidated` を push するので、それが順序保証になる。
     クライアントが描画するのは「通知を送れなかった (catch)」時だけ。
- 検証: `CrossProjectHierarchyTests` に
  `SavingTheFile_KeepsTheCrossProjectChild` /
  `EditingThenSaving_KeepsTheCrossProjectChild` /
  `SavingTheFile_KeepsTheFileNodeExpandable` /
  `ReplacingTheText_KeepsThePreviousParseResultReadable` を追加。
  `WebviewScriptTests.DidSave_DoesNotRedrawBeforeTheServerReParsed` が
  クライアント側の順序を固定する。

### Messages は 1 カラム・折り返さない (確定)

- 1 メッセージ = **1 行**: `マーク[行番号] メッセージ` (例 `●[12] undeclared identifier`)。
  以前は マーク / 位置 / 本文 の 3 カラム横並びで、狭いサイドバーでは
  本文が押し出されていた。
- **診断コードは出さない**。`●[18] floating input [verilog/floating-input]` の
  `[verilog/floating-input]` はルール id で、狭い pane では最も長いのに
  読み手にとって最も不要。`publishDiagnostics` には残るので、
  必要ならクライアントが拾える。`MessageListEntry.Code` は削除した。
- **折り返さず横スクロール**。`UiText.NoWrap = true` を立て、
  クライアントは `white-space: pre` で 1 行のまま、pane 側が
  `body { overflow-x: auto }` で横スクロールする。
  - 折り返すと**メッセージが語の途中で切れ、次の行のマークが前の
    メッセージの途中に落ちる**ので、一覧が走査できなくなる。
  - スクロールバーは **`body` に 1 つだけ**。`#root` に置くと
    最終行の下に出て、一番下までスクロールしないと触れない。
    行ごとに `overflow` を付けると**メッセージごとにスクロールバー**が
    出るので、どちらも不可。
  - `NoWrap` は **`Kind` と別の軸**にしてある。`Kind` は 1 択
    (normal / muted / monospace / error / warning …) なので、
    enum に `NoWrap` を足すと**重要度の色が消える**。
- `scope == "workspace"` の時だけファイル名を出す (`●[top.sv:12] ...`)。
  current file scope では全行同じファイルなので幅の無駄。
- 実装は `MessageListController.BuildRow` / `BuildLine`。row は
  `Horizontal = false` で **UiText 1 つだけ** (2 つ目を足すと 3 カラムに戻る)。
- 旧テスト (`loc:` ノード前提) は `sev:` の行テキスト前提に更新した。
- テスト: `Build_MessageRowsDoNotWrap` (NoWrap と重要度色の両立)、
  `Renderer_HonoursTheNoWrapFlag` (renderer の `node.noWrap` と
  `messageView.js` の `body { overflow-x: auto; }`)。

### wrapper の Simulation ダミーメニュー

- `SystemVerilogLanguageServerWrapper/WrapperSimulationContribution.cs`。
- **サーバの既存 "Simulation" flyout に足す** (`MenuId.Simulation` を親に指定)。
  同じラベルの flyout を 2 つ作らない。
- 行: `Run Simulation` / `Create FileList` / `Show WaveView` /
  `Open Simulation Folder` / `Terminal on Simulation Folder`
  (id は `wrapperSimulation.*`)。`ContributedByHost = true` + `Hosts.VsCode`。
- **Group は 20〜60**。組み込みの `Simulation Setup` が group 10 なので
  それが先頭に残り、stub が続く。
- **中身は空**: 各 `Invoke` は「何をするか + 対象ノード」を text で返すだけで、
  simulator も file 操作も起動しない (`RunSimulation` / `CreateFileList` /
  `ShowWaveView` / `OpenSimulationFolder` / `TerminalOnSimulationFolder` が
  実装を書く場所)。`Operation` / `Message` は返さない。
- 常に登録する (examples と違い設定で OFF にしない): wrapper 自身の機能で、
  何も起動しない stub だから「空の設定 = 素のサーバ」を壊さない。
- クライアント側は **`hierarchy.js` の `GENERATED_HIERARCHY_MENU_IDS` に
  id を足す**必要がある (足さないと VS Code が command not found を出す)。
  `package.json` は `--write-hierarchy-menu-manifest` で再生成済み。
  **注意**: その id 配列を読むテストの regex は `[^\]]*` なので、
  配列の**中にコメントを書くと壊れる**。コメントは配列の外に置くこと。

### クロスプロジェクトノードの見た目

- `IBuildingBlockInstantiation.SourceProjectName` (parse 時に確定) と
  `InstantiatingItem.Project.Name` を比較し、
  `VerilogInstanceItem.IsCrossProject` → `IVerilogTreeNode.IsCrossProject` に載せる。
- LSP は **`labelStyle: "crossProject"`** (意味名。色ではない) を返す。
  拡張は `LABEL_STYLES` で `errorForeground` に写し、
  **`FileDecoration`** でラベルを着色する (TreeItem に色 API が無いため。
  `resourceUri` は **ノードごとに一意** にする — 共有すると TreeItem の identity が
  衝突して 1 行に潰れる)。

### wrapper での menu / snippet 追加例

- **menu 行を C# で足す**: `HierarchyMenuCatalog.Register` に
  `ContributedByHost = true` + `Hosts` を付けて登録し、
  `IMenuContribution.GetDisabledReason` / `Invoke` で答える。
  例は **`SystemVerilogLanguageServerWrapper/WrapperExampleContribution.cs`**
  (`examples: { enabled: true }` で有効化。既定 OFF —
  「空の設定ファイルは素のサーバと同一」を壊さないため)。
- **snippet を設定ファイルで足す**: `snippets.entries[]` に `template`
  (VS Code snippet 記法) を書く。同じ文字列を plain text にも描画して両ホストへ渡す。
  計算が必要な snippet は C# (`WrapperExampleContribution.BuildSnippet`)。
- サーバ側の受け口は
  `SnippetProvider.ContributedSnippetFactory` / `IMenuContribution.BuildSnippet`。
  **組み込み名は先に switch が答える**ので、ホストが既存 tool を上書きすることはできない。
  未知の名前は **parse 完了チェックより先に** ホストへ問い合わせる
  (リテラル snippet は parse 結果を必要としないため)。

## 現状の実装で押さえるべき点

- **プロトコル**: 標準 LSP + `rtl/*` カスタムリクエスト。`rtl/hierarchy` はサーバ発行の
  opaque `expandToken` をそのまま返す方式 (クライアントはパスも index も組み立てない)。
- **ツリー変更通知**: `VerilogItem.PresentationChanged` → `LspHandler` → `rtl/hierarchyInvalidated`。
  データ層は「変わった」と言うだけ。反映は購読側。
- **ファイル操作**: サーバは `ClientOperation` (`createFolder` / `createFile` / `delete` / `reveal`) を返し、
  実行は拡張が `vscode.workspace.fs` で行う (remote / virtual FS を壊さないため)。
- **サーバ記述 UI**: `SystemVerilogCore.Ui.UiNode` (stack / text / button / divider) をサーバが返し、
  拡張は描画と入力転送だけを行う。色はセマンティック (`Primary` / `Danger` / ...) で、各ホストが
  自前のパレットに写す。語彙を増やすのは両側の変更になるので安易に増やさない。
  ただし **`UiText` のプロパティ追加は語彙追加ではない**（例 `NoWrap`: 折り返すかは
  行の形から決まる意味で、描き方はホストの裁量）。`Kind` に詰め込むと 1 択の軸が
  壊れる（重要度の色が消える）ので、直交する性質はプロパティにする。
- **メニュー / ツール / スニペット / メッセージ一覧は C# が単一の定義**。
  VS Code 側の `package.json` は `HierarchyMenuCatalog` から生成する (`npm run generate-menu`)。
  VS Code は `contributes` を読み込み時に一度しか読まないため、生成を忘れると
  「メニューが増えない」がログにも出ない。
- **バンドルサーバ**: `server/` (Windows) と `server-linux-x64/` (Linux) の 2 つ。
  拡張フォルダが大きくなると拡張ホストが exit code 134 で落ちるため、prune が必須。
  `dotnet publish -o` は削除しないので、必ず空にしてから publish する。

## 未解決 / 注意が必要な点

- **テストの 2 層構造**: デスクトップエディタ非依存の 422 件は常に動く。実パーサ依存の層
  (`SvTestsParserTests` / `ParserBackedAdapterTests` / `VerilogTreeBuilderTests` / `SimulationSetupTests` /
  `UiControllerRoundTripTests` / `ConnectionCheckTests` ほか計 26 ファイル) は
  `CodeEditor2VerilogPlugin` が無いと **コンパイル対象から外れる**ため、
  このリポジトリ単体では**検証されない**。
  デスクトップ側のチェックアウトと一緒に回す運用を決める必要がある。
  **`ConnectionCheckTests` はこの層**: 階層横断トレース (子モジュールの driver を
  port connection 越しに見つける) は実パーサでしか確かめられない。
- **ビルド時のファイルロック**: wrapper を起動したまま `dotnet build` すると
  `MSB3027` / `MSB3021` で**失敗する** (コードのエラーではない)。
  エージェント作業時は `-p:BaseOutputPath=obj/agentbin/` を付けると
  実行中のプロセスと衝突しない。この回避策は検証済み。
- `RuleSetTests.IsRuleFilePath_AcceptsBothSpellings` は `#if PLUGIN_VERILOG_UNAVAILABLE` で
  実質スキップされる (対象の `IsRuleFilePath` が plugin 側にあるため)。
  `SystemVerilogCore` に移せるなら移すのが本筋。
- `BundledServerUiTests` は `server/` が未生成だと**ビルド済み wrapper にフォールバック**する。
  つまり「バンドルが古い」という本来の退行検出力は、`update-server` 後でないと働かない。
- `LspHandler.Unimplemented.cs` は**ファイル分割であってスタブ一覧ではない**。
  `formatting` / `rangeFormatting` / `rename` / `prepareRename` / `signatureHelp` /
  `declaration` / `typeDefinition` / `implementation` / `documentHighlight` /
  `foldingRange` / `selectionRange` / `documentLink` / `semanticTokens/range` /
  `workspaceSymbol` は**実装済み**。本当に空なのは `codeAction` / `codeLens` /
  `inlayHint` / `onTypeFormatting` / `completionItem/resolve` / `executeCommand` の 6 つ。
  ファイル名に引きずられて「未実装」と判断しないこと (本文を読む)。
- `SystemVerilogCore/Class1.cs` は互換用の空シムとして残っている。削除可否は未判断。
- 旧リポジトリ名 (`RtlEditor2`) を含むコメントは、パス・ワークスペース名・スリム名
  (`RtlEditor2`) を実名 (`SystemVerilogVSCodeExtension.*`) に揃えた。
  `%APPDATA%\RtlEditor2` (wrapper の設定ディレクトリ) は**実装が使う固定値**なので変更しない。

## Next Steps

> **実機確認は `testRtl/README.md` に手順を固定した。** `testRtl/` は
> 3 フォルダの multi-root ワークスペースで、下の 1 / 2 / 6 / 12 と
> Property フォーム・Simulation Setup の項目がそこに手順つきで並んでいる。
> コードを変えたらこの README のチェックリストを上から実行する。

1. ~~Connection Check を実機で確認する~~ → `testRtl/README.md` の「3. Connection Check」。
   自動テストは「行が出る」「HostAction が 2 つ出る」までしか見ていない。
   `selectHierarchyNode` は `view.reveal(..., { expand: true })` で祖先を開くので、
   折りたたまれた深いノードでも届くはず — 実機で確かめる。
2. ~~`// @project` ノードの赤ラベルを実機で確認する~~ →
   `testRtl/README.md` の「1. `// @project` は必須で、そのノードは赤」。
   自動テストは `labelStyle` の受け渡しまでしか見ていない
   (VS Code の描画は GUI でしか確かめられない)。
3. `LspHandler.Unimplemented.cs` のうち本当に空な 6 つ (`codeAction` / `codeLens` /
   `inlayHint` / `onTypeFormatting` / `completionItem/resolve` / `executeCommand`) を、
   拡張が既に provider 登録済みのものから順に実装する。
4. 実パーサ依存の 26 テストファイルを回す運用を決める (デスクトップのチェックアウトを
   並べた状態で `-p:PluginVerilogAvailable=true` を CI で回す、など)。
5. `RuleSetTests.IsRuleFilePath` の対象を `SystemVerilogCore` へ移せるか検討する
   (移せれば実質スキップが 1 件減る)。
6. ~~名前空間分離の実地確認~~ → `testRtl/README.md` の
   「1. `// @project` は必須…」「2. 同名 module が衝突しない」。
7. ~~`testRtl/` の扱いを決める~~ → **決着: 追跡対象にした**。手動検証の資産で、
   手順ごと `testRtl/README.md` に書いた。`.gitignore` には入れない。
8. `snippetForm` の適用後テキストを実機で確認する (自動テストは「1 編集 + closePanel」まで)。
   `portConnectionCreate` の行フォームは `plainText` を書くので、tab stop は残らない。
   必要なら「フォーム適用後もタブストップを残す」版を検討する。
9. **Connection Check のトレース範囲**: 現状は **port connection** だけを辿る。
   未対応は (a) `// @scope` の仮想スコープ越しの参照 (b) interface / modport 経由
   (c) 名前だけ一致する別 signal を誤って繋ぐ可能性 (式のテキスト一致で判定しているため)。
   (c) は `ConnectsTo` が識別子境界を見ているので実害は小さいが、
   式の構造を辿る版に置き換えられるならその方が正確。
10. **Simulation メニューの中身**: 行と menu 配線は完成、**本体は空**。
    `WrapperSimulationContribution` の 5 つの private メソッドが実装を書く場所。
    実装に要る材料は既にある: ファイルリストは
    `SystemVerilogCore.Data.SimulationSetup`、folder の reveal / terminal は
    `ClientOperation` ではなく **client 側のコマンド**が要る (wrapper は
    VS Code コマンドを実行できない) ので、その受け渡し方法を決める必要がある。
11. **`SetText` / `Rebuild` の不変条件を守る**: 「parse 結果なし」を公開しない、
    という不変条件は今後も壊しやすい。新しい reader を足す時は
    `_parsedDocument` を直接読まず `ParsedDocument` (lock を取る) か
    `HasHierarchyChildren` の意味を確認すること。
11b. **`RegisterNameSpace` にメンバーを足す時**: **ロックを持ったまま
    `IVerilogNameSpaceFile` を触らない**（触ると parse が走り、その parse が
    `Register` で書き込みロックを取りに来る）。表引きはロック内、ファイルの
    読み出し・述語の適用はロック外、という形を守ること。詳細は
    「名前空間のロックはファイル呼び出しを跨がない」。
12. ~~Messages の 1 カラム化を実機で確認する~~ → `testRtl/README.md` の
    「6. Messages is one column」。自動テストは行テキストまで。
    狭い Auxiliary Bar で折り返しが読めるかは GUI でしか分からない。
13. **desktop エディタを `InvokeResult.FormKind` に追従させる**。
    ただし **RtlEditor 互換は破棄した**ので、これは「やる必要がある」項目ではなく
    「desktop 側を保守するなら必要」な参考情報。本リポジトリの作業対象ではない。
14. ~~Property フォームを実機で確認する~~ → `testRtl/README.md` の「4. Property form」。
    自動テストは行の内容と「accept/reject/apply が出ないこと」まで。
15. ~~Simulation Setup の project 横断を実機で確認する~~ →
    `testRtl/README.md` の「5. Simulation Setup across projects」。
    自動テストは `SimulationSetupCrossProjectTests` の 4 件
    (2 module / 別 file / 同一 module 2 回) で top 行と file list まで。
16. **`ExternalProjectReference.InstancePath` を消した影響**: 旧 API は
    edge 1 本につき path 1 本だった。backend (simulator 連携) が library 境界を
    path で決めている場合、`EntryPoints` の `InstancePath` に読み替える必要がある。
    これは本リポジトリ内で完結する項目 (backend は `SimulationSetup` を読む側)。
17. ~~`WalkBelow` に循環検出が無い~~ → **完了**。パス上の identity で止める。
    詳細は「walk はパス上の循環で止める (確定)」。
    残る最適化: `WalkAllHierarchiesToLeaves` は**全ファイルを起点に歩く**ので、
    同じ部分木を起点の数だけ辿り直す（パースはキャッシュで省けるが、再帰は走る）。
    **ウォーク全体で 1 つの訪問済み集合を共有**すれば減らせるが、
    パス上の集合とは別物なので、混同しないこと（共有すると兄弟が飛ぶ）。
18. **`instanceParsedDocuments` のメモリ**: key 単位で 1 件なのでノード数には
    比例しないが、`ClearInstanceParsedDocuments` はテキスト変更時にしか呼ばれ
    ない。長寿命セッションでパラメータ違いのキーが増え続ける可能性は未評価。
