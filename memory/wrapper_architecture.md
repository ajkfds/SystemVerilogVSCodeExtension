# Wrapper のアーキテクチャ

対象: `SystemVerilogLanguageServerWrapper` — 拡張が実際に起動するバイナリ。

## なぜ wrapper があるか

`SystemVerilogLanguageServer` は自己完結の実行ファイルで、CLI・メッセージループ・
チューニング可能な値が `Program.cs` に閉じていた。何かを変える唯一の方法はサーバ自体を
編集することだった。wrapper はサーバの前に立ち、次の 4 つを行う:

1. `wrapper.settings.yaml` を読む
2. 見つけたサーバ設定を適用する
3. ユーザが定義したメニュー / ツール行を登録する
4. サーバ自身の LSP ループを**このプロセスで**実行する

stdin/stdout のプロトコルは変わらないので、拡張のトランスポート・webview・ツリープロバイダは
wrapper の存在を知らない。

## なぜプロキシではなく同一プロセスか

プロキシは JSON を転送して応答を書き換える。これは重要な 2 点で破綻する:

- **可否判定 (Availability)**: メニュー行の有効/無効は**パース済みノード**から決まる
  (このファイルに parse 結果があるか、インスタンスパスがあるか)。プロキシは wire JSON しか
  見えないので推測するしかない。
- **`package.json` 生成**: VS Code は `contributes` を読み込み時に一度だけ読み、実行時に
  行を足す API が無い。C# の行がネイティブメニューに届くのは、ファイルに書かれた場合だけ。
  その書き込みは繊細なテキスト splice (`HierarchyMenuManifest.WriteToPackageJson`) で、
  プロキシで複製すると**wrapper の行が黙ってメニューから消える**。

## 境界 (ここが設計の要)

wrapper は**パース結果・ツリー・バッファを一切持たない**。プロジェクトのデータは
`SystemVerilogCore` のもので、wrapper はサーバが渡したものを読むだけ。
行を登録し、その行についての質問に答える。これが
「wrapper が機能を足す」が「2 人目のデータ所有者になる」に変わるのを防いでいる。

具体的には:

- 行のラベル / アイコン / 順序 = データ (`wrapper.settings.yaml` が運べる)
- 行を実行すると何が起きるか = コード (`WrapperMenuContribution`)
- サーバは wrapper の行について**ホストに問い合わせる**
  (`LspServerOptions.MenuContribution` → `IMenuContribution`)
- 両メソッドは「自分の行でなければ null」を返し、サーバは自分のロジックに落ちる。
  つまりホストは**振る舞いを足すことしかできない**。既存行の動作は変えられない。

### フォームも同じ形で足せる (確定)

- `LspServerOptions.FormFactory`(`Func<UiFormRequest, IUiController?>`)。
  **組み込みのフォーム名を先に照合**し、どれでもない名前だけが wrapper に来る。
  `IMenuContribution` と**同じ「足すだけ」の規則**。
- 返すのは **`IUiController`(ツリーではない)**。サーバが**既存のセッション管理・
  イベント配送・終了処理にそのまま登録**するので、`rtl/ui/*` のプロトコルは無変更。
- 境界は保たれる: フォームが持つのは**自分の画面状態だけ**。file / parse 結果 /
  ノード情報は `UiFormRequest`(公開型のみ)で**サーバが解決して渡す**。
  `File` は **null 可** = **フォルダ対象**(設定画面)を開ける。
- 入力部品は `UiInput` / `UiInputItem` の 1 種類。`multiLine` は
  **箱の高さの違いだけ**なので型を分けない。`readOnly` は
  **選択・コピーできる**(= `enabled: false` とは別物)。
- 詳しい使い方は `SystemVerilogLanguageServerWrapper/README.md` の
  「Adding a form from C#」。

## 設定ファイル

探索順 (最初に見つかったものが勝つ):

1. `--settings <path>`
2. 環境変数 `SVLSP_WRAPPER_SETTINGS`
3. wrapper 実行ファイルの隣
4. ユーザ設定ディレクトリ
   - Windows: `%APPDATA%\RtlEditor2\wrapper.settings.yaml`
   - それ以外: `$XDG_CONFIG_HOME/RtlEditor2/…` または `~/.config/RtlEditor2/…`

ユーザディレクトリが候補にあるのは、`<extension>/server/` が publish 出力で、
`update-server` が再ビルドのたびに空にするため (そこに置いた設定は消える)。

