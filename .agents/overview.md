# SystemVerilogVSCodeExtension (RtlEditor2 - VS Code host)

A **VS Code extension** for SystemVerilog / Verilog, plus the language tooling it
runs on. This repository is the VS Code host of RtlEditor2, split out of the
desktop (Avalonia) editor.

> **Beta Version Notice**: This project is currently in the early prototype stage.

## 設計方針 (確定・全作業の前提)

> データ保持の基盤は **SystemVerilogCore** に持たせる。`SystemVerilogCore.Data.VerilogItem` が
> 全ての VerilogFile / Instance 類を Tree 状に保持する。**Updater も SystemVerilogCore 内**に持つ。
> これらのデータへのアクセスは**スレッドフリー**に行えるようにする。
>
> ここへのアクセスは **SystemVerilogLanguageServer からのアクセスをベースに設計**する。
> SystemVerilogLanguageServer は**自前でデータ保持せず**、SystemVerilogCore から取得する。
>
> **このリポジトリには 2 つのホストのうち 1 つしか無い。** デスクトップエディタ
> (`pluginVerilog` → SystemVerilogCore) は**別リポジトリ** (RtlEditor2) にあり、ここには無い。
> ここにあるのは `SystemVerilogLanguageServer → SystemVerilogCore` (基準経路) と、
> その上に載る VS Code 拡張である。
>
> `RtlEditorVscodeExtension` は **SystemVerilogLanguageServer を介す**側のホストであり、
> エディタ内部の `Data.Item` / `NavigateNode` のような二重保持を**持たない**。
> 拡張は**表示のみ**で、判断・計算・知識はすべて C# 側に置く。

### 層と責務

| 層 | 責務 | 禁止事項 |
|---|---|---|
| **SystemVerilogCore** | データ (`VerilogItem` ツリー)・更新規則 (`VerilogTreeBuilder`)・適用 (`VerilogTreeUpdater`)・ノード生成 (`VerilogItemFactory`)・パーサ・メニュー・スニペット文字列。**UI フリー** | Avalonia / CodeEditor2 / `Dispatcher` を参照しない |
| **SystemVerilogLanguageServer** | **基準実装**。SystemVerilogCore から取得して LSP に変換するだけ | **自前でデータ保持しない** |
| **SystemVerilogLanguageServerWrapper** | `wrapper.settings.yaml` の適用 + メニュー行の追加登録。その後サーバの LSP ループを**同一プロセスで**実行 | ツリー / parse 結果 / buffer を保持しない |
| **RtlEditorVscodeExtension** | 表示のみ (ツリー・メッセージ・フォーム・スニペット・ツールメニュー) | サーバが判断できることを判断しない (ラベル・可否・順序・"accept" の意味) |
| **SystemVerilogLanguageServer.Tests** | 上記 3 アセンブリの契約と生成物の検証 (xUnit) | テスト対象の規則を再実装しない |

**拡張は SystemVerilogLanguageServer を介す。** サーバは SystemVerilogCore の契約に接続し、
拡張はサーバの `rtl/*` リクエストだけを見る。拡張から SystemVerilogCore へ直接触る経路は作らない。

### スレッドフリー性

- ツリーと parse 結果は**複数スレッドから参照・更新**できること (UI スレッドを要求しない)。
- 変更は**通知のみ** (`VerilogItem.PresentationChanged`)。**どう反映するかは購読側の責務**。
- データ層から `Dispatcher` / UI 型を参照しない。反映は購読側 (LSP = `LspHandler` の
  `rtl/hierarchyInvalidated` push) が行う。

### アクセス経路

```
        SystemVerilogCore (データ + 規則 + Updater、スレッドフリー)
                ↑
                │  基準となる経路 (契約 = SystemVerilogCore.*)
                │
        SystemVerilogLanguageServer   ← 自前でデータを持たない
                ↑
                │  LSP (標準メソッド + rtl/* カスタムリクエスト)
                │
        RtlEditorVscodeExtension      ← 表示のみ。判断はサーバに置く
```

| 経路 | 位置づけ |
|---|---|
| **SystemVerilogLanguageServer → SystemVerilogCore** | **基準**。この形を先に決める |
| **RtlEditorVscodeExtension → SystemVerilogLanguageServer** | 表示のみ。サーバが返した木・行・文字列を描くだけ |
| *(pluginVerilog → SystemVerilogCore)* | デスクトップエディタ側。**別リポジトリ**。ここには無い |

