# VS Code 拡張のアーキテクチャ

対象: `RtlEditorVscodeExtension` (plain JavaScript) と、それが話す
`SystemVerilogLanguageServer` / `SystemVerilogLanguageServerWrapper`。

## 1. 実行時の形

```
VS Code
  │  (extension host = Node)
  ▼
extension.js  ── LSP over stdio ──▶  SystemVerilogLanguageServerWrapper
  │                                        │  (同一プロセス)
  │                                        └─▶ SystemVerilogLanguageServer の LSP ループ
  │                                                    │
  │                                                    ▼
  │                                            SystemVerilogCore
  │                                          (データ + 規則 + パーサ)
  └─ hierarchy.js / messageView.js / uiView.js / uiRenderer.js  (表示のみ)
```

拡張は **SystemVerilogCore に直接触らない**。触るのは `rtl/*` リクエスト越しだけ。
これは「2 つのホストが同じ契約に接続する」の VS Code 側の実装であり、
デスクトップエディタ側 (`pluginVerilog`) は別リポジトリで同じ契約に接続する。

## 2. ファイル分割と責務

| ファイル | 責務 |
|---|---|
| `extension.js` | activate / トランスポート / LSP クライアント / semantic token / スニペット / ツールメニュー / auto-connect / ログとクラッシュログ |
| `hierarchy.js` | RTL Hierarchy の `TreeDataProvider`、ノードメニュー、`ClientOperation` の実行 |
| `messageView.js` | Messages ペイン (`rtl/ui/open` の `kind: "messages"` を描画) |
| `uiView.js` | サーバ記述フォームの webview ホスト (open / event / close) |
| `uiRenderer.js` | `UiNode` ツリーを DOM にするレンダラ (語彙は stack / text / button / divider のみ) |

`UiText` には `noWrap` という**独立したフラグ**がある (1 行で表示し、
はみ出しはホストが横スクロールで処理する)。`Kind` は 1 択
(normal / muted / monospace / error / warning …) なので、`Kind` に
`noWrap` を足すと**重要度の色が消える**。軸が違うものはプロパティを分ける。
Messages ペインは `body { overflow-x: auto }` を 1 つだけ持ち、行は
`white-space: pre` で折り返さない (`#root` にスクロールを置くと
最終行の下にバーが出て届かない)。

**壊れたら切り離す**: `hierarchy.js` / `messageView.js` / `uiView.js` は
`extension.js` の冒頭で `try { require(...) } catch` している。
これは 1 つのペインの構文エラーで拡張全体が「failed to activate」になり、
ホバーも補完もツリーも全部止まるのを避けるため。失敗理由はクラッシュログに残る。

## 3. トランスポート

| モード | いつ | 動き |
|---|---|---|
| stdio (既定) | 通常の利用 / パッケージ済み `.vsix` | 拡張がバンドル済み wrapper を spawn する |
| TCP | デバッグ時のみ | `SVLSP_SERVER_PORT` が設定されていると、拡張は spawn せず**接続**する |

- TCP モードは C# 側をデバッガで起動しておくためのもの (`.vscode/launch.json` の compound)。
- 接続は **20 秒**リトライし、失敗すると stdio の spawn にフォールバックする。
  フォールバックすると C# ブレークポイントは効かない (publish 済みバイナリが動くため)。
  上限は `SVLSP_SERVER_CONNECT_TIMEOUT_MS` で変更できる。
- サーバ探索順: `process.platform` に合うフォルダ (`server/` か `server-linux-x64/`) → もう一方
  → 開発レイアウトの `publish/` → `systemverilogLsp.serverPath` の設定値。
- 非 Windows では spawn 前に `chmod +x` する。Windows からのクロス publish は
  POSIX の実行ビットを付けられず、zip / `.vsix` も保存しないため。

## 4. RTL Hierarchy のデータの流れ

```
TreeItem を展開
   │
   ▼
rtl/hierarchy { expandToken }        ← トップは token 無し
   │
   ▼  サーバが 1 階層だけ返す (子ノードには次の expandToken が付く)
   ▼
TreeItem を作る (label / iconPath / contextValue / collapsibleState)
```

- **遅延取得**: 展開したノードごとに 1 リクエスト。大きなプロジェクトでも
  トップレベルは即答する。
- **クライアントはパスも index も組み立てない**。`expandToken` はサーバが発行した
  opaque な値をそのまま返すだけ。これが「クライアントに知識を置かない」の実装。
- **クリックで再パース**: ノードを開くと `rtl/reparse` を投げる
  (インスタンスノードは `instancePathSegments` を付けるので parameter override が効く)。
- **自動更新**: サーバが `rtl/hierarchyInvalidated` を push する。データ層の
  `PresentationChanged` が起点なので、バックグラウンドのパースが終わればツリーが自然に更新される。
  クライアント側に「N 秒後に再試行」のようなタイマは無い (以前あったが削除された)。

## 5. メニュー (なぜ生成が必要か)

VS Code は `contributes.commands` / `contributes.submenus` / `contributes.menus` を
**拡張ロード時に一度だけ**読み、**実行時にメニュー行を足す API を持たない**
(`registerCommand` は実装を渡すだけ)。

したがって C# で定義した行は、`package.json` に**あらかじめ書かれている**場合しか出ない。
`SystemVerilogCore.Menus.HierarchyMenuCatalog` が唯一の定義で、
`HierarchyMenuManifest` が `package.json` へ直接差し込む:

```bash
cd RtlEditorVscodeExtension
npm run generate-menu     # package.json + バッジアイコンを書き換える
npm run check-menu        # 古ければ exit 1
```

