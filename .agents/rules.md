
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