**新機能は LSP のアクセス形を先に決める**。拡張都合の API を先に作らない。
拡張側に新しい判断ロジックを足すのではなく、`SystemVerilogCore` のカタログ
(`HierarchyMenuCatalog` / `ToolMenuCatalog` / `UiNode` ツリー) に足す。

## Key Features

- **Hierarchy Awareness**: Verilog/SystemVerilog parser that understands `parameter` and `generate` blocks.
- **Tree Navigation**: the **RTL Hierarchy** view, mirroring the desktop editor's NavigatePanel.
- **Intelligent Completion**: context-aware completion from the parsed RTL structure.
- **Semantic highlighting**: colours come from the parser (not a TextMate grammar), so a
  declaration and a reference are coloured by what the parser knows them to be.
- **Messages pane**: the parse messages, flat and severity-coloured, next to the editor.
- **Snippets / tool menu / auto-connect form**: the desktop editor's tools, driven by the
  same C# code (tab stops in VS Code, highlights in the editor).
- **Cross-Platform**: Windows and Linux bundles are both shipped in the `.vsix`.

## Language Support

- **Verilog (IEEE 1364)**: Core features fully supported.
- **SystemVerilog (IEEE 1800)**: Partial support (Active development in progress).

## Project Structure

```
SystemVerilogVSCodeExtension/             # main repository (git add/commit here)
├── SystemVerilogCore/                    # submodule: UI-free data / rules / parser
├── SystemVerilogLanguageServer/          # submodule: LSP server (基準経路)
├── SystemVerilogLanguageServerWrapper/   # submodule: 拡張が起動するバイナリ
├── SystemVerilogLanguageServer.Tests/    # xUnit テスト (本リポジトリ内)
├── RtlEditorVscodeExtension/             # submodule: VS Code 拡張 (plain JS)
├── SystemVerilogVSCodeExtension/         # solution scaffold (placeholder project)
│   ├── SystemVerilogVSCodeExtension.slnx
│   └── SystemVerilogVSCodeExtension/
├── SystemVerilogVSCodeExtension.sln      # 5 プロジェクト
├── SystemVerilogVSCodeExtension.code-workspace
├── .vscode/                              # デバッグ構成はここだけ
└── .agents/                              # 本リポジトリの作業ルール / 概要
```

> **デスクトップエディタは本リポジトリに含まれない。**
> `RtlEditor2.Desktop` / `CodeEditor2` / `CodeEditor2VerilogPlugin` / `AjkAvaloniaLibs` /
> `AvaloniaEdit` / `AjkLibs` / `ajkCefGlue` などは RtlEditor2 側にある。
> 本リポジトリの 4 サブモジュールは**フラット配置** (`<name>/<name>/` ではない)。

> **`SystemVerilogVSCodeExtension/` は足場であって製品ではない。** 中のプロジェクトは
> `Console.WriteLine("Hello, World!")` のプレースホルダで、.NET ソリューションが
> 3 ライブラリと拡張フォルダをまとめるために存在する。

> **テストは本リポジトリ内にある** (`SystemVerilogLanguageServer.Tests`、サブモジュールではない)。
> デスクトップエディタを持たないチェックアウトでも **343 件が合格**する。
> 実パーサを駆動する一部のテストは `CodeEditor2VerilogPlugin` (別リポジトリ) を必要とし、
> `.csproj` の `PluginVerilogAvailable` で検出して、存在する場合のみコンパイルする。

### サブモジュール一覧

| サブモジュール | URL | 用途 |
|---|---|---|
| `SystemVerilogCore` | git@github.com:ajkfds/SystemVerilogCore.git | UI フリーなデータ / 規則 / パーサ |
| `SystemVerilogLanguageServer` | git@github.com:ajkfds/SystemVerilogLanguageServer.git | LSP サーバ |
| `SystemVerilogLanguageServerWrapper` | https://github.com/ajkfds/SystemVerilogLanguageServerWrapper.git | サーバの設定・メニュー拡張（拡張が起動するバイナリ） |
| `RtlEditorVscodeExtension` | https://github.com/ajkfds/RtlEditorVscodeExtension.git | VS Code 拡張 |

### コミット時の注意

サブモジュールは**フラット**なので、パスは 1 段だけ:

```bash
git -C SystemVerilogCore add Documents/Foo.cs
git -C SystemVerilogCore commit -m "..."
```

