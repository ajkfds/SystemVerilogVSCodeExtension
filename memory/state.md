# 現在の状態

- 最終更新: ドキュメント整備 (VS Code 拡張リポジトリとしての現状を反映)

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
- **テスト**: `dotnet test SystemVerilogLanguageServer.Tests/...csproj` で **291 件合格**。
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
- **メニュー / ツール / スニペット / メッセージ一覧は C# が単一の定義**。
  VS Code 側の `package.json` は `HierarchyMenuCatalog` から生成する (`npm run generate-menu`)。
  VS Code は `contributes` を読み込み時に一度しか読まないため、生成を忘れると
  「メニューが増えない」がログにも出ない。
- **バンドルサーバ**: `server/` (Windows) と `server-linux-x64/` (Linux) の 2 つ。
  拡張フォルダが大きくなると拡張ホストが exit code 134 で落ちるため、prune が必須。
  `dotnet publish -o` は削除しないので、必ず空にしてから publish する。

## 未解決 / 注意が必要な点

- **テストの 2 層構造**: デスクトップエディタ非依存の 291 件は常に動く。実パーサ依存の層
  (`SvTestsParserTests` / `ParserBackedAdapterTests` / `VerilogTreeBuilderTests` / `SimulationSetupTests` /
  `UiControllerRoundTripTests` ほか計 25 ファイル) は `CodeEditor2VerilogPlugin` が無いと
  **コンパイル対象から外れる**ため、このリポジトリ単体では**検証されない**。
  デスクトップ側のチェックアウトと一緒に回す運用を決める必要がある。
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

1. `LspHandler.Unimplemented.cs` のうち本当に空な 6 つ (`codeAction` / `codeLens` /
   `inlayHint` / `onTypeFormatting` / `completionItem/resolve` / `executeCommand`) を、
   拡張が既に provider 登録済みのものから順に実装する。
2. 実パーサ依存の 25 テストファイルを回す運用を決める (デスクトップのチェックアウトを
   並べた状態で `-p:PluginVerilogAvailable=true` を CI で回す、など)。
3. `RuleSetTests.IsRuleFilePath` の対象を `SystemVerilogCore` へ移せるか検討する
   (移せれば実質スキップが 1 件減る)。
4. `memory/history/` に完了タスクを積む運用を開始する (現時点では履歴なし)。
5. `testRtl/` (git 管理外の作業用フォルダ) の扱いを決める。
