# SystemVerilogVSCodeExtension

A VS Code extension for SystemVerilog / Verilog, backed by the RtlEditor2
language tooling.

This repository is **the VS Code extension part of RtlEditor2, split out of the
desktop editor**. The Avalonia editor (`RtlEditor2.Desktop`, `CodeEditor2`,
`CodeEditor2VerilogPlugin`, `AjkAvaloniaLibs`, ...) is **not** part of this
repository. Everything here either runs inside VS Code (the plain-JS extension)
or in the language-server process that the extension spawns.

## Repository layout

```
SystemVerilogVSCodeExtension/            # main repository (commit here)
├── SystemVerilogCore/                   # submodule: UI-free data / rules / parser
├── SystemVerilogLanguageServer/         # submodule: the LSP server
├── SystemVerilogLanguageServerWrapper/  # submodule: the binary the extension spawns
├── SystemVerilogLanguageServer.Tests/   # xUnit suite (in this repository)
├── RtlEditorVscodeExtension/            # submodule: the VS Code extension (plain JS)
├── SystemVerilogVSCodeExtension/        # solution scaffold (see below)
│   ├── SystemVerilogVSCodeExtension.slnx
│   └── SystemVerilogVSCodeExtension/    # placeholder console project
├── SystemVerilogVSCodeExtension.sln     # all five .NET projects
├── SystemVerilogVSCodeExtension.code-workspace
├── .vscode/                             # the ONE set of debug configurations
└── .agents/                             # working rules / overview for this repo
```

| Submodule | Role |
|---|---|
| `SystemVerilogCore` | **The data layer.** The `VerilogItem` tree, the parser, the update rules (`VerilogTreeBuilder` / `VerilogTreeUpdater`), the menus, the snippets. **UI-free**: it must not reference Avalonia or CodeEditor2. |
| `SystemVerilogLanguageServer` | The LSP server. Holds no data of its own: it answers every request from `SystemVerilogCore`. |
| `SystemVerilogLanguageServerWrapper` | The binary the extension actually spawns. Reads `wrapper.settings.yaml`, applies the tuning, registers the extra menu rows, then runs the server's LSP loop **in-process**. |
| `RtlEditorVscodeExtension` | The extension: plain JavaScript, no build step. Talks LSP, renders the tree / messages / forms. |
| `SystemVerilogLanguageServer.Tests` | The xUnit suite (not a submodule - it lives in this repository). 291 tests pass without the desktop editor; the parser-backed half needs `CodeEditor2VerilogPlugin` next to it. |

> **`SystemVerilogVSCodeExtension/` is a scaffold, not a product.** Its project
> is a `Console.WriteLine("Hello, World!")` placeholder; it exists so a .NET
> solution can group the three libraries with the extension folder. The shipped
> code is the four submodules - nothing is built out of the placeholder project.
>
> The two solution files differ on purpose:
> `SystemVerilogVSCodeExtension.sln` lists all five projects (so a plain
> `dotnet build` on it also builds the wrapper and the tests), while
> `SystemVerilogVSCodeExtension/SystemVerilogVSCodeExtension.slnx` lists only
> Core / Server / the placeholder.

## Layers and responsibilities

The rule that decides every design question in this repository: **the data
lives in `SystemVerilogCore`, the server converts it to LSP, the extension
renders it.** No layer keeps a second copy of the tree, the parse result or a
buffer.

| Layer | Responsibility | Forbidden |
|---|---|---|
| **SystemVerilogCore** | Data (`VerilogItem` tree), update rules (`VerilogTreeBuilder`), applying them (`VerilogTreeUpdater`), node creation (`VerilogItemFactory`), parser, menus, snippet text. **UI-free.** | Referencing Avalonia / CodeEditor2 / a `Dispatcher` |
| **SystemVerilogLanguageServer** | The **reference implementation** of the access path: read from SystemVerilogCore, convert to LSP. | **Holding data of its own** |
| **SystemVerilogLanguageServerWrapper** | Configuration + extra menu rows, then the server's own loop in-process. | Holding a parse result / tree / buffer |
| **RtlEditorVscodeExtension** | Display only: tree, messages, forms, snippets, tool menu. | Deciding anything the server can decide (labels, availability, ordering, what "accept" means) |

### Thread freedom

- The tree and the parse results must be readable / updatable from **any
  thread**. The UI thread is never required.