**無い / 読めない / 壊れている設定ファイルは、サーバ既定値をそのまま残し、stderr に 1 行だけ出す。
設定ミスでサーバが止まることはない。**

```yaml
server:
  # initialize 時に先行パースするファイル数 (既定 200)。
  # 増やすと最初の RTL Hierarchy が揃うが起動が遅くなる。
  maxEagerParseFiles: 400
  # initialize 結果の serverInfo に出す名前。
  name: SystemVerilogLanguageServer (RtlEditor2)

menu:
  entries:
    - id: myShowFiles           # 安定 ID。クライアントがこれを送り返して行を実行する
      label: "Show Compile Files"
      detail: "list the files the simulator would compile"
      parent: simulation        # トップレベル行なら省略
      targets: [file, instance] # project|folder|file|instance|header|package
      hosts: both               # desktop|vscode|both
      action: showText          # 下記 "Actions" 参照
      group: 30                 # 並び順。小さいほど前
      icon: "$(list-unordered)" # codicon、または拡張の icons/ 配下の名前

tools:
  entries:
    - id: myTool
      label: "My Tool"
      detail: "does something at the caret"
      hosts: vscode
      command: systemverilogLsp.snippet.autoFormat
```

コメント付きの雛形を出す:

```
SystemVerilogLanguageServerWrapper --write-sample-settings
```

### Actions

`action` は**サーバが既に実装している**ものだけを書ける。両ホストが実行方法を知っている
操作に限定されるので、設定ファイルが「クライアントにできないこと」を要求することはない:

`showText` · `copyPath` · `copyInstancePath` · `revealInOS` · `showProperty` ·
`createFolder` · `createFile` · `createSourceFile` · `deleteNode`

**新しい振る舞い**が必要な行は C# で足す (`WrapperMenuContribution`)。設定ファイルではない。

### `id` の命名

`id` は VS Code のコマンド `systemverilogLsp.hierarchy.<id>` になる。公開後は変更できない。

### ネイティブメニュー vs `Show Menu…`

設定行は RTL Hierarchy の `Show Menu…` QuickPick には**即座に**出る。
**ネイティブの右クリックメニュー**は `package.json` の書き換えが別途必要
(VS Code は `contributes` を静的に宣言するため):

```bash
cd RtlEditorVscodeExtension
npm run generate-menu     # または npm run check-menu
```

この生成器は**この wrapper を実行する**。素の server を実行すると行が抜け落ちる。

## コマンドライン

サーバが受け付けるコマンドはすべて同じ実装へ転送されるので、wrapper は drop-in  replacement:

| コマンド | 用途 |
|---|---|
| *(なし)* | stdin/stdout で LSP を提供 |
| `--port <n>` | ループバックで TCP 提供 (デバッグ用) |
| `--selftest` | 合成セッションを流して応答を出力 |
| `--write-hierarchy-menu-manifest <package.json>` | メニュー部分とバッジアイコンを書き換える |
| `--check-hierarchy-menu-manifest <package.json>` | 検証する (古ければ exit 1) |
| `--hierarchy-menu-manifest` | マニフェストを JSON で出力 (診断用) |
| `--settings <path>` | **wrapper 専用**: 使用する設定ファイル |
| `--wrapper-tool-commands` | **wrapper 専用**: 追加したツール id → コマンドを JSON で出力 |
| `--write-sample-settings [path]` | **wrapper 専用**: 雛形を書き出す / 出力する |

## デバッグ (Visual Studio)

`Properties/launchSettings.json` に 2 プロファイルがある:

| プロファイル | 用途 |
|---|---|
| **Wrapper (debug with the VS Code extension)** | `--port 9250` で待ち受け、VS Code 側は接続のみの構成で繋ぐ |
| **Wrapper (stdio)** | 最初の LSP リクエストより前に走るコード (引数解析・設定読み込み) にブレークポイントを置きたいとき |

ブレークポイントは **両アセンブリ**で効く (wrapper がサーバを参照し、同一プロセスで回すため)。

> リクエストハンドラには Edit-and-continue が効かない。ホットなメッセージループの中で動き、
> プロセスがポートを掴んでいるため。停止 → 再ビルド → `F5` (拡張は `Reload Window` で再接続)。

> **compound と併用しない**。2 つ目のサーバが立ち、`127.0.0.1:9250` を取り合う。
> 負けた方は `could not listen on 127.0.0.1:9250` を出して終了する。
