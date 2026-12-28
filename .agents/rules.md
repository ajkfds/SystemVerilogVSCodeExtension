
実装を行った場合、execute_command toolを使って```dotnet build```を実行し、ビルドエラーがないか確認してください。
最後にexecute_command toolを使って適切なコミットメッセージをつけて全修正をgit repositoryにcommitしてください。


### コンテキスト管理と作業ルール
本プロジェクトでは、以下のファイル構成に基づいたコンテキスト管理を行います。エージェントは各ファイルの役割を理解し、適切に参照・更新を行ってください。

#### 1. ファイルの役割
- **`.agents/rules.md` (当ファイル)**: 
    - あなたの振る舞い、コーディング規約、守るべき制約事項が記載されています。適宜参照し、ルールを遵守してください。
- **`.agents/overview.md`**:
    - プロジェクト全体の目的、技術スタック、アーキテクチャの指針が記載されています。設計判断が必要な際や、新しいタスクを開始する際に参照してください。
- **`memory/state.md`**:
    - 作業の「現在の状態」**だけ**を保持するファイルです。設計方針、進行中タスク、未解決課題、メモ。
    - **完了したタスクの詳細は書かない**（下記 `memory/history/` へ移す）。
- **`memory/history/`**:
    - 完了済みタスクの記録（経緯・原因・実測値・コミットハッシュ）。`README.md` が索引。
    - `state.md` から溢れた分の保管場所で、必要になったときに grep する。
- **`memory/vscode_extension_debugging.md`**:
    - VS Code 拡張のデバッグ情報（ログの出力先、起動失敗の切り分け手順、症状別の一次情報）を保持します。拡張の不具合を調査する際に参照してください。
- **`memory/*_architecture.md`**（`wrapper_architecture` / `vscode_extension_architecture` / `ui_architecture` など）:
    - 特定領域の設計判断と経緯。`state.md` はこれらを**要約 + 参照**するだけにする。

#### 2. 作業フローの義務
- **タスク開始時**: 必ず `memory/state.md` を読み込み、現在の進捗とNext Stepsを確認してください。
- **作業中**: 新たな方針決定や技術的な検討を行った場合は、随時 `project_overview.md` を参照・更新してください。
- **作業終了時**: `memory/state.md` を最新の状態に更新してください。次に何を行うべきかを明確に記載してください。
- **state.md の肥大化を防ぐ（重要）**:
    - `state.md` は**セッション開始時に必ず読む**ファイルなので、大きくなると毎回のコストになる。
      過去に 1.39 MB / 9,260 行まで育ち、ほぼ全部が完了済みタスクの記録になっていた。
    - タスクが完了したら、`state.md` には**要約だけ**を残し、詳細（原因・実測値・試して撤回した案・
      コミットハッシュ）は `memory/history/archive-NN.md` へ移す。
    - 目安: **`state.md` は 500 行以下**。超えたら `memory/history/` へ切り出す。
    - 切り出しは**行の欠落を機械的に検算**して行う（移した行数と書いた行数が一致すること）。

#### 3. 遵守事項
- 成果物（コード）とメタデータ（ログ・指示）を混同させないこと。
- `memory/state.md` を更新する際は、読みやすさを保つためマークダウンのリスト形式を維持してください。

#### 4. 設計方針（確定・最優先）
- **`memory/state.md` 冒頭の「設計方針 (確定・遵守)」と `.agents/overview.md` の「設計方針」は
  個別タスクの指示より優先する。** 実装前に必ず目を通すこと。
- 要旨:
  - データ保持の基盤は **SystemVerilogCore**。`VerilogItem` が全 VerilogFile / Instance をツリー状に保持し、
    **Updater も SystemVerilogCore 内**にある。**スレッドフリー**にアクセスできること。
  - アクセス経路は **SystemVerilogLanguageServer を基準**に設計する。
    **LSP は自前でデータ保持せず** SystemVerilogCore から取得する。
  - **2 つのホストが並列に同じ契約へ接続する**:
    `SystemVerilogLanguageServer → SystemVerilogCore`（基準）と
    `pluginVerilog → SystemVerilogCore`（基準に準じる。専用経路を作らない）。
    **RtlEditor は SystemVerilogLanguageServer を介さない。**
  - **RtlEditor の整備は後回し**。エディタ内部の `Data.Item` / `NavigateNode` との二重は許容するが、
    **機構は SystemVerilogCore に委譲**し、**内容を反映する機構にとどめる**。
- 禁止: ホスト側にツリー / parse 結果 / buffer の新しい保持場所を追加する・エディタ専用 API を新設する・
  データ層から `Dispatcher` を参照する。

#### 5. ドキュメントの置き場所（確定）

- **Wrapper 側からの機能追加機構は `SystemVerilogLanguageServerWrapper/README.md` に書く。**
  対象は wrapper が「足す」側のすべて:
  - `wrapper.settings.yaml` の各セクション（`menu` / `tools` / `snippets` /
    `projectSettings` / `server`）
  - `IMenuContribution`（メニュー行・ツール行・スニペット）
  - `LspServerOptions.FormFactory`（フォーム）
  - `LspServerOptions.HierarchyAnalysis`（階層解析の共有）
  - `LspServerOptions.ConfigureProjectSettings`（プロジェクト設定への追加）
  - 上記を **どう使うか** の方針（データを持たない / サーバに聞く /
    fallback であって override ではない / 空の設定は何も変えない）
- **理由**: 読み手が違う。`memory/` は**このリポジトリの作業者**（実装の経緯と
  判断の記録）向け、README は**wrapper を設定・拡張する人**向け。
  機構の使い方を `memory/` にだけ書くと、設定する人が読めない。
- **`memory/` 側には設計判断と経緯だけを書く**（なぜその形にしたか、
  何が代替案で何が起きたか）。使い方の手順・YAML の例・コード例は README。
  両方に書く場合は、**README が正**で `memory/` は要約 + 参照にする。
- サーバ側の LSP 契約（`rtl/*`、標準メソッドの対応）は
  `SystemVerilogLanguageServer/README.md`。コアのデータ契約は
  `SystemVerilogCore/README.md`。**wrapper 固有の話はここに混ぜない。**

#### 6. コメント規約（確定）

- **過剰なコメントは削減する**。コメントは処理の説明ではなく
  **コードから復元できない情報**の置き場所。
- **優先して残す (ADR 的コメント)**: その形にした理由 / 却下した代替案 /
  実測で踏んだ罠 / 仕様の根拠 (IEEE 1800-2017 の節番号) / 層をまたぐ契約 /
  一見おかしいが意図的な箇所。**半年後の読み手が誤解する行**を優先する。
- **書かない**: コードを読めば分かる処理の要約、引数名・型から読み取れる情報、
  `<param>` の言い換え、git が持つ履歴、願望だけの TODO。
- **1 項目は 1 行**。長い説明は「なぜ」を 1 行に圧縮し、詳細は `memory/` か
  README に置いて 1 行から参照する。箇条書きの入れ子も 1 行ずつ。
- **BNF / 文法記述は消さない**: parse 対象言語 (Verilog / SystemVerilog) の
  BNF (`::=` を含む引用ブロック・コメント) は実装の根拠なので、
  **削除・要約しない**。コメント削減の対象外。
- 迷ったら「この行だけ読んで意図を誤解しないか」で残す / 消すを決める。