- A change is **announced only** (`VerilogItem.PresentationChanged`). **How to
  surface it is the subscriber's job**: the editor repaints its panel, the LSP
  host pushes `rtl/hierarchyInvalidated` (see `LspHandler`).
- The data layer must not reference a `Dispatcher` or any UI type.

### Where the "one definition, several hosts" rule bites

Anything the desktop editor and the extension both show is defined **once, in
C#**, and each host maps it onto its own API:

| Shared thing | Defined in | VS Code side |
|---|---|---|
| RTL Hierarchy node menu rows | `SystemVerilogCore.Menus.HierarchyMenuCatalog` | `package.json` (generated) + `rtl/hierarchyMenuInvoke` |
| `Shift+Space` tool menu | `SystemVerilogCore.Snippets.ToolMenuCatalog` | `rtl/toolMenu` + a QuickPick |
| Snippet text (incl. tab stops) | `SystemVerilogCore.Snippets.*` | `rtl/snippet` + `insertSnippet` |
| Auto-connect form | `AutoConnectFormController` + `SystemVerilogCore.Ui.UiNode` | `rtl/ui/*` + `uiRenderer.js` |
| Parse messages list | `MessageListController` | `rtl/ui/open` (`kind: "messages"`) |
| Colour palette | `VerilogColorPalette` | `rtl/theme` + the generated hover grammar |
| Icons / badges | `BadgeIconGenerator`, `HierarchyMenuCatalog` | `icons/*.svg` (generated) |

The extension side is deliberately dumb: it renders a server-described tree and
forwards the user's answer. Adding a row / a tool / a form field is a **C#**
change - never a change in `hierarchy.js` or `extension.js`.

## Protocol surface

Standard LSP is spoken on `stdin`/`stdout` (or a loopback TCP port for
debugging). Everything the extension needs beyond LSP is a **vendor-prefixed
custom request under `rtl/`** - the LSP spec allows that, and it keeps the
standard methods untouched.

### Standard methods actually implemented

