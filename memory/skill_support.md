# Cadence SKILL 対応 (検討 → Lexer/Parser 実装)

最終更新: **Lexer と Parser を実装済み。補完 (completion) はまだ入れていない。**

## 何を作るのか (目的)

Virtuoso の schematic を **verilogout** したネットリストを入力にして、
**analog 向け OCEAN script (`.il`) を補完つきで書く**。

具体的には `.il` の中で

```lisp
I0.        ← ここで補完を出すと、ネットリスト側 I0 のポート名が並ぶ
```

ができること。**RTL Hierarchy は不要**(明示的に「不要」と確認済み)。
対象は **スタンドアロンの `.il` ファイル**(Virtuoso 上の SKILL ではない)。

## なぜ現実的か (重要な発見)

当初「SKILL パーサをフルスクラッチで書く = 数ヶ月」と見積もったが、**誤りだった**。

やりたいことは「`I0.` と打ったとき、階層のメンバーを補完する」であり、これは
**既存コードがすでに Verilog に対して実装している**:

- `SystemVerilogCore/Verilog/CompletionContext.cs` の `AppendSubElements`
  が `IBuildingBlockInstantiation` を解決して `NamedElements` を列挙する。
  これは Verilog の `inst0.` 補完そのもの。
- SKILL の `I0.` 補完は**同じ問題**で、違うのは
  「`I0` を Verilog のインスタンス名にどう対応付けるか」だけ。

したがって **Verilog 側のパーサ・名前空間・階層解決はそのまま再利用**でき、
新規に書くのは「`.il` の字句/スコープ解析」と「SKILL 変数 → Verilog インスタンスの橋渡し」だけ。
規模は 800〜900 行程度。

## 役割分担

| 部品 | 状態 |
|---|---|
| Verilog ネットリストのパーサ・名前空間・階層解決 | **既存をそのまま使う** |
| 補完エンジン (`AppendSubElements` / `CompletionProvider`) | **既存をそのまま使う** |
| LSP プロトコル層・診断・セマンティックトークン | **既存をそのまま使う** |
| `.il` の Lexer / スコープ Parser | **新規 (実装済み、下記)** |
| SKILL 変数 → Verilog インスタンスの対応付け | **新規 (未実装)** |

```
.il ファイル (編集中)
   │
   ├─ SkillLexer / SkillParser ──→ SKILL スコープ木 (実装済み)
   │
   └─ 識別子チェーン "I0." ──┐
                             ▼
                       NetlistBridge          (未実装)
                   (SKILL 変数名 → Verilog インスタンス)
                             │
                             ▼
                   既存の Verilog パーサ (そのまま)
                             │
                             ▼
                   既存の AppendSubElements (そのまま)
                             │
                             ▼
                       LSP completion
```

## 実装済み (今回)

`SystemVerilogCore/Skill/` に新設。**UI フリー** (SystemVerilogCore の
「Avalonia / Dispatcher を参照しない」規則をそのまま守る)。

| ファイル | 内容 |
|---|---|
| `SkillToken.cs` | トークン種別とトークン。 |
| `SkillLexer.cs` | SKILL の字句解析。 |
| `SkillSyntax.cs` | スコープ木のノード (`SkillScope` / `SkillBinding` / `SkillReference` / `SkillDocument`)。 |
| `SkillParser.cs` | スコープ解析 (束縛の収集) + チェーン記録。 |
| `SkillChainReader.cs` | カーソル位置のチェーンと単語プレフィックスの読み取り。 |

テスト: `SystemVerilogLanguageServer.Tests/SkillLexerTests.cs` /
`SkillParserTests.cs` の **35 件**。全体は **422 件合格** (387 → +35)。

**設計上の要点**

- SKILL は **Lisp 系**なので字句解析は単純 (`;` 行コメント、`"..."` 文字列、
  `()`、シンボル、数値)。`/* */` は無い。
