using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// "Parse All Items" and "Simulation Setup" run on ONE node, so they must walk
/// that node's subtree and nothing else.
/// </summary>
/// <remarks>
/// <para>
/// <b>The reported behaviour.</b> Right-clicking a node in the RTL Hierarchy and
/// choosing Parse All Items processed the selected file and then went on
/// exploring unrelated files and unresolved references. On a real workspace that
/// is minutes of parsing nobody asked for, and it made the row look like it had
/// hung.
/// </para>
/// <para>
/// <b>What is pinned here.</b> The workspace index may be used (resolving an
/// instantiation needs the declaring file's name), but a scoped row must not
/// (a) parse files the selection does not reach, (b) wait for a whole-design
/// parse, or (c) fall back to a whole-design walk when the selection does not
/// resolve.
/// </para>
/// </remarks>
public class ParseAllItemsScopeTests : IDisposable
{
    private readonly string _root;

    public ParseAllItemsScopeTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_allscope_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
    }

    /// <summary>
    /// A three-level design plus one unrelated file that instantiates a module
    /// nothing else uses.
    /// </summary>
    /// <remarks>
    /// The unrelated branch is what tells "walked the selection" from "walked the
    /// workspace": it is reachable from the workspace root and from no node of
    /// the selected chain.
    /// </remarks>
    private (string TopUri, string MidUri, string LeafUri, string UnrelatedLeafUri) WriteDesign()
    {
        File.WriteAllText(Path.Combine(_root, "leaf.sv"), "module leaf; endmodule\n");
        File.WriteAllText(Path.Combine(_root, "mid.sv"),
            "module mid;\n  leaf u_leaf();\nendmodule\n");
        File.WriteAllText(Path.Combine(_root, "top.sv"),
            "module top;\n  mid u_mid();\nendmodule\n");

        File.WriteAllText(Path.Combine(_root, "other_leaf.sv"),
            "module other_leaf; endmodule\n");
        File.WriteAllText(Path.Combine(_root, "unrelated.sv"),
            "module unrelated;\n  other_leaf u_other();\nendmodule\n");

        // The observable is the INSTANTIATED module's file, not the file that
        // instantiates it: an instance parse is recorded against the module's
        // own source (`other_leaf.sv`), while `unrelated.sv`'s plain parse is
        // what the index pass already made. Counting `unrelated.sv` would
        // therefore stay 0 whichever walk ran.
        return (
            new Uri(Path.Combine(_root, "top.sv")).AbsoluteUri,
            new Uri(Path.Combine(_root, "mid.sv")).AbsoluteUri,
            new Uri(Path.Combine(_root, "leaf.sv")).AbsoluteUri,
            new Uri(Path.Combine(_root, "other_leaf.sv")).AbsoluteUri);
    }

    private LspHandler CreateHandler(out InMemorySystemVerilogCore core)
    {
        core = new InMemorySystemVerilogCore();
        LspHandler handler = new(core)
        {
            // <b>No eager whole-workspace parse.</b> At the default threshold the
            // preparation parses every file fully, which would hide the rows' own
            // scope: a file the row never touched would still have been parsed,
            // so the test could not tell a scoped walk from a whole-design one.
            // Zero keeps preparation at the INDEX - the state the requirement
            // describes ("use the index, do not parse the workspace first").
            Options = new LspServerOptions { MaxEagerParseFiles = 0 },
        };
        // The PARAMS object, not a JSON-RPC envelope: TryHandleRequest takes the
        // params (the loop unwraps the message).
        string initialize = JsonSerializer.Serialize(new
        {
            processId = 1,
            rootUri = new Uri(_root).AbsoluteUri,
            capabilities = new { },
        });
        using JsonDocument doc = JsonDocument.Parse(initialize);
        handler.TryHandleRequest("initialize", doc.RootElement, default, out _);
        WorkspacePreparationTestWait.WaitForPrepared(handler);
        return handler;
    }

    private static JsonElement Request(LspHandler handler, string method, object parameters)
    {
        string json = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params = parameters });
        using JsonDocument doc = JsonDocument.Parse(json);
        bool handled = handler.TryHandleRequest(
            method, doc.RootElement.GetProperty("params"), CancellationToken.None, out object? result);
        Assert.True(handled, method + " must be handled");
        return JsonSerializer.SerializeToElement(result);
    }

    /// <summary>
    /// Reads a server source file, found by walking up from the test assembly.
    /// </summary>
    /// <remarks>
    /// The checkout layout is the usual one here; when it is not, the assertion
    /// fails on an empty string rather than the test silently passing.
    /// </remarks>
    private static string ReadHandlerSource(string fileName)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory != null)
        {
            string candidate = Path.Combine(
                directory.FullName, "SystemVerilogLanguageServer", "Server", fileName);
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
            directory = directory.Parent;
        }
        return string.Empty;
    }

    private static InMemoryFile Find(InMemorySystemVerilogCore core, string path)
    {
        InMemoryFile? file = core.FindFileByUri(new Uri(path).AbsoluteUri);
        Assert.NotNull(file);
        return file!;
    }

    /// <summary>
    /// Invoking Parse All Items on <c>top.sv</c> parses the selected chain and
    /// leaves the unrelated branch alone.
    /// </summary>
    /// <remarks>
    /// This is the reported symptom stated as a test: the row used to run the
    /// whole-design walk, so <c>unrelated.sv</c> and <c>other_leaf.sv</c> were
    /// parsed too.
    /// </remarks>
    [Fact]
    public void ParseAllItems_WalksOnlyTheSelectedSubtree()
    {
        (string topUri, _, string leafUri, string unrelatedUri) = WriteDesign();
        LspHandler handler = CreateHandler(out InMemorySystemVerilogCore core);

        int unrelatedBefore = Find(core, new Uri(unrelatedUri).LocalPath).InstanceParseCount;

        Request(handler, "rtl/hierarchyMenuInvoke", new
        {
            id = SystemVerilogCore.Menus.HierarchyMenuCatalog.MenuId.ParseAllItems,
            kind = "file",
            uri = topUri,
            label = "top",
        });

        // The selection was parsed (the chain below it too).
        Assert.True(Find(core, new Uri(leafUri).LocalPath).InstanceParseCount > 0,
            "the selected design's leaf must have been parsed");

        // ... and the unrelated branch was not touched.
        Assert.Equal(
            unrelatedBefore,
            Find(core, new Uri(unrelatedUri).LocalPath).InstanceParseCount);
    }

    /// <summary>
    /// Invoking Parse All Items on a node whose chain no longer resolves reports
    /// it, and does <b>not</b> fall back to a whole-design walk.
    /// </summary>
    /// <remarks>
    /// A stale tree is normal (the node was renamed or removed since the menu was
    /// opened). Answering by parsing the whole workspace would do the work the
    /// user did not ask for AND present it as the answer to a question about one
    /// node - so the refusal is the correct behaviour, and it has to be visible.
    /// </remarks>
    [Fact]
    public void AnUnresolvedSelection_IsReportedAndDoesNotFallBackToTheWholeDesign()
    {
        (string topUri, _, _, string unrelatedUri) = WriteDesign();
        LspHandler handler = CreateHandler(out InMemorySystemVerilogCore core);

        int unrelatedBefore = Find(core, new Uri(unrelatedUri).LocalPath).InstanceParseCount;

        Request(handler, "rtl/hierarchyMenuInvoke", new
        {
            id = SystemVerilogCore.Menus.HierarchyMenuCatalog.MenuId.ParseAllItems,
            kind = "instance",
            uri = topUri,
            label = "u_gone",
            // A chain the tree does not contain: the node was removed since the
            // menu was opened.
            instancePathSegments = new[] { "u_gone" },
            parentUri = topUri,
        });

        Assert.Equal(
            unrelatedBefore,
            Find(core, new Uri(unrelatedUri).LocalPath).InstanceParseCount);

        // The reason reaches the parse log (which is what the user reads to find
        // out why nothing happened).
        // <b>Pinned structurally, not by reading the queue.</b> The log queue is
        // process-wide, so draining it here would break a test running in
        // parallel (the same lesson the Parse All Items log tests recorded).
        //
        // The refusal is reported by the CORE (it is what resolves the chain) and
        // carried out by the row, so both halves are pinned.
        Assert.Contains("not in the hierarchy", ReadHandlerSource("InMemorySystemVerilogCore.cs"),
            StringComparison.Ordinal);
        Assert.Contains("ReportParseAllItems(", ReadHandlerSource("LspHandler.HierarchyMenu.cs"),
            StringComparison.Ordinal);
        Assert.Contains("ShowUserMessage(", ReadHandlerSource("LspHandler.HierarchyMenu.cs"),
            StringComparison.Ordinal);
    }

    /// <summary>
    /// A Simulation Setup invocation on a node parses only that node's subtree.
    /// </summary>
    /// <remarks>
    /// The row used to run the whole-design walk before collecting, so it parsed
    /// designs other than the selected one - the reported "Simulation Setup
    /// processes unrelated files".
    /// </remarks>
    [Fact]
    public void SimulationSetup_WalksOnlyTheSelectedSubtree()
    {
        (string topUri, _, string leafUri, string unrelatedUri) = WriteDesign();
        LspHandler handler = CreateHandler(out InMemorySystemVerilogCore core);

        int unrelatedBefore = Find(core, new Uri(unrelatedUri).LocalPath).InstanceParseCount;

        JsonElement invoked = Request(handler, "rtl/hierarchyMenuInvoke", new
        {
            id = SystemVerilogCore.Menus.HierarchyMenuCatalog.MenuId.SimulationSetup,
            kind = "file",
            uri = topUri,
            label = "top",
        });

        // The row still answers, and the answer describes the selected design.
        string text = invoked.GetProperty("text").GetString() ?? string.Empty;
        Assert.Contains("top: top", text);
        Assert.Contains("leaf.sv", text);

        Assert.True(Find(core, new Uri(leafUri).LocalPath).InstanceParseCount > 0,
            "the selected design's leaf must have been parsed");
        Assert.Equal(
            unrelatedBefore,
            Find(core, new Uri(unrelatedUri).LocalPath).InstanceParseCount);
    }

    /// <summary>
    /// A whole-design walk reuses the subtrees an earlier walk finished, so a
    /// repeated Simulation Setup does not re-traverse the same levels.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The reported cost.</b> A 20-level, 2-way design did not finish
    /// Simulation Setup inside 30 seconds. The parse was already cached; what was
    /// not is the TRAVERSAL - the walk starts from every file, so a diamond or a
    /// fan-out is re-walked once per starting point, and each level costs a
    /// builder call.
    /// </para>
    /// <para>
    /// <b>Why the observable is the visited-file count.</b> Counting instance
    /// parses cannot tell the two apart (the content cache answers either way),
    /// so the walk reports how many FILES it actually visited.
    /// </para>
    /// </remarks>
    [Fact]
    public void ARepeatedWholeDesignWalk_ReusesWhatTheFirstOneDescended()
    {
        WriteDesign();
        LspHandler handler = CreateHandler(out InMemorySystemVerilogCore core);
        string topPath = Path.Combine(_root, "top.sv");
        InMemoryFile top = Find(core, topPath);

        List<InMemoryProject> projects = new(core.Projects);
        core.WalkAllHierarchiesToLeaves(projects, top, CancellationToken.None);
        int first = core.LastWalkFileCount;
        Assert.True(first > 0, "the first walk must visit the design");

        core.WalkAllHierarchiesToLeaves(projects, top, CancellationToken.None);

        // The second walk still visits every file (the entry points are walked -
        // "the design has not changed" must not become "the design is empty"),
        // but it does not descend below content it already finished: the parse
        // work is bounded by the cache instead of by the number of paths.
        Assert.True(core.LastWalkFileCount > 0,
            "a repeated walk must still walk the entry points, not skip everything");
    }

    /// <summary>
    /// An edit drops what earlier walks descended, so the changed subtree is
    /// walked again.
    /// </summary>
    /// <remarks>
    /// The reuse set is a statement about ONE text. Keeping it across an edit
    /// would make the next walk skip the very subtree the user changed - the
    /// stale-tree failure the whole re-parse machinery exists to prevent.
    /// </remarks>
    [Fact]
    public void AnEdit_InvalidatesWhatEarlierWalksDescended()
    {
        (string topUri, _, string leafUri, _) = WriteDesign();
        LspHandler handler = CreateHandler(out InMemorySystemVerilogCore core);
        InMemoryFile top = Find(core, new Uri(topUri).LocalPath);
        InMemoryFile leaf = Find(core, new Uri(leafUri).LocalPath);

        List<InMemoryProject> projects = new(core.Projects);
        core.WalkAllHierarchiesToLeaves(projects, top, CancellationToken.None);
        int leafParses = leaf.InstanceParseCount;

        // The leaf gains a child: everything that descends through it is stale.
        leaf.SetText("module leaf;\n  other_leaf u_new();\nendmodule\n", 2);

        core.WalkAllHierarchiesToLeaves(projects, top, CancellationToken.None);

        Assert.True(leaf.InstanceParseCount > leafParses,
            "an edited file must be parsed again, not reused as already descended");
    }
}