| Method | State |
|---|---|
| `initialize` / `initialized` / `shutdown` / `exit` | implemented |
| `textDocument/didOpen` / `didChange` / `didClose` | implemented |
| `textDocument/definition` / `references` / `documentSymbol` / `hover` | implemented (parser-backed) |
| `textDocument/completion` | implemented |
| `textDocument/semanticTokens/full` / `range` | implemented (this is what colours the editor) |
| `textDocument/formatting` / `rangeFormatting` | implemented (the editor's `autoFormat` scope) |
| `textDocument/rename` / `prepareRename` | implemented (project-wide, same lookup as `references`) |
| `textDocument/signatureHelp` | implemented |
| `textDocument/declaration` / `typeDefinition` / `implementation` | implemented as aliases of `definition` |
| `textDocument/documentHighlight` / `foldingRange` / `selectionRange` / `documentLink` | implemented |
| `workspace/symbol` | implemented |
| `textDocument/codeAction` / `codeLens` / `inlayHint` / `onTypeFormatting` / `completionItem/resolve` / `workspace/executeCommand` | registered, returns an empty result |
| `textDocument/publishDiagnostics` (server → client) | implemented |

> The handlers live in `LspHandler.cs` (core) and `LspHandler.Unimplemented.cs`
> (**a file split, not a stub list** - most of it is implemented). See
> `SystemVerilogLanguageServer/README.md` for the per-method detail.

### `rtl/*` custom requests

| Method | Direction | Purpose |
|---|---|---|
| `rtl/hierarchy` | request | one level of the RTL Hierarchy, keyed by an **opaque `expandToken`** the server issued (no token = workspace root). The client never builds a path or index itself. |
| `rtl/reparse` | request | re-parse the file behind a node, optionally **as a specific instance** (`instancePathSegments`, so parameter overrides apply) |
| `rtl/hierarchyMenu` | request | the rows that apply to a node (for the `Show Menu...` QuickPick) |
| `rtl/hierarchyMenuInvoke` | request | run one row; the answer is a `ClientOperation` (`createFolder` / `createFile` / `delete` / `reveal` + path + content), which the **extension** performs through `vscode.workspace.fs` |
| `rtl/hierarchyInvalidated` | notification | "the tree changed, redraw" - the data layer only announces, the client decides |
| `rtl/theme` | request | the semantic-token colours, derived from the C# palette |
| `rtl/snippet` | request | the text of a snippet, with VS Code tab stops |
| `rtl/toolMenu` | request | the `Shift+Space` tool list plus each row's availability |
| `rtl/autoConnect` / `rtl/autoConnectApply` | request | the port rows and the applied result |
| `rtl/ui/open` / `rtl/ui/event` / `rtl/ui/close` | request | server-described forms: the server owns the UI tree and the interaction model, the client only paints it |

Two rules that follow from this:

- **The server never writes files.** It answers with an operation; the
  extension performs it, so remote and virtual file systems keep working.
- **The server never sends markup.** `UiNode` carries *semantic* styles
  (`Primary` / `Danger` / `Muted` / ...), and each host maps them to its own
  palette (CSS variables in the webview, Avalonia brushes in the editor).

## Build

Warnings are plentiful by design; **look at errors only**:

```bash
dotnet build SystemVerilogVSCodeExtension.sln -clp:ErrorsOnly
```

The wrapper is the build target that matters - it references the server, which
references SystemVerilogCore, so building it builds the chain:

```bash
dotnet build SystemVerilogLanguageServerWrapper/SystemVerilogLanguageServerWrapper.csproj -clp:ErrorsOnly
```

> **If the build fails with `MSB3027` / `MSB3021` ("file is being used by
> another process")**, a language server or Visual Studio is still holding the
> DLLs. Close it (or stop the debug session) and rebuild - it is not a code
> error.

### Tests

```bash
dotnet test SystemVerilogLanguageServer.Tests/SystemVerilogLanguageServer.Tests.csproj
```

**291 tests pass** on a checkout that does not contain the desktop editor.

A subset drives the **real parser through `CodeEditor2VerilogPlugin`**, which
lives in the desktop repository. `SystemVerilogLanguageServer.Tests.csproj`
detects that checkout (`PluginVerilogAvailable`, or force it with
`-p:PluginVerilogAvailable=true`) and compiles those files only when it is
present. Without it they are excluded, so the suite builds and runs on its own
instead of failing with 31 `CS0246` errors.

`BundledServerUiTests` drives the bundled server over stdio the way the extension
does. It uses `server/` (`server-linux-x64/` on Linux) when the bundle exists and
falls back to the freshly built wrapper otherwise, so it is meaningful before the
first `update-server` run.

The extension itself needs **no build step**: it is plain JavaScript at the
extension root (`extension.js`, `hierarchy.js`, `messageView.js`, `uiView.js`,
`uiRenderer.js`). `npm run vsix` packages it (see
`RtlEditorVscodeExtension/README.md`).

### The bundled server

The `.vsix` ships the **published wrapper**, not a source tree:

| Folder | Platform | Built by |
|---|---|---|
| `RtlEditorVscodeExtension/server/` | Windows (framework-dependent, ~100 MB) | `update-server.bat` / `scripts/bundle-server.js` |
| `RtlEditorVscodeExtension/server-linux-x64/` | Linux (self-contained, ~139 MB) | `update-server.sh` |

`extension.js` picks the folder matching `process.platform` and falls back to
the other, and sets the executable bit on non-Windows hosts (a Windows
cross-publish cannot set it, and zip / `.vsix` packaging does not preserve it).

> **Keep the folders small.** The extension development host is killed with
> exit code 134 (SIGABRT) right after `Loading development extension` when a
> bundled server folder is large; it once reached 734 MB / 314 files. Judge the
> Windows bundle by **size** and the Linux bundle by **size** too - a
> self-contained publish is 322 files even when healthy, because the whole .NET
> runtime ships with it. The prune step in `bundle-server.js` /
> `update-server.sh` is what keeps them small, so never publish into a folder
> that was not emptied first (`dotnet publish -o` only adds and overwrites).
## Debugging (F5)

Open `SystemVerilogVSCodeExtension.code-workspace` (or the repository folder)
and press `F5`. `.vscode/launch.json` is **the one place** the debug
configurations are defined:

| Entry | What it does |
|---|---|
| **Run Extension** | Extension only. It spawns the bundled wrapper from `server/` over stdio, exactly like an installed `.vsix` - so **no C# breakpoints** (that binary is a publish). |
| **Extension + Language Server** | Compound: one F5 starts the C# wrapper under the debugger **and** the extension host, which connect over TCP `127.0.0.1:9250`. C# breakpoints bind. |
| **Run Extension (connect to C# server :9250)** | Connect-only. Use it when the C# side was started elsewhere (Visual Studio, or by hand). |

How the transport switch works: the C# configuration listens on `--port 9250`,
and the extension host is given `SVLSP_SERVER_PORT=9250`. When that variable is
set, `extension.js` **connects** instead of spawning. It retries for 20 s
(`SVLSP_SERVER_CONNECT_TIMEOUT_MS` overrides) and then falls back to spawning
the bundled server - a fallback means the C# session is **not** used, so no C#
breakpoints.

Pitfalls worth knowing (all of them were real):

- **`stopAll` must stay `false`** in the compound. With `true`, a failure of the
  C# session also kills the extension host, which then dies with exit code 134
  before any extension code runs - and no `exthost` log folder is created, so
  nothing is diagnosable.
- **No `preLaunchTask` on the C# configuration.** A failing build (a DLL locked
  by a running server) would abort the whole compound for the same reason. Run
  `build-server` (`Ctrl+Shift+B`) first.
- **Do not start a second server** when using the Visual Studio workflow; the
  two compete for port 9250 and the loser reports
  `could not listen on 127.0.0.1:9250`.
- **Do not glob `**/*.js`** in `outFiles`. `server/` is a publish output with
  multi-megabyte bundles; matching it makes the debug adapter resolve thousands
  of source maps and kills the session.

### Visual Studio instead of VS Code for the C# side

Open `SystemVerilogVSCodeExtension.sln`, set
`SystemVerilogLanguageServerWrapper` as the startup project, pick the launch
profile **Wrapper (debug with the VS Code extension)**
(`Properties/launchSettings.json`, runs with `--port 9250`) and press `F5`.
Then in VS Code use **Run Extension (connect to C# server :9250)** - *not* the
compound.

### Wrapper settings

`wrapper.settings.yaml` tunes the server and adds menu rows **without a
rebuild**. Search order: `--settings <path>`, `$SVLSP_WRAPPER_SETTINGS`, next to
the executable, then `%APPDATA%\RtlEditor2\` (`$XDG_CONFIG_HOME/RtlEditor2` or
`~/.config/RtlEditor2` elsewhere). The user directory is in the list because
`<extension>/server/` is a publish output that `update-server` empties.

```bash
SystemVerilogLanguageServerWrapper --write-sample-settings   # commented starting point
```

A missing or malformed file leaves the server's defaults in place and prints one
line to stderr: **a settings mistake never stops the server.** See
`SystemVerilogLanguageServerWrapper/README.md` for the format.

> A settings row shows up **immediately** in `Show Menu...`, but the **native
> right-click menu** also needs `npm run generate-menu`: VS Code reads
> `contributes` once, at load time, and has no API to add a row at run time.

## Where to read next

| Document | Contents |
|---|---|
| `.agents/rules.md` | working rules: build / commit / context management |
| `.agents/overview.md` | project purpose, design policy, layer table |
| `memory/state.md` | **current** state: design policy, open tasks, next steps |
| `memory/history/README.md` | index of completed tasks (details moved out of `state.md`) |
| `memory/wrapper_architecture.md` | why the wrapper exists and how it stays out of the data layer |
| `memory/vscode_extension_architecture.md` | the extension side: transport, tree, views, generated artefacts |
| `memory/vscode_extension_debugging.md` | debugging the extension: log locations, exit code 134, first checks |
| `RtlEditorVscodeExtension/README.md` | the extension's user / developer documentation |
| `SystemVerilogLanguageServer/README.md` | the server |
| `SystemVerilogLanguageServerWrapper/README.md` | the wrapper and its settings file |
| `SystemVerilogCore/README.md` | the data layer contract |

## Git

This repository is a **superproject of four submodules**. Commit inside the
submodule first, then record the new commit in the superproject:

```bash
git -C SystemVerilogCore add <path> && git -C SystemVerilogCore commit -m "..."
git -C SystemVerilogLanguageServer add <path> && git -C SystemVerilogLanguageServer commit -m "..."
git add SystemVerilogCore SystemVerilogLanguageServer && git commit -m "..."
```

`git -C <submodule>` is required: `cd` into a submodule is not available in the
tooling, and `git add <submodule>/<path>` from the superproject does not reach
the submodule's files. Note the submodule folders are **flat** here (one level,
not `<name>/<name>`): `git -C SystemVerilogCore add Documents/Foo.cs`.

## License

MIT
