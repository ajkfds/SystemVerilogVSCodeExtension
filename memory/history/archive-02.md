# hover を inline HTML 一本にするまで (完了)

`state.md` から退避した詳細。結論だけ state.md に残している。

## 何をしたか

- hover のラベル描画を **fence（TextMate grammar）から inline HTML 一本**にした。
- 削除したもの:
  - `SystemVerilogCore/Documents/HoverGrammar.cs`
  - `SystemVerilogCore/Documents/VerilogLabelRuns.cs`（`ToFencedCodeBlock`）
  - `SystemVerilogLanguageServer.Tests/HoverGrammarTests.cs`
  - `RtlEditorVscodeExtension/syntaxes/systemverilog.tmLanguage.json`
  - `RtlEditorVscodeExtension/scripts/generate-hover-grammar.js`
  - `LspServerOptions.HoverHtml` / `ReadHoverHtmlCapability` /
    `capabilities.experimental.rtlHoverHtml`
  - `LspManifestTools.RunHoverGrammar` と両 `Program.cs` の CLI 分岐
  - `HintContentReader.ToLabelMarkdown` / `ToMarkdown(..., bool html)`
  - `ElementLabelReader.BuildLabelMarkdown` / `BuildSignatureMarkdown` /
    `LabelLanguage` / `GetPalette`
  - `package.json` の `systemverilogLsp.hoverHtml` 設定・`contributes.grammars`
    の `systemverilog-hover` エントリ・`contributes.languages` の同 id・
    `generate-hover-grammar` / `check-hover-grammar` スクリプト
  - `update-server.bat` / `update-server.sh` の `:verify_hover_grammar`
  - `make-vsix.js` の grammar 再生成ステップ

## なぜ fence をやめたか

- fence は「テキストから色を再導出する」形式なので、**テキストで判別できない色**を
  表現できない。唯一の穴が **port 名**で、`AAA` が net / register / variable の
  どれかは**パーサが解決した結果**でしか決まらない（テキストは同じ）。
- そのため grammar に「宣言の形にマッチして末尾の識別子を capture する」rule
  (`#port-label`) を足していたが、`output logic` のように **run が無い**
  （= パーサが Normal と判断した）ケースは再現できず、rule の順序にも依存した
  （`reg` 版を先に置かないと全 reg port が Net 色になった）。
- inline HTML は **パーサが記録した palette index をそのまま** `style` に埋めるので、
  すべての run が正確になる。grammar も生成物も要らない。

## 色が出る条件（実機で確定）

1. **`style` には `color` / `background-color`（6 桁 hex）だけを書く。**
   `font-family` / `white-space` などを混ぜると **`style` 属性ごと捨てられる**。
   これが「色が出ない」の真因だった（`white-space:pre` を wrapper に付けていた）。
   根拠: microsoft/vscode#121497。
2. **`supportHtml` はプロパティ**。コンストラクタの第 2 引数は
   `supportThemeIcons`（codicon 用）で**別物**。`new MarkdownString(body, true)`
   では `supportHtml` は false のまま。
3. **`isTrusted` は不要**（実測・最終）。markup が正しければ `supportHtml = true`
   だけで色が出る。trust を外せるので露出は増えない。

追加の決まりごと:

- **ラッパー要素を付けない**。色付き span だけを並べる。`div` で包むと色が出なかった
  （実測）。`RootTag` / `RootStyle` は削除。
- **`style` の値はセミコロンで終える**（`color:#569CD6;`）。issue の動作例がこの形で、
  セミコロン無しでは色が出なかった（実測）。
- **CR を残さない**。`Net.AppendLabel` が末尾に CRLF を付けるため、HTML の直後に
  生の CR が入る。**markdown 中の生 CR でブロックがリテラル扱いになり、span の色が
  消える**（実測）。生成後に `\r\n` → `\n`、`\r` → `\n` へ正規化し末尾の改行を落とす。
  テスト: `Hover_HtmlForm_HasNoCarriageReturns`。
- **検出は markup で行う**: `isHtmlHover` は `<span style="color:` を探す。
- **全 run を `WebUtility.HtmlEncode` する**。ラベルにはファイル内容
  （信号名・コメント）が入るため必須（`Hover_HtmlForm_EncodesFileContent` で固定）。

## 試して撤回した案

- **「`isTrusted` なら sanitizer が緩むので inline `style` で色が出せる」** →
  実機で色が出ず、以前 fence で出ていた色まで失う退行になった。
  `isTrusted` は sanitizer の許可リストを変えない。一度は既定を fence に戻した。
  その後、真因が**`style` に未対応プロパティを混ぜていたこと**だと分かって復活した。
- **`div` wrapper + `white-space:pre`** → `style` ごと落ちて平文になった。
- **grammar の capture を 2 本に分けて Register を再現** → `output logic` の穴が
  残るため、HTML 一本にした時点で不要になった。

## 実測メモ

- fence 時代の port 名の色（C# のラベル本文から判別できるもの）:

  | port | ラベル本文 | port 名の run 色 |
  |---|---|---|
  | `input logic [7:0] AAA` | `input [7:0] AAA` | Net |
  | `input reg [7:0] BBB` | `input [7:0] BBB` | **Net**（`reg` が本文に出ない） |
  | `output reg [3:0] CCC` | `output reg [3:0] CCC` | **Register** |
  | `output logic [3:0] DDD` | `output [3:0] DDD` | （run 無し＝Normal） |
  | `inout wire [1:0] EEE` | `inout [1:0] EEE` | Net |

- テストは 457 件合格（`dotnet test`）。hover の 4 件は fence 前提のアサーションを
  `<span style="color:` に置き換えた。span は run ごとに切れるので、`[7:0]` のような
  語を比べる時は `PlainText(...)`（タグ除去）を通す。

## デバッグの勘所（残す価値あり）

- client に `HOVER_IMPL_VERSION` を入れて `provideHover <ver> @ line:col` をログに出す。
  出ない / 古い版なら**そのコードが動いていない**。
- `hover markdown: supportHtml=... isTrusted=... html=...` を出す。
  `supportHtml=false` なら設定方法の誤り。
- **`server binary:` の行は「起動した」意味ではない**。ツールコマンド問い合わせ用に
  計算しただけ。実際の起動は `debug server: <path> (<日時>)`、外部接続は
  `debug transport: connecting to 127.0.0.1:9250 (server is not spawned)`。
  後者なら**別プロセスが応答している**（Visual Studio が 9250 で起動した等）。
- **F5 の落とし穴**: `launch.json` の `program` が `bin/Debug` を直指ししていると
  `resolveDebugServerCommand` の変更は効かない。`obj/tmpbuild` に揃えた
  （`tasks.json` の `build-server` も同じ出力先）。

## 関連コミット

- `e0c854c` Remove the fenced hover form and its grammar
- `84b9a6a` Make the hover inline HTML only and drop the hoverHtml switch
- `2cabc11` Drop the hover grammar command forwarding
- `9261fa6` remove crlf（Core: `Port.cs` の改行を LF へ）