- **意味解析はしない**。補完に要るのは「その位置から見える名前」と
  「`I0.` の `I0` が何を指すか」だけなので、束縛を作る形
  (`defun` / `procedure` / `let` / `foreach` / `setq` / `=`) だけを追う。
- スコープは**字句スコープ**として積む。`let` / `foreach` / `defun` が
  新しいスコープを作り、`setq` / `=` は最も内側のスコープに束縛を足す。
- **`SkillParser.FindChainAt`** が「カーソル直前の識別子チェーン」を返す。
  `I0.` → `["I0"]`、`I0.I1.` → `["I0","I1"]`。
  素の単語 (`I0` だけ) は**空リスト**を返す (null ではない)。呼び出し側は
  「階層参照ではない」と判断して可視名の補完に切り替える。
  コメント内は **null**。
- **`SkillReference.SlotAccessFrom` / `InstanceSegments`**: `I0.I1->name` は
  `Segments = ["I0","I1","name"]`、`SlotAccessFrom = 2`、
  `InstanceSegments = ["I0","I1"]`。`->` より前だけが階層段で、
  最後はスロット。ネットリスト照合は `InstanceSegments` を使う。
- **`SkillBinding.ValueText`** は `setq` の右辺を**生ソースのまま**保持する
  (文字列トークンは復号済みなので、トークンから組み立てると `"I0"` が
  `I0` に化ける。必ず元テキストを切る)。
- **`->` と `.` は字句で分離する**。SKILL は `I0->name` と空白なしで書くので、
  シンボルに吸わせるとチェーンが切れない。ただし `.` の分離は**数値判定の後**に
  置く (`2.5` を割らないため)。
- **`SkillParser.FindVisibleNames`** が「その位置から見える名前」を返す
  (内側のスコープから外側へ、重複は内側優先)。変数名の補完に使う。
- 位置は**文字オフセット**で持つ (`IVerilogTextDocument` と同じ流儀)。
  LSP の (line, character) への変換はホストの仕事。

## 未実装 / 次の段階

1. **`NetlistBridge`** — SKILL 変数名 → Verilog ネットリストのインスタンス。
   **対応付けの規則が未確定**。候補:
   - (a) 同名 (`I0` 変数 ↔ netlist の `I0` インスタンス)
   - (b) `dbGetInstByName` などの取得式の右辺を見る
   - (c) 階層パス (`I0.I1.`) を netlist の階層に対応させる
   - (d) 何か別の規則 (命名規則 / マッピング表)
   実例 (` .il` とそれに対応する netlist) をもらってから設計する。
2. **LSP 配線** — `.il` を言語として登録する。
   - `package.json` の `languages` に `skill` / `.il` を足す。
   - `LspHandler` の拡張子ハードコードを直す
     (`{".sv",".svh",".v",".vh"}` が 3 箇所、`".sv" => "systemverilog-document"` が 1 箇所)。
   - `textDocument/completion` を `.il` のときだけ SKILL 経路へ分岐させる。
3. **セマンティックトークン** — `SkillToken` を LSP のトークン種別へ写す。
4. **ネットリストの場所** — 設定 (wrapper の `settings.yaml` か `.il` 内の注釈) で
   どの `.v` を読むかを渡す方法を決める。

## 注意 (触るときに忘れないこと)

- **補完はまだ入れていない。** Lexer/Parser は単体で完結しており、
  LSP からは呼ばれていない。配線すると初めて効く。
- `SystemVerilogCore` に置いたのは、SKILL の解析結果を**既存の Verilog
  補完と同じ形**で流すため。別アセンブリに分けると、補完の段で
  相互参照が必要になり境界が増える。
- SKILL の方言 (Virtuoso 固有の `db*` 関数など) は**解析しない**。
  関数呼び出しはただのシンボルとして扱う。組み込み関数の一覧を
  補完に出す段になったら、データとして持つ (コードに埋めない)。
