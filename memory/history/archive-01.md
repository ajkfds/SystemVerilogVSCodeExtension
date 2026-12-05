# archive-01: SystemVerilog 名前空間を workspace (project) ごとに分離

## 何をしたか

`workspace` (= VS Code の workspace folder) ごとに名前空間を完全に分離した。

- `SystemVerilogLanguageServer/Server/InMemorySystemVerilogCore.cs`
  - `GetOrCreateProjectForRoot(rootPath)` を追加。**workspace root をキー**に
    `InMemoryProject` を生成/再利用する (folder 名キーをやめた)。
  - `RemoveProjectRoot(rootPath)` を追加 (workspace folder を閉じたら project ごと消す)。
  - `TrimRootPath()` を追加 (末尾セパレータの差を吸収する正規化)。
  - `InMemoryProject.OwnsRoot()` / `ProjectKey` を追加。
  - `FindProjectByName()` は **Id → Name** の順で引くようにした。
  - `FindProjectForPath()` は root 自身も所有とみなすようにした
    (`StartsWith(root + sep)` だけだとフォルダノードの URI が解決できなかった)。
  - `IVerilogNameSpaceFile.ProjectName` が **root path (Id)** ではなく
    **folder 名 (ProjectKey)** を返すよう修正。
  - `IVerilogProject.ResolveProject()` は自分自身を返さない (null を返す) ようにした。
  - `GetOrCreateProject("default")` のショートカットは **root を持たない project**
    にしか解決しないようにした (workspace project に外部ファイルを吸わせない)。
- `SystemVerilogLanguageServer/ExpandToken.cs`
  - `Payload.ProjectId` (wire `j`) を追加し、`ForFolder(folderPath, projectId)` に拡張。
- `SystemVerilogLanguageServer/Server/LspHandler.cs`
  - `LoadWorkspaceFiles` / `HandleDidChangeWorkspaceFolders` を「1 folder = 1 project」に。
    `added` は自分の project を作って scan、`removed` は `RemoveProjectRoot`。
  - `ScanWorkspaceFiles` は `project.WorkspaceRoots` だけを走査 (全 root 走査をやめた)。
  - `PruneDeletedWorkspaceFiles` / `IsUnderWorkspaceRoot` →
    `IsUnderProjectRoot(project, path)` に置換 (project 境界で判定)。
  - `RescanAllWorkspaceProjects()` を追加し、rescan を project ごとに実行。
  - `ResolveProjectForHierarchy(token)` を追加。folder / file / instance token から
    所属 project を決める。`HandleHierarchy` の `GetOrCreateProject("default")` を廃止。
  - folder ノードの `expandToken` に `project.Id` を載せた (root / 子フォルダ両方)。
  - `TryLoadFileFromDisk` は **ファイルの所有者 project** に登録するようにした。
  - `GetOrCreateProjectForUri` は workspace 外のファイルを **rootless project** に落とす。
  - 未使用になった `ProjectNameForRoot` を削除。
- `SystemVerilogLanguageServer/Server/LspHandler.Unimplemented.cs`
  - `workspace/symbol` / `didChangeWatchedFiles` を全 project 横断に変更。
- ドキュメント: `SystemVerilogCore/README.md` に「Name spaces are per project」、
  `SystemVerilogLanguageServer/README.md` に「One project per workspace folder」を追加。

## なぜ

以前は 1 つの `"default"` project に全 workspace folder のファイルを登録していたため、
`DefinitionNameSpace` が全 workspace 混在になっていた。結果:

- 同名 module を複数 workspace で定義すると **衝突**する (後勝ち)。
- 別 workspace の module が `// @project` 無しで解決できてしまう。

要件は「workspace ごとに別 project 扱い / 同名 module を許す / 別 workspace 参照は
`@project` 必須」なので、project = 名前空間の境界にした。

## 設計上の判断

- **キーは root path**。folder 名キーだと `a/rtl` と `b/rtl` が同じ project に
  なってしまい、まさに防ぎたい leak が起きる。
- **`ProjectName` は folder 名**。`// @project` に書けるのは名前だけであり、
  `VerilogRelatedFileReference` / `SimulationSetup` はこの値で project を引き直す。
  root path を返していたら cross-project 参照が一切解決しなくなる。
- **workspace 外のファイルは rootless project**。以前は「最初の root の project」に
  入れていたが、それは外部ファイルの module をその workspace から見えるようにしてしまう。
- **`GetOrCreateProject("default")` の互換ショートカットは rootless 限定**。
  既存呼び出し (テスト・selftest) を壊さず、かつ workspace project を返さないため。

## 実測

- `dotnet build SystemVerilogLanguageServer/SystemVerilogLanguageServer.csproj -clp:ErrorsOnly`
  → 0 errors (警告 423、既存分)。
- `dotnet build SystemVerilogVSCodeExtension.sln -clp:ErrorsOnly` → 0 errors。

## 試して撤回した案

- `GetOrCreateProjectForRoot` で「root を持たない project を最初の root が adopt する」
  案: initialize 前に開いた文書を救えるが、workspace 外の文書まで workspace の
  名前空間に入ってしまうため撤回。
- `ProjectNameForRoot()` を project 生成キーとして使い続ける案: 同名 folder で
  名前空間が融合するため撤回 (表示用の helper としては残したが、最終的に未使用で削除)。

## コミット

- このエントリと同じコミット (サブモジュール 2 つ + スーパープロジェクト)。