生成器は **wrapper** を実行する。wrapper は `wrapper.settings.yaml` を知っているので、
設定ファイルが足した行も `package.json` に入る (素の server では入らない)。

**入れ子に注意**: サブメニューを開く行は `view/item/context` に属するが、
その**子**は `contributes.menus["<submenu id>"]` に属する。子を `view/item/context` に
書くと、ツリーの文脈メニューに普通の行として並ぶ (「Add がフラットになる」症状)。

## 6. サーバ記述 UI (`rtl/ui/*`)

webview は別プロセスなので C# オブジェクトを渡せない。代わりにサーバが **UI ツリー**を返す。

| 要素 | 意味 |
|---|---|
| `UiStack` | 唯一のレイアウト原始 (フォームは stack の stack) |
| `UiText` | テキスト。**マークアップではない** (ホストがエスケープする) |
| `UiButton` | 押しボタン。`enabled` で無効化 |
| `UiDivider` | 区切り線 |

- `style` / `state` は**セマンティック** (`Primary` / `Danger` / `Muted` / `Accepted` / `Rejected` ...)。
  生の CSS を送るとテーマ追従が壊れ、データ層にマークアップが漏れる。
- 操作は `UiEvent` (node id + kind) として戻り、サーバが**新しいツリー**を返す。
  「どの行が kept か」「accept とは何か」の判断はサーバ側にだけある。
- 語彙を増やすと**全ホストで実装が必要**になる。4 種類で表せないものは
  サーバ記述フォームにしない。

### 行フォームの一般化 (`UiSelectionFormController`)

`AutoConnectFormController` が**唯一の** `IUiController` だった頃は、対話モデル
(accept / reject / keep、矢印キー、選択、state glyph) がその中に書かれていた。
2 つ目の「行ごとに値を選ぶ」tool を作るには、そのモデルを丸ごと写すしかなかった。

現在はモデルが **`SystemVerilogCore.Ui.UiSelectionFormController`** の 1 実装で、
フォームは **`UiSelectionForm`** (Title / Subtitle / Rows / `Apply` コールバック) として
**記述するだけ**になる。

| 型 | 役割 |
|---|---|
| `UiSelectionForm` | フォームの記述 (行・文言・apply コールバック) |
| `UiSelectionRow` | 1 行 (Key / Label / Direction / Group / CurrentValue / Candidates / KeepsExistingValue) |
| `UiSelectionFormController` | 対話モデル。`Key` を dictionary キーにした選択結果を `Apply` へ渡す |

- `AutoConnectFormController` は `UiSelectionForm` を組み立てる**薄い層**になった。
- 別 snippet の行フォームは `SnippetFormBuilder.Describe(...)` に足す。
  クライアントは `rtl/ui/open` に `kind: "snippetForm"` + `snippet: <id>` を渡すだけで、
  webview のコードは増えない。
- 実装済み: `portConnectionCreate`
  (拡張コマンド `systemverilogLsp.snippet.portConnectionsForm`)。

## 6b. ツリーのラベル色 (クロスプロジェクト)

`TreeItem` には**ラベルの色を設定する API が無い**。色を付けられるのは
`FileDecoration.color` だけで、decoration には `resourceUri` が要る。したがって:

1. サーバは **`labelStyle`** に**意味名** (`crossProject`) を入れて返す (色は送らない)、
2. `getTreeItem` は style を持つノードに**合成 URI**
   (`systemverilogLsp-label:` + 色 id + `?<node key>`) を `resourceUri` として付ける、
3. `FileDecorationProvider` がその scheme だけに答える。

**URI はノードごとに一意でなければならない**。`resourceUri` は TreeItem の identity に
使われるので、共有すると全クロスプロジェクトノードが 1 行に潰れる。

色 id は `LABEL_STYLES` の 1 箇所で写す (`crossProject` → `errorForeground`)。
`HierarchyNode.IconColor` / `Badge` は**アイコン**の装飾であり、ラベル色とは別物。

## 7. 生成物 (手で編集しない)

| 生成物 | 生成元 | コマンド |
|---|---|---|
| `package.json` のメニュー部分 | `HierarchyMenuCatalog` | `npm run generate-menu` |
| `icons/<icon>-<badge>.svg` | `BadgeIconGenerator` | `npm run generate-icons` |

**ホバー用の生成物は無い。** ホバーのラベルは **inline HTML**
(`<span style="color:#RRGGBB;">` の連なり) で、色は parser が記録した
palette index をそのまま使う。VS Code の markdown サニタイザは `color` /
`background-color` (6 桁 hex) だけを残し、他のプロパティが 1 つでも混ざると
`style` 属性ごと落とすので、C# 側は `color` のみを書く
(microsoft/vscode#121497)。`supportHtml` はクライアントが markup を見て設定し、
`isTrusted` は付けない。

`npm run vsix` は生成 → サーバのバンドル → `--selftest` → パッケージ、の順に実行する。
途中で止まるので、古い生成物を積んだ `.vsix` は作られない。

## 8. 守るべきこと

- **拡張側に判断を足さない。** ラベル・並び順・可否・"accept" の意味はサーバが決める。
  拡張は「描く」と「入力を返す」だけ。
- **サーバにファイルを書かせない。** サーバは `ClientOperation` を返し、実行は拡張が
  `vscode.workspace.fs` で行う (remote / virtual FS を壊さない)。
- **サーバにマークアップを送らせない。** `UiNode` はセマンティックなスタイルだけを持つ。
- **生成物を手で直さない。** 直しても次の生成で消える。
