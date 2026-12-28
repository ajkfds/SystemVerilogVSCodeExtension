using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// One file declaring several modules, instantiated from another file: each
/// instance node must be its OWN item - its own highlight and its own
/// expansion state.
/// </summary>
/// <remarks>
/// <para>
/// <b>The reported symptom.</b> A file declared modules A, B and C; another file
/// instantiated all three. All three rows showed the SAME syntax highlight (A's)
/// and shared ONE expand/collapse state.
/// </para>
/// <para>
/// <b>What the server does, verified.</b> Clicking each instance parses the file
/// AS that module: <c>u_a → modA</c>, <c>u_b → modB</c>, <c>u_c → modC</c>, and
/// each parse result holds only that block. The nodes also carry distinct
/// labels, details and instance paths. So the server was never the problem.
/// </para>
/// <para>
/// <b>The client was.</b> A <c>TreeItem</c> gets its identity from
/// <c>id</c>, else <c>resourceUri</c>, else the LABEL. Only cross-project nodes
/// were given a <c>resourceUri</c>, so ordinary instance rows had no id at all
/// and VS Code resolved them to one item - one expansion state, one paint.
/// </para>
/// </remarks>
public class MultiBlockInstanceIdentityTests : IDisposable
{
    private readonly string _root;

    public MultiBlockInstanceIdentityTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_abc_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
    }

    private static JsonElement Request(LspHandler handler, string method, object parameters)
    {
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(parameters));
        Assert.True(handler.TryHandleRequest(method, doc.RootElement, default, out object? result),
            method + " was not handled");
        return JsonDocument.Parse(JsonSerializer.Serialize(result)).RootElement.Clone();
    }

    private static void Notify(LspHandler handler, string method, object parameters)
    {
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(parameters));
        handler.TryHandleNotification(method, doc.RootElement, default);
    }

    private static InMemoryFile FindFile(LspHandler handler, string uri)
    {
        InMemoryProject project = (InMemoryProject)typeof(LspHandler)
            .GetMethod("GetOrCreateProjectForUri",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(handler, new object[] { uri })!;
        return (InMemoryFile)project.FindFile(uri)!;
    }

    private LspHandler CreateHandler(out InMemorySystemVerilogCore core)
    {
        core = new InMemorySystemVerilogCore();
        LspHandler handler = new(core);
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            processId = 1,
            rootUri = new Uri(_root).AbsoluteUri,
            capabilities = new { },
        }));
        handler.TryHandleRequest("initialize", doc.RootElement, default, out _);

        // A recording sender, so the pushes can be inspected. It also makes
        // `rtl/reparse` asynchronous, which is the production behaviour: the
        // reply precedes the parse and the result arrives by push.
        handler.NotificationSender = message =>
        {
            lock (_pushes) _pushes.Add(message);
        };
        return handler;
    }

    /// <summary>Every notification the handler pushed, oldest first.</summary>
    private readonly List<LspMessage> _pushes = new();

    /// <summary>The pushes recorded so far.</summary>
    private List<LspMessage> Pushes()
    {
        lock (_pushes) return new List<LspMessage>(_pushes);
    }

    /// <summary>
    /// Waits until the background re-parse has landed, so the pushes describing
    /// it are recorded.
    /// </summary>
    /// <remarks>
    /// The parse is backgrounded by design (the message loop keeps serving other
    /// requests meanwhile), so a test that asserts on its result has to wait -
    /// the real client is told by the push instead.
    /// </remarks>
    private static void WaitForReparse(LspHandler handler)
    {
        handler.WaitForPendingReparses(TimeSpan.FromSeconds(30));
    }

    /// <summary>abc.sv declares modA/modB/modC; top.sv instantiates all three.</summary>
    private (string AbcUri, string TopUri) WriteDesign()
    {
        string abcText =
            "module modA(input logic a);\n  assign x = a;\nendmodule\n" +
            "module modB(input logic b);\n  assign y = b;\nendmodule\n" +
            "module modC(input logic c);\n  assign z = c;\nendmodule\n";
        string abcPath = Path.Combine(_root, "abc.sv");
        File.WriteAllText(abcPath, abcText);

        string topText =
            "module top;\n" +
            "  modA u_a(.a(1'b0));\n" +
            "  modB u_b(.b(1'b0));\n" +
            "  modC u_c(.c(1'b0));\n" +
            "endmodule\n";
        string topPath = Path.Combine(_root, "top.sv");
        File.WriteAllText(topPath, topText);

        return (new Uri(abcPath).AbsoluteUri, new Uri(topPath).AbsoluteUri);
    }

    private void OpenAll(LspHandler handler, string abcUri, string topUri)
    {
        Notify(handler, "textDocument/didOpen", new
        {
            textDocument = new
            {
                uri = abcUri, languageId = "systemverilog", version = 1,
                text = File.ReadAllText(Path.Combine(_root, "abc.sv")),
            },
        });
        Notify(handler, "textDocument/didOpen", new
        {
            textDocument = new
            {
                uri = topUri, languageId = "systemverilog", version = 1,
                text = File.ReadAllText(Path.Combine(_root, "top.sv")),
            },
        });
    }

    /// <summary>
    /// The three instance nodes are distinguishable: different labels, different
    /// details (the module each stands for) and different instance paths.
    /// </summary>
    /// <remarks>
    /// The server half of the bug report. Pinned because the client's identity
    /// fix is worthless if the server hands out three identical descriptors.
    /// </remarks>
    [Fact]
    public void TheThreeInstanceNodes_AreDistinguishable()
    {
        (string abcUri, string topUri) = WriteDesign();
        LspHandler handler = CreateHandler(out _);
        OpenAll(handler, abcUri, topUri);

        JsonElement level = Request(handler, "rtl/hierarchy", new
        {
            expandToken = ExpandToken.ForFile(topUri),
        });

        List<(string Label, string Detail, string InstancePath)> nodes = level
            .GetProperty("nodes").EnumerateArray()
            .Select(n => (
                n.GetProperty("label").GetString() ?? "",
                n.TryGetProperty("detail", out JsonElement d) ? d.GetString() ?? "" : "",
                n.TryGetProperty("instancePath", out JsonElement p) ? p.GetString() ?? "" : ""))
            .ToList();

        Assert.Contains(("u_a", "modA", "u_a"), nodes);
        Assert.Contains(("u_b", "modB", "u_b"), nodes);
        Assert.Contains(("u_c", "modC", "u_c"), nodes);

        // and no two nodes share an identity the client could key on
        Assert.Equal(3, nodes.Select(n => n.InstancePath).Distinct().Count());
    }

    /// <summary>
    /// Clicking A, then B, then C greys out only the two NOT selected - each
    /// click must replace the previous colour table, not add to it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The reported symptom.</b> Clicking any of A / B / C greyed out ALL
    /// modules, including the one just clicked.
    /// </para>
    /// <para>
    /// <b>The cause.</b> <c>EditableTextDocument.Colors</c> and
    /// <c>FoldRegions</c> are append-only while a parse runs and nothing cleared
    /// them, so a re-parse stacked its spans on top of the previous parse's.
    /// Measured for three clicks in a row: <b>72 → 111 → 150</b> colour spans
    /// (28 → 56 → 84 inactive) and <b>6 → 9 → 12</b> fold regions. After the
    /// second click the first click's "modA is inactive" span was still there,
    /// so modA was grey even while it was the selected block.
    /// </para>
    /// <para>
    /// Pinned on the span COUNT (must not grow) and on WHICH module is grey,
    /// because a fix that merely cleared everything would fail the second check.
    /// </para>
    /// </remarks>
    [Fact]
    public void ClickingEachInstance_GreysOnlyTheOtherModules()
    {
        (string abcUri, string topUri) = WriteDesign();
        LspHandler handler = CreateHandler(out _);
        OpenAll(handler, abcUri, topUri);

        string abcText = File.ReadAllText(Path.Combine(_root, "abc.sv"));
        string[] lines = abcText.Split('\n');
        int LineStart(int line)
        {
            int start = 0;
            for (int i = 0; i < line; i++) start += lines[i].Length + 1;
            return start;
        }

        int spanCount = -1;
        int foldCount = -1;

        foreach ((string Segment, string Module, int Line) in new[]
                 {
                     ("u_a", "modA", 0), ("u_b", "modB", 3), ("u_c", "modC", 6),
                 })
        {
            Request(handler, "rtl/reparse", new
            {
                uri = abcUri,
                parentUri = topUri,
                instancePathSegments = new[] { Segment },
            });

            // The parse is backgrounded (the reply precedes it), so wait for the
            // colour table it produces before reading it.
            WaitForReparse(handler);
            InMemoryFile file = FindFile(handler, abcUri);
            var document = (SystemVerilogCore.Documents.IVerilogTextDocument)file.CodeDocument;

            // The table must be REPLACED, not appended to.
            int spans = document.GetColorSpans().Count;
            int folds = document.GetFoldRegions().Count;
            if (spanCount < 0)
            {
                spanCount = spans;
                foldCount = folds;
            }
            Assert.Equal(spanCount, spans);
            Assert.Equal(foldCount, folds);

            // And the grey must cover the OTHER two modules, not the selected one.
            foreach ((string Name, int ModuleLine) in new[] { ("modA", 0), ("modB", 3), ("modC", 6) })
            {
                int start = LineStart(ModuleLine);
                bool grey = document.GetColorSpans().Any(s =>
                    (SystemVerilogCore.Documents.VerilogColorType)s.ColorIndex
                        == SystemVerilogCore.Documents.VerilogColorType.Inactivated
                    && s.Index <= start && start < s.Index + s.Length);

                if (Name == Module)
                {
                    Assert.False(grey, Name + " is the SELECTED block and must not be grey (after " + Segment + ")");
                }
                else
                {
                    Assert.True(grey, Name + " must be grey while " + Module + " is selected");
                }
            }
        }
    }

    /// <summary>
    /// Each click reports the OTHER blocks' line ranges, so the editor can fold
    /// them and leave only the selected module open.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The reported wish.</b> With several modules in one file, the blocks
    /// other than the instantiated one should start collapsed.
    /// </para>
    /// <para>
    /// <b>Why the server has to say which.</b> "Which block is the document being
    /// shown as" is parse knowledge - the file was parsed AS
    /// <c>SelectedInstance.ModuleName</c> - so the client cannot derive it. The
    /// ranges travel with the <c>rtl/reparse</c> reply and the client only folds.
    /// </para>
    /// <para>
    /// <b>The ranges come from the parser's block fold regions, not from
    /// <c>Root.BuildingBlocks</c>.</b> An instance parse registers ONLY the
    /// selected block (the others are skipped by <c>Root.skipBlock</c>), so
    /// iterating the block list and skipping the selected name returned nothing -
    /// measured as empty ranges for all three clicks.
    /// </para>
    /// </remarks>
    [Fact]
    public void ClickingEachInstance_ReportsTheOtherBlocksToFold()
    {
        (string abcUri, string topUri) = WriteDesign();
        LspHandler handler = CreateHandler(out _);
        OpenAll(handler, abcUri, topUri);

        // abc.sv: modA 0-2, modB 3-5, modC 6-8
        foreach ((string Segment, int[] ExpectedStarts) in new[]
                 {
                     ("u_a", new[] { 3, 6 }),   // fold modB, modC
                     ("u_b", new[] { 0, 6 }),   // fold modA, modC
                     ("u_c", new[] { 0, 3 }),   // fold modA, modB
                 })
        {
            Request(handler, "rtl/reparse", new
            {
                uri = abcUri,
                parentUri = topUri,
                instancePathSegments = new[] { Segment },
            });

            // The ranges ride the PUSH, not the reply: the click is answered
            // before the parse runs (so the message loop keeps serving other
            // requests), and the fold ranges only exist once it landed.
            WaitForReparse(handler);
            List<int> starts = FoldStartsOfLastPush(handler)
                .Distinct()
                .OrderBy(v => v)
                .ToList();

            Assert.Equal(ExpectedStarts, starts);
        }
    }

    /// <summary>
    /// A plain file click folds nothing: nothing is "secondary" without a
    /// selected instance, and folding the user's own folds away would be wrong.
    /// </summary>
    [Fact]
    public void ClickingAFile_ReportsNoFoldRanges()
    {
        (string abcUri, _) = WriteDesign();
        LspHandler handler = CreateHandler(out _);
        OpenAll(handler, abcUri, new Uri(Path.Combine(_root, "top.sv")).AbsoluteUri);

        Request(handler, "rtl/reparse", new { uri = abcUri });

        // A plain file click folds nothing: the push carries no ranges (see
        // FoldStartsOfLastPush).
        WaitForReparse(handler);
        Assert.Empty(FoldStartsOfLastPush(handler));
    }

    /// <summary>
    /// The <c>foldRanges</c> of the most recent <c>rtl/hierarchyInvalidated</c>
    /// push, as start lines.
    /// </summary>
    /// <remarks>
    /// <b>Read from the push because the reply precedes the parse.</b>
    /// <c>rtl/reparse</c> answers immediately (the parse is backgrounded so the
    /// message loop keeps serving other requests), so the fold ranges can only
    /// travel with the notification that announces the finished parse.
    /// </remarks>
    private List<int> FoldStartsOfLastPush(LspHandler handler)
    {
        List<int> starts = new();
        foreach (LspMessage message in Pushes())
        {
            if (message.Method != "rtl/hierarchyInvalidated") continue;
            if (message.Params is not HierarchyInvalidatedParams p || p.FoldRanges == null) continue;
            starts.Clear();
            foreach (FoldRangeDto range in p.FoldRanges) starts.Add(range.StartLine);
        }
        return starts;
    }

    /// <summary>
    /// Clicking each instance parses the file AS that module - not as the first
    /// one, and not as the plain file.
    /// </summary>
    /// <remarks>
    /// This is what makes the highlight differ per node. Each parse result holds
    /// only the selected block, so a wrong selection is visible immediately.
    /// </remarks>
    [Fact]
    public void ClickingEachInstance_ParsesThatModule()
    {
        (string abcUri, string topUri) = WriteDesign();
        LspHandler handler = CreateHandler(out _);
        OpenAll(handler, abcUri, topUri);

        foreach ((string Segment, string Module) in new[]
                 {
                     ("u_a", "modA"), ("u_b", "modB"), ("u_c", "modC"),
                 })
        {
            Request(handler, "rtl/reparse", new
            {
                uri = abcUri,
                parentUri = topUri,
                instancePathSegments = new[] { Segment },
            });

            // The parse is backgrounded (the reply precedes it), so wait for it
            // before reading the result it produces.
            WaitForReparse(handler);
            InMemoryFile file = FindFile(handler, abcUri);
            Assert.Equal(Module, file.SelectedInstance?.ModuleName);

            // The parse result describes THAT block only: the other two are the
            // inactive (greyed) ones, which is why the highlight differs.
            List<string> blocks = file.ParsedDocument?.Root?.BuildingBlocks.Values
                .Select(b => b.Name).ToList() ?? new List<string>();
            Assert.Equal(new[] { Module }, blocks);
        }
    }

    /// <summary>
    /// The client gives every node an explicit id, so VS Code cannot collapse
    /// two rows into one item.
    /// </summary>
    /// <remarks>
    /// A script assertion: the identity rule is plain JS. VS Code resolves a
    /// TreeItem by <c>id</c>, else <c>resourceUri</c>, else the LABEL - and only
    /// cross-project rows got a <c>resourceUri</c>, so ordinary instance rows had
    /// no id and shared one expansion state.
    /// </remarks>
    [Fact]
    public void TheClient_GivesEveryNodeAnExplicitId()
    {
        string hierarchy = ReadHierarchy();
        int getTreeItem = hierarchy.IndexOf("getTreeItem(element)", StringComparison.Ordinal);
        Assert.True(getTreeItem >= 0, "getTreeItem must exist");

        string body = hierarchy.Substring(
            getTreeItem,
            hierarchy.IndexOf("_resolveIconPath", getTreeItem, StringComparison.Ordinal) - getTreeItem);

        Assert.Contains("item.id = nodeKey(element)", body);
    }

    /// <summary>
    /// A node the user has NOT expanded comes back Collapsed, so a multi-block
    /// file starts with its non-selected modules closed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The reported wish: with several modules in one file, the blocks other than
    /// the instantiated one should start collapsed.
    /// </para>
    /// <para>
    /// It follows from the identity fix plus the per-item expansion set: a node
    /// is <c>Expanded</c> only when its key is in <c>expandedKeys</c>, which only
    /// an actual expand adds. Before the id fix the three rows shared one state,
    /// so opening one opened all of them.
    /// </para>
    /// </remarks>
    [Fact]
    public void AnUnexpandedNode_ComesBackCollapsed()
    {
        string hierarchy = ReadHierarchy();
        int getTreeItem = hierarchy.IndexOf("getTreeItem(element)", StringComparison.Ordinal);
        string body = hierarchy.Substring(
            getTreeItem,
            hierarchy.IndexOf("_resolveIconPath", getTreeItem, StringComparison.Ordinal) - getTreeItem);

        // Expanded ONLY when the key is in the set; otherwise Collapsed.
        Assert.Contains("expandedKeys.has(nodeKey(element))", body);
        Assert.Contains("TreeItemCollapsibleState.Collapsed", body);
        Assert.Contains("TreeItemCollapsibleState.Expanded", body);
    }

    private static string ReadHierarchy()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "RtlEditorVscodeExtension", "hierarchy.js");
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
            dir = dir.Parent;
        }
        throw new InvalidOperationException("hierarchy.js not found");
    }
}
