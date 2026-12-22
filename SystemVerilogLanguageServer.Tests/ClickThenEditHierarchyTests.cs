using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// Clicking a module instance and then editing its source must update the
/// children of that node - including the grandchildren it gained.
/// </summary>
/// <remarks>
/// <para>
/// <b>The reported symptom.</b> Click a module instance in the RTL Hierarchy,
/// edit the module it stands for (adding an instance inside it), and the tree
/// under the clicked node does not change: the new child never appears. Only a
/// collapse / expand (or a refresh) showed it.
/// </para>
/// <para>
/// <b>Two independent causes, both fixed.</b>
/// </para>
/// <list type="number">
/// <item>
/// <b>Server:</b> the listing answers from the parse result a node ALREADY
/// holds (that is what makes an expand instant - see <c>BuildFileNodes</c>), and
/// an instance node caches its own parameter-overridden parse under a key that
/// does not include the text. After an edit those cached levels are stale, so
/// the invalidation push made the client re-fetch the OLD level and nothing
/// asked again.
/// </item>
/// <item>
/// <b>Client:</b> <c>refreshTree()</c> fired <c>onDidChangeTreeData(undefined)</c>,
/// which invalidates the ROOT only. The expanded instance node was never
/// re-requested, so even a correct server answer was never fetched.
/// </item>
/// </list>
/// <para>
/// The tests below cover the server half; the client half is pinned in
/// <c>WebviewScriptTests</c> (a script assertion, since it is plain JS).
/// </para>
/// </remarks>
public class ClickThenEditHierarchyTests : IDisposable
{
    private readonly string _root;

    public ClickThenEditHierarchyTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_ce_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
    }

    private LspHandler CreateHandler(out InMemorySystemVerilogCore core)
    {
        core = new InMemorySystemVerilogCore();
        LspHandler handler = new(core);
        string init = JsonSerializer.Serialize(new
        {
            processId = 1,
            rootUri = new Uri(_root).AbsoluteUri,
            capabilities = new { },
        });
        using JsonDocument doc = JsonDocument.Parse(init);
        handler.TryHandleRequest("initialize", doc.RootElement, default, out _);
        // The scan runs in the background now (see WorkspacePreparationTestWait).
        WorkspacePreparationTestWait.WaitForPrepared(handler);
        return handler;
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

    private static string[] Labels(JsonElement result)
        => result.GetProperty("nodes").EnumerateArray()
            .Select(n => n.GetProperty("label").GetString() ?? string.Empty)
            .ToArray();

    /// <summary>Writes top -> mid -> leaf and returns the top / mid URIs.</summary>
    private (string TopUri, string MidUri) WriteDesign()
    {
        string topPath = Path.Combine(_root, "top.sv");
        string midPath = Path.Combine(_root, "mid.sv");
        File.WriteAllText(topPath, "module top; mid u_mid(); endmodule\n");
        File.WriteAllText(midPath, "module mid; leaf u_leaf_a(); endmodule\n");
        File.WriteAllText(Path.Combine(_root, "leaf.sv"), "module leaf; endmodule\n");
        return (new Uri(topPath).AbsoluteUri, new Uri(midPath).AbsoluteUri);
    }

    private static void Open(LspHandler handler, string uri, string text)
    {
        Notify(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri, languageId = "systemverilog", version = 1, text },
        });
    }

    /// <summary>
    /// The reported case: click the instance, then edit its module so it gains
    /// another instance. The level under the clicked node must show both.
    /// </summary>
    /// <remarks>
    /// The assertion is on the FIRST listing after the edit, without waiting for
    /// any follow-up parse: that is what the client does when the invalidation
    /// arrives, so a level that only becomes correct later is the bug.
    /// </remarks>
    [Fact]
    public void EditingAClickedModule_AddsItsNewChildImmediately()
    {
        (string topUri, string midUri) = WriteDesign();
        LspHandler handler = CreateHandler(out InMemorySystemVerilogCore core);
        Open(handler, topUri, "module top; mid u_mid(); endmodule\n");
        Open(handler, midUri, "module mid; leaf u_leaf_a(); endmodule\n");

        // The click: parse mid.sv AS u_mid, then list that level.
        Request(handler, "rtl/reparse", new
        {
            uri = midUri,
            parentUri = topUri,
            instancePathSegments = new[] { "u_mid" },
        });
        core.WaitForPendingLevelParses();

        JsonElement before = Request(handler, "rtl/hierarchy", new
        {
            expandToken = ExpandToken.ForInstance(topUri, new[] { "u_mid" }),
        });
        Assert.Equal(new[] { "u_leaf_a" }, Labels(before));

        // The edit: a second instance inside mid.
        Notify(handler, "textDocument/didChange", new
        {
            textDocument = new { uri = midUri, version = 2 },
            contentChanges = new[]
            {
                new { text = "module mid; leaf u_leaf_a(); leaf u_leaf_b(); endmodule\n" },
            },
        });

        // The redraw the client makes when rtl/hierarchyInvalidated arrives.
        JsonElement after = Request(handler, "rtl/hierarchy", new
        {
            expandToken = ExpandToken.ForInstance(topUri, new[] { "u_mid" }),
        });

        Assert.Equal(new[] { "u_leaf_a", "u_leaf_b" }, Labels(after));
    }

    /// <summary>
    /// The invalidation still fires, so the client knows to re-fetch.
    /// </summary>
    /// <remarks>
    /// The level being correct is useless if nothing tells the client to ask.
    /// This pairs with <see cref="EditingAClickedModule_AddsItsNewChildImmediately"/>:
    /// one covers "the answer is right", this one "the client is told to ask".
    /// </remarks>
    [Fact]
    public void EditingAClickedModule_StillPushesTheInvalidation()
    {
        (string topUri, string midUri) = WriteDesign();
        LspHandler handler = CreateHandler(out InMemorySystemVerilogCore core);
        Open(handler, topUri, "module top; mid u_mid(); endmodule\n");
        Open(handler, midUri, "module mid; leaf u_leaf_a(); endmodule\n");

        Request(handler, "rtl/reparse", new
        {
            uri = midUri,
            parentUri = topUri,
            instancePathSegments = new[] { "u_mid" },
        });
        core.WaitForPendingLevelParses();

        List<LspMessage> pushed = new();
        handler.NotificationSender = m => pushed.Add(m);

        Notify(handler, "textDocument/didChange", new
        {
            textDocument = new { uri = midUri, version = 2 },
            contentChanges = new[]
            {
                new { text = "module mid; leaf u_leaf_a(); leaf u_leaf_b(); endmodule\n" },
            },
        });

        Assert.Contains(pushed, m => m.Method == "rtl/hierarchyInvalidated");
    }

    /// <summary>
    /// An edit that changes nothing structural still does not push - the refresh
    /// is not free.
    /// </summary>
    /// <remarks>
    /// <c>didChange</c> arrives once per keystroke and each redraw re-requests
    /// every expanded node, so the guard has to survive the fix: an edit that
    /// leaves the instantiation list alone must stay silent.
    /// </remarks>
    [Fact]
    public void AnEditThatKeepsTheInstanceList_DoesNotPush()
    {
        (string topUri, string midUri) = WriteDesign();
        LspHandler handler = CreateHandler(out InMemorySystemVerilogCore core);
        Open(handler, topUri, "module top; mid u_mid(); endmodule\n");
        Open(handler, midUri, "module mid; leaf u_leaf_a(); endmodule\n");

        Request(handler, "rtl/reparse", new
        {
            uri = midUri,
            parentUri = topUri,
            instancePathSegments = new[] { "u_mid" },
        });
        core.WaitForPendingLevelParses();

        List<LspMessage> pushed = new();
        handler.NotificationSender = m => pushed.Add(m);

        // a comment only: the instantiation list is identical
        Notify(handler, "textDocument/didChange", new
        {
            textDocument = new { uri = midUri, version = 2 },
            contentChanges = new[]
            {
                new { text = "module mid; // note\n leaf u_leaf_a(); endmodule\n" },
            },
        });

        Assert.DoesNotContain(pushed, m => m.Method == "rtl/hierarchyInvalidated");
    }

    /// <summary>
    /// Removing an instance under a clicked module removes its node too.
    /// </summary>
    /// <remarks>
    /// The inverse direction: a fix that only ever ADDS to the level (by
    /// re-parsing into a fresh list without dropping the old) would pass the add
    /// test and fail this one.
    /// </remarks>
    [Fact]
    public void EditingAClickedModule_RemovesADeletedChild()
    {
        (string topUri, string midUri) = WriteDesign();
        LspHandler handler = CreateHandler(out InMemorySystemVerilogCore core);
        Open(handler, topUri, "module top; mid u_mid(); endmodule\n");
        Open(handler, midUri, "module mid; leaf u_leaf_a(); leaf u_leaf_b(); endmodule\n");

        Request(handler, "rtl/reparse", new
        {
            uri = midUri,
            parentUri = topUri,
            instancePathSegments = new[] { "u_mid" },
        });
        core.WaitForPendingLevelParses();

        JsonElement before = Request(handler, "rtl/hierarchy", new
        {
            expandToken = ExpandToken.ForInstance(topUri, new[] { "u_mid" }),
        });
        Assert.Equal(new[] { "u_leaf_a", "u_leaf_b" }, Labels(before));

        Notify(handler, "textDocument/didChange", new
        {
            textDocument = new { uri = midUri, version = 2 },
            contentChanges = new[]
            {
                new { text = "module mid; leaf u_leaf_a(); endmodule\n" },
            },
        });

        JsonElement after = Request(handler, "rtl/hierarchy", new
        {
            expandToken = ExpandToken.ForInstance(topUri, new[] { "u_mid" }),
        });
        Assert.Equal(new[] { "u_leaf_a" }, Labels(after));
    }

    /// <summary>
    /// The same module used by TWO parents is refreshed under both.
    /// </summary>
    /// <remarks>
    /// The refresh has to find the nodes that stand for the edited module, not
    /// just the file whose subtree happens to contain one of them. A fix that
    /// only walked the edited file's own subtree would leave the other parent
    /// stale - and two parents is the normal shape of a shared module.
    /// </remarks>
    [Fact]
    public void EditingAModuleUsedByTwoParents_RefreshesBothLevels()
    {
        string aPath = Path.Combine(_root, "pa.sv");
        string bPath = Path.Combine(_root, "pb.sv");
        string midPath = Path.Combine(_root, "mid.sv");
        File.WriteAllText(aPath, "module pa; mid u_mid_a(); endmodule\n");
        File.WriteAllText(bPath, "module pb; mid u_mid_b(); endmodule\n");
        File.WriteAllText(midPath, "module mid; leaf u_leaf_a(); endmodule\n");
        File.WriteAllText(Path.Combine(_root, "leaf.sv"), "module leaf; endmodule\n");

        string aUri = new Uri(aPath).AbsoluteUri;
        string bUri = new Uri(bPath).AbsoluteUri;
        string midUri = new Uri(midPath).AbsoluteUri;

        LspHandler handler = CreateHandler(out InMemorySystemVerilogCore core);
        Open(handler, aUri, "module pa; mid u_mid_a(); endmodule\n");
        Open(handler, bUri, "module pb; mid u_mid_b(); endmodule\n");
        Open(handler, midUri, "module mid; leaf u_leaf_a(); endmodule\n");

        // expand both parents' instance levels
        Request(handler, "rtl/reparse", new
        {
            uri = midUri,
            parentUri = aUri,
            instancePathSegments = new[] { "u_mid_a" },
        });
        Request(handler, "rtl/reparse", new
        {
            uri = midUri,
            parentUri = bUri,
            instancePathSegments = new[] { "u_mid_b" },
        });
        core.WaitForPendingLevelParses();

        Notify(handler, "textDocument/didChange", new
        {
            textDocument = new { uri = midUri, version = 2 },
            contentChanges = new[]
            {
                new { text = "module mid; leaf u_leaf_a(); leaf u_leaf_b(); endmodule\n" },
            },
        });

        JsonElement levelA = Request(handler, "rtl/hierarchy", new
        {
            expandToken = ExpandToken.ForInstance(aUri, new[] { "u_mid_a" }),
        });
        JsonElement levelB = Request(handler, "rtl/hierarchy", new
        {
            expandToken = ExpandToken.ForInstance(bUri, new[] { "u_mid_b" }),
        });

        Assert.Equal(new[] { "u_leaf_a", "u_leaf_b" }, Labels(levelA));
        Assert.Equal(new[] { "u_leaf_a", "u_leaf_b" }, Labels(levelB));
    }
}
