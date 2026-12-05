# VS Code 拡張のデバッグ

症状別の一次情報。まずここを見る。

## 1. ログの出力先

| 種類 | 場所 |
|---|---|
| 通常ログ (OutputChannel) | 出力パネル → **SystemVerilog LSP** |
| 通常ログ (ファイル) | `<context.logUri>/svlsp-extension.log` (取得できなければ OS の temp) |
| クラッシュログ | 通常ログと同じフォルダの `svlsp-extension-crash.log` |
| サーバの stderr | 拡張のログに混ざる (wrapper のログは 1 行ずつ) |
| 言語サーバ側のログ | wrapper の stderr 経由。VS Code のデバッグ構成では Debug Console |

`SystemVerilog LSP: Show Log` / `Copy Log File Path` で開ける。

**OutputChannel は信用しきらない**: 拡張ホストが終了処理に入ると `appendLine()` が
"Channel has been closed" で例外を投げる。`logLine()` はそれを握りつぶす
(握りつぶさないと、ChildProcess のハンドラで uncaughtException → SIGABRT / exit 134 になる)。
本当に見たいのは**ファイルの方**。

## 2. exit code 134 (SIGABRT) で拡張ホストが落ちる

`Loading development extension` の直後に落ち、`exthost` フォルダもクラッシュログも
作られない場合は、ほぼ**バンドル済みサーバのフォルダが大きすぎる**。

- 実測: 322 ファイル / **734.9 MB** で発生。健全な framework-dependent のフォルダは
  約 147 ファイル / **~100 MB**。
- 原因は累積 publish。`dotnet publish -o` は**削除しない**ので、古い `.pdb`、
  `.playwright/`、全プラットフォームの native ランタイムが残り続ける。
- `-p:CopyOutputSymbolsToPublishDirectory=false` **だけでは防げない**。
  空フォルダに publish しても 314 ファイル / 733.9 MB になった (6 個の `.pdb` と
  `.playwright` 全体)。
- `AfterTargets="Publish"` の MSBuild ターゲットで prune しようとしたが効かなかった
  (`-o <relative dir>` だと item glob がプロジェクトディレクトリ基準で解決される)。
  だからスクリプトで行う。

**対処**: `update-server.bat` / `update-server.sh` を使う (空にする → publish → prune)。
Linux 側 (`server-linux-x64/`) は **self-contained なので 322 ファイルが正常** (~139 MB)。
ファイル数ではなく**サイズ**で判断する。

## 3. 拡張が activate しない / ペインだけ死ぬ

- `hierarchy.js` / `messageView.js` / `uiView.js` は `extension.js` 冒頭で
  `try { require } catch` している。1 つのモジュールの構文エラー / export ミスで
  拡張全体が「failed to activate」になり、ホバーも補完もツリーも止まるのを避けるため。
  **失敗理由はクラッシュログに出る**ので、まずそこを見る。
- `activate()` から投げた例外は VS Code が 1 行の通知にして拡張を無効化する。
  その時点で `initLog()` が走っていない可能性があり、OutputChannel はホストと一緒に死ぬ。
  だからクラッシュログは**素のファイル**に書く。

## 4. RTL Hierarchy が空のまま

- フォルダを開かずにファイルだけ開いた場合、サーバは開いたファイルからプロジェクトルートを
  推測する (最も近い `.git` / `*.sln` / `*.code-workspace` / ...)。
  推測できたら `rtl/hierarchyInvalidated` を push するので、押さなくても埋まる。
- それでも空なら、`rtl/hierarchy` のリクエストと応答をログで確認する。
  ツリーは**遅延取得**なので、トップレベルが返らないと何も出ない。
- `obj` / `bin` / `publish` / `node_modules` / `.git` / `.svn` / `.hg` は走査対象外。
  プロジェクトがそこにしか無い場合は空に見える。

## 5. メニュー行が増えない / ラベルが古い

VS Code は `contributes` を**読み込み時に一度だけ**読む。C# のカタログを変えても
`package.json` を書き換えなければ何も起きず、**どのログにも出ない**。

```bash
cd RtlEditorVscodeExtension
npm run check-menu      # 古ければ exit 1
npm run generate-menu   # 書き換える
```

`wrapper.settings.yaml` で足した行は `Show Menu…` には即座に出るが、ネイティブの
右クリックメニューには `generate-menu` が必要。生成器は **wrapper** を実行する
(素の server だと設定行が抜ける)。

「Add の項目がフラットに並ぶ」症状は、サブメニューの**子**を `view/item/context` に
書いたときに出る。子は `contributes.menus["<submenu id>"]` に置く。

## 6. C# のブレークポイントが効かない

- **Run Extension** はバンドル済み (publish 済み) の wrapper を spawn する。
  Debug ビルドではないので C# ブレークポイントは**原理的に効かない**。
  compound の **Extension + Language Server** か、接続専用の構成を使う。
- 接続専用の構成は**サーバを起動しない**。単体で走らせると 20 秒待って
  `debug transport unavailable, falling back to spawning the server` を出し、
  `server/` の publish 済みバイナリを起動する。これが「JS は止まるが C# は止まらない」の典型。
- compound の `stopAll` は **`false` のまま**にする。`true` だと C# 側の失敗
  (ポート使用中など) が拡張ホストも殺し、exit code 134 で何も残らない。
- C# 構成に `preLaunchTask` を付けない。ビルド失敗 (DLL ロック) が compound 全体を
  中断させ、同じく exit 134 になる。`build-server` (`Ctrl+Shift+B`) を先に単独で実行する。
- `outFiles` に `**/*.js` を書かない。`server/` の巨大バンドルまで一致して
  ソースマップ解決に膨大な時間がかかり、セッションが落ちる。

## 7. Linux で起動しない

- `server-linux-x64/` が同梱されているか確認する。`extension.js` は
  `process.platform` に合うフォルダを優先し、無ければもう一方にフォールバックする。
- **実行ビット**: RID 指定の publish は native ランチャを出すが、`+x` は Windows からの
  クロス publish では付かず、zip / `.vsix` も保存しない。`extension.js` が spawn 前に
  `chmod +x` するので、Windows からコピーしたバンドルでもそのまま動く。
- `update-server.sh` を cmd / PowerShell から呼んでも意味がない (`.sh` は
  `git-bash.exe --no-cd` に関連付けられており、exit code はランチャのものになる)。
  `update-server-linux.cmd` か Git Bash から実行する。
- PATH 上の `bash.exe` が WSL のものだと `dotnet` が 8.0.100 で net10.0 をビルドできない。

## 8. まず疑う順番

1. **ファイルのログ** (`svlsp-extension.log` / `svlsp-extension-crash.log`) を見る
2. バンドル済みサーバの**サイズ**を測る (100 MB / 139 MB を大きく超えていないか)
3. `npm run check-menu` で `package.json` の鮮度を確認する
4. サーバ単体で `--selftest` を流す (バイナリが応答するか)
5. それでも駄目なら compound で C# 側のログを見る