その後スーパープロジェクトで新しい commit を記録する:

```bash
git add SystemVerilogCore && git commit -m "..."
```

❌ `cd <submodule> && git ...` — `cd` は使えない
❌ `git add <submodule>/<path>` — メインディレクトリからサブモジュール内のファイルへは届かない
❌ `git -C SystemVerilogCore add SystemVerilogCore/Documents/Foo.cs` — パスが二重になる

## 改行コード規約 (確定)

- **新規に作成 / 変更するファイルの改行は LF に統一する**（CRLF を混ぜない）。
- 理由: CRLF と LF が混在すると、`replace_in_file` の SEARCH ブロックが
  **一致せずに失敗する**（過去に多発した）。ツール側の不具合ではなく、
  ファイル内で改行が揃っていないことが原因。
- このリポジトリは `core.autocrlf=false` で、`.gitattributes` も置いていない。
  つまり**書いた改行がそのままコミットされる**。Windows のエディタ / ツールで
  保存しても CRLF にしないこと（LF を明示する）。
- 既存ファイルを全面書き換えする時も LF のまま維持する。CRLF を検出したら
  そのファイルの修正と一緒に LF へ揃えてよい（混在のまま放置しない）。
- 確認と修正は `tools/LineEndings`:
  ```bash
  dotnet run --project tools/LineEndings -- <file> [<file> ...]
  ```
  対象ファイルの CRLF / 単独 CR を LF に直し、何行直したかを出力する
  （`git ls-files --eol <path>` が `w/lf` なら既に LF）。

## build方法

ワーニングが大量にあるので、build時にはerrorのみ参照してください。

```
dotnet build SystemVerilogVSCodeExtension.sln -clp:ErrorsOnly
```

拡張が起動するバイナリ（wrapper）を build する（server → Core も連鎖で build される）:

```
dotnet build SystemVerilogLanguageServerWrapper/SystemVerilogLanguageServerWrapper.csproj -clp:ErrorsOnly
```

テスト:

```
dotnet test SystemVerilogLanguageServer.Tests/SystemVerilogLanguageServer.Tests.csproj
```

デスクトップエディタが無いチェックアウトで **343 件合格**。実パーサを駆動するテストは
`CodeEditor2VerilogPlugin` (別リポジトリ) がある場合のみコンパイルされる
(`PluginVerilogAvailable` で自動検出、`-p:PluginVerilogAvailable=true` で強制)。

> `MSB3027` / `MSB3021`（"file is being used by another process"）はコードのエラーではない。
> 起動中の言語サーバや Visual Studio が DLL を掴んでいる。閉じてから再 build する。

拡張自体に build 工程は無い（plain JavaScript）。`.vsix` の作成は
`RtlEditorVscodeExtension/README.md` を参照。

## ドキュメント

| ドキュメント | 内容 |
|---|---|
| `.agents/rules.md` | 作業ルール（build / commit / コンテキスト管理 / コメント規約） |
| `.agents/overview.md` | 本ファイル。目的・設計方針・層 |
| `memory/state.md` | **現在の状態**（設計方針・進行中・Next Steps） |
| `memory/history/README.md` | 完了タスクの索引（詳細は `state.md` から退避） |
| `memory/vscode_extension_architecture.md` | 拡張側の設計（トランスポート・ツリー・view・生成物） |
| `memory/wrapper_architecture.md` | wrapper の存在理由と境界 |
| `memory/vscode_extension_debugging.md` | 拡張のデバッグ（ログ出力先・exit code 134・切り分け） |
| `RtlEditorVscodeExtension/README.md` | 拡張の利用者 / 開発者向けドキュメント |
| `SystemVerilogLanguageServer/README.md` | サーバ (LSP 契約) |
| `SystemVerilogLanguageServerWrapper/README.md` | **wrapper からの機能追加機構**(設定ファイル・メニュー行・スニペット・フォーム・解析 API・プロジェクト設定フック)と、Core / Server の使い方の方針 |
| `SystemVerilogCore/README.md` | データ層の契約 |

> **Wrapper 側からの機能追加機構は `SystemVerilogLanguageServerWrapper/README.md` に書く**（`.agents/rules.md` §5）。
> `memory/` はこのリポジトリの作業者向け（設計判断と経緯）、README は wrapper を
> 設定・拡張する人向け。使い方の手順・YAML の例・コード例は README に置き、
> `memory/` は要約 + 参照にとどめる。

## License

MIT License
