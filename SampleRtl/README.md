# testRtl — manual verification workspace

A **multi-root** VS Code workspace (`testRtl.code-workspace`) with four folders.
It exists to check the behaviours that only a real GUI session can confirm: the
automated tests stop at the data the server returns.

Open `testRtl.code-workspace` (File → Open Workspace from File…), press F5 to
launch the extension, and use the checks below.

## The four folders = four projects

| Folder | Project | Contents |
|---|---|---|
| `Test` | `Test` | `TEST_Chip1.sv` — instantiates modules from the other projects |
| `Chip1Implementation` | `Chip1Implementation` | `Chip1Top.sv`, `resr.sv` |
| `Chip2Implementation` | `Chip2Implementation` | `Chip2Top.sv` |
| `ParseTest` | `ParseTest` | **~100 modules** of parsing fixture — see `ParseTest/README.md` |

Each workspace folder is its **own project** and therefore its own name space.
That is the whole point: a folder name is not the key (two folders may share a
name), the workspace root is.

## Checks

### 1. `// @project` is required, and its node is red

- Open `Test/TEST_MODULE1.sv`. It instantiates `MODULE1` with
  `// @project MainImplementation`.
- RTL Hierarchy should show the instance as a child, **with a red label**
  (`labelStyle: "crossProject"`).
- Remove the `// @project` annotation: the instance must become
  `unfound module`, and no other node in the tree may change colour.
- Note `MODULE2` on line 20 — a module that does not exist. It must report as
  unfound rather than resolving to anything.

### 2. Same module name in two projects does not collide

Add a `MODULE1` to `ModelImplementation`. Both projects may declare it; each
`Test` file must resolve to the one its `// @project` names.

### 3. Connection Check

Put the caret on `CLK_I` in `MODULE1.sv` and run **Connection Check**
(`systemverilogLsp.snippet.connectionCheckForm`).

- driver / receiver rows must be listed;
- clicking a row must select the matching node in RTL Hierarchy **and** move the
  editor to the driving / receiving site. Rows in a collapsed deep node should
  still be reachable (`view.reveal(..., { expand: true })`).

### 4. Property form

Right-click a node in RTL Hierarchy → **Property**. It must open a form (not a
text document) with `name: value` rows and **no** accept / reject / apply
buttons. It must open even with no editor tab active.

### 5. Simulation Setup across projects

Run **Simulation Setup**. The output must be sectioned per project:

```
=== Test (root) ===
root: <abs path>/Test
top: TEST_MODULE1

files (1):
  <abs path>/Test/TEST_MODULE1.sv

=== MainImplementation ===
root: <abs path>/MainImplementation
top: MODULE1 (TEST_MODULE1.MODULE1)
...
```

Each section must carry **its own** root and its own file list — a single
merged list would lose which path belongs to which project.

### 6. Messages is one line, scrolled sideways

Open the Messages pane in a narrow Auxiliary Bar. Each row is one line,
`●[12] message`, **without the diagnostic code** (`[verilog/floating-input]`
must not appear).

A line longer than the pane must **not** wrap: a horizontal scrollbar appears at
the bottom of the pane and the row keeps its full width. Wrapping is what used to
split a message mid-word, so the next row's `●` landed inside the previous
message. Scroll to the right and confirm the text is complete, then scroll back
- the vertical list must still scroll normally.

### 7. Hover popup on a caret move

Put the caret on an error / warning (one with a `●` / `▲` in the gutter) **without
moving the mouse**, then stop moving for a moment. The same popup as a mouse-over
must appear, with the parser's message at the top (`▲ bit width mismatch 8 <- 4`)
and the declaration label below it.

Then walk the caret with the arrow keys **across** that error and out the other
side. The popup must appear once, after the caret stops - it must **not blink**
(close / reopen) on every key press. Move the caret over clean code (and outside
any argument list): no popup.

**One popup, in colour.** The argument hint is part of this popup now, so there
must be no second (monochrome) signature-help popup. Put the caret inside a port
connection list - e.g. on `aa` in `.DATA_I ( aa )` - and stop. A single popup
must appear containing both:

- the argument hint `input [7:0] DATA_I`, **in colour**;
- the error `● bit width mismatch 8 <- 3` above it.

The error line must appear **once** and carry **no** `(verilog/...)` rule id, and
the hint must not push the error out of the popup (they used to fight over the
same area).

### 8. Auto-connect does not deepen the indent

Open Auto Connect from a **port row** (not from the module instance line), press
Apply / accept several times in a row. The `.port` lines must keep exactly one
tab of indent and the closing `);` must stay at the statement's indent. Before
the fix each apply added one level.

### 9. Minimal file open keeps one editor at a time

Turn on `systemverilogLsp.minimalFileOpen`, then click several **different**
RTL Hierarchy nodes one after another. Each click must replace the previous
editor: one SystemVerilog tab, not a growing row of tabs.

Then check the three exceptions:

- **Unsaved changes.** Type into a file without saving, then click a node for a
  different file. The edited tab must stay open (a dirty file is never closed).
- **Unrelated files.** A `README.md` or a settings tab must survive the sweep -
  only `.sv` / `.v` editors are closed.
- **The server keeps the file.** Click back to a file you visited earlier. It
  must come back with its colours and its hierarchy children immediately, and
  the Messages pane must still list its diagnostics: the language server was
  never told the file closed.

Turn the setting off: tabs pile up again (the old behaviour), without a reload.

### 10. Port-group comment indent matches between snippet and autoFormat

Insert a module instance whose module has a `// @portgroup: <name>` comment
(`testRtl/MainImplementation/MODULE1E1.sv` does), then run **autoFormat** on the
same instantiation. The `// <name>` line must sit at the **statement's** indent
in both cases - the port rows are one tab deeper, the comment and the closing
`);` are not. Before the fix autoFormat moved the comment one tab right.

### 11. ParseTest — the parsing fixture

`ParseTest/` is a **parsing fixture**, not a design: ~100 modules covering
generate blocks, interfaces, packages, classes, FSMs, memories, DSP, peripherals
and assorted Verilog / SystemVerilog constructs. See its own README for what
each file exercises.

What to check:

- the `ParseTest` project node appears and expands to `rtl`;
- `pt_top.sv` shows ~13 children (the include header plus the top instances);
- **Messages shows warnings / information but no errors** — the fixture must
  parse cleanly, and an error there means a construct the parser rejects;
- the semantic colours distinguish a `logic` port, a `wire`, a parameter and an
  enum value inside `pt_leaf.sv`;
- **Insert Module Instance** on `pt_portgrouped` groups the ports as its
  `// @portgroup:` comments say.

`ParseTest/README.md` also lists the constructs the parser currently does **not**
accept, so a failure there is not mistaken for a broken fixture.

## Why this is checked in by hand

Every item above was verified only as far as "the server returned the right
data" by the xUnit tests. Colour, wrapping and `TreeView.reveal` are rendered by
VS Code, so they can only be confirmed in the GUI. Keep this workspace small and
targeted; it is not a sample project.
