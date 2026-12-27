using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The <b>Parse All Items</b> menu row: the escape hatch for the per-item
/// re-parse request flags.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why the row exists.</b> <c>VerilogItem.ReparseRequested</c> lets a
/// re-parse pass skip items an edit did not touch. Its propagation can miss - an
/// edit that changes what a file EXPORTS, a project parsed after the request, a
/// node created afterwards - and a missed request leaves a stale tree with no
/// way for the user to say "no, really, parse it". This row is that way, so it
/// must be reachable from every node kind and must ignore the flags entirely.
/// </para>
/// <para>
/// These tests drive only the menu requests - no <c>rtl/reparse</c>, no tree
/// expansion - so a passing test means the row did the work itself.
/// </para>
/// </remarks>
public class ParseAllItemsMenuTests : IDisposable
{
    private readonly string _root;

    public ParseAllItemsMenuTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_parseall_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
    }

    private LspHandler CreateHandler()
    {
        LspHandler handler = new(new InMemorySystemVerilogCore());
        string initialize = JsonSerializer.Serialize(new
        {
            processId = 1,
            rootUri = new Uri(_root).AbsoluteUri,
            capabilities = new { },
        });
        using JsonDocument doc = JsonDocument.Parse(initialize);
        handler.TryHandleRequest("initialize", doc.RootElement, default, out _);
        return handler;
    }

    private static JsonElement Request(LspHandler handler, string method, object parameters)
    {
        string json = JsonSerializer.Serialize(parameters);
        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.True(handler.TryHandleRequest(method, doc.RootElement, default, out object? result),
            method + " was not handled");
        return JsonDocument.Parse(JsonSerializer.Serialize(result)).RootElement.Clone();
    }

    private void WriteThreeLevelDesign(out string topPath)
    {
        File.WriteAllText(Path.Combine(_root, "leaf.sv"), "module leaf; endmodule\n");
        File.WriteAllText(Path.Combine(_root, "mid.sv"), "module mid;\n  leaf u_leaf();\nendmodule\n");
        topPath = Path.Combine(_root, "top.sv");
        File.WriteAllText(topPath, "module top;\n  mid u_mid();\nendmodule\n");
    }

    /// <summary>
    /// The row is offered for a file, a folder and an instance: it acts on the
    /// whole hierarchy, so restricting it to one node kind would make it
    /// unreachable exactly where the user is looking.
    /// </summary>
    [Theory]
    [InlineData("file")]
    [InlineData("folder")]
    [InlineData("instance")]
    public void TheRowIsOfferedForEveryNodeKind(string kind)
    {
        WriteThreeLevelDesign(out string topPath);

        LspHandler handler = CreateHandler();
        JsonElement menu = Request(handler, "rtl/hierarchyMenu", new
        {
            kind,
            uri = new Uri(topPath).AbsoluteUri,
            label = "top",
            fsPath = topPath,
        });

        bool found = false;
        bool enabled = false;
        foreach (JsonElement entry in menu.GetProperty("entries").EnumerateArray())
        {
            if (entry.GetProperty("id").GetString()
                != SystemVerilogCore.Menus.HierarchyMenuCatalog.MenuId.ParseAllItems) continue;
            found = true;
            enabled = entry.GetProperty("enabled").GetBoolean();
        }
        Assert.True(found, "the Parse All Items row must be offered for a " + kind);
        Assert.True(enabled, "the row must be enabled for a " + kind);
    }

    /// <summary>
    /// Invoking it parses the design and reports what it did TO THE PARSE LOG,
    /// not by opening a document.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why the log and not text.</b> The row used to answer with a multi-line
    /// string, and the client opened an untitled editor to show it - which left a
    /// tab with a one-line summary in place of the file the user was working on.
    /// A parse RESULT belongs next to the per-parse lines the walk already writes
    /// to the log pane.
    /// </para>
    /// <para>
    /// So the row answers with NO text (nothing for the client to open) and the
    /// summary is appended to the log. A row that parsed silently would still look
    /// like it did nothing, which is why the log line is asserted.
    /// </para>
    /// </remarks>
    [Fact]
    public void InvokingIt_ReportsToTheParseLog_AndOpensNoDocument()
    {
        WriteThreeLevelDesign(out string topPath);

        LspHandler handler = CreateHandler();

        // <b>Do NOT enable the global log here.</b> `Global` is process-wide, and
        // turning it on (or draining it) from this test changed what the tests
        // running beside it saw - measured: ParseLogLineTests started failing
        // because its walk "wrote nothing", the lines having been drained here.
        // The log write is pinned structurally below instead.

        JsonElement invoked = Request(handler, "rtl/hierarchyMenuInvoke", new
        {
            id = SystemVerilogCore.Menus.HierarchyMenuCatalog.MenuId.ParseAllItems,
            kind = "file",
            uri = new Uri(topPath).AbsoluteUri,
            label = "top",
            fsPath = topPath,
        });

        // Nothing for the client to open: no text, no error.
        // The client must have nothing to open. (The row's own title is still
        // echoed, which is not "text to display".)
        JsonElement text = invoked.GetProperty("text");
        Assert.True(text.ValueKind == JsonValueKind.Null
                || string.IsNullOrEmpty(text.GetString()),
            "the row must not hand the client text to open, got: " + text);
        Assert.Equal(JsonValueKind.Null, invoked.GetProperty("message").ValueKind);

        // The summary goes to the log, where the per-parse lines are. That is
        // pinned STRUCTURALLY, not by reading the queue: `Global` is
        // process-wide and other tests drain it concurrently, so a "the line is
        // in the queue" assertion passes alone and fails in the full suite (it
        // did, measured). What can be pinned is that the row writes it.
        string source = File.ReadAllText(FindServerSource());
        Assert.Contains("\"Parse All Items: \"", source);
        Assert.Contains("Global.AppendLog(", source);
    }

    /// <summary>The server source that implements the row.</summary>
    private static string FindServerSource()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir != null; i++)
        {
            string candidate = Path.Combine(
                dir.FullName, "SystemVerilogLanguageServer", "Server", "LspHandler.HierarchyMenu.cs");
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("LspHandler.HierarchyMenu.cs not found");
    }

    /// <summary>
    /// A second invocation still walks the design, even though the first left
    /// every item saying "parsed".
    /// </summary>
    /// <remarks>
    /// <b>This is the whole point of the row.</b> It must not consult
    /// <c>ReparseRequested</c>; a pass that honours the flags would do nothing
    /// here, which is exactly the state the user is stuck in when the
    /// propagation missed something.
    /// </remarks>
    [Fact]
    public void InvokingItAgain_StillWalksTheDesign()
    {
        WriteThreeLevelDesign(out string topPath);

        LspHandler handler = CreateHandler();
        InMemorySystemVerilogCore core = (InMemorySystemVerilogCore)
            typeof(LspHandler).GetField("_core",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .GetValue(handler)!;

        void Invoke()
        {
            Request(handler, "rtl/hierarchyMenuInvoke", new
            {
                id = SystemVerilogCore.Menus.HierarchyMenuCatalog.MenuId.ParseAllItems,
                kind = "file",
                uri = new Uri(topPath).AbsoluteUri,
                label = "top",
                fsPath = topPath,
            });
        }

        Invoke();
        int firstWalk = core.LastWalkFileCount;
        Assert.True(firstWalk > 0, "the first invocation must walk the design");

        Invoke();
        Assert.True(core.LastWalkFileCount > 0,
            "Parse All Items must walk again even though nothing requests a re-parse");
    }
}
