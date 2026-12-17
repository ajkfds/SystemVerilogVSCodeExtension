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
    /// Invoking it parses the design and reports what it did.
    /// </summary>
    /// <remarks>
    /// The report is what the client shows (the row returns text, not a client
    /// operation), so a row that parsed silently would look like it did nothing.
    /// </remarks>
    [Fact]
    public void InvokingIt_ParsesTheHierarchyAndReportsTheCount()
    {
        WriteThreeLevelDesign(out string topPath);

        LspHandler handler = CreateHandler();
        JsonElement invoked = Request(handler, "rtl/hierarchyMenuInvoke", new
        {
            id = SystemVerilogCore.Menus.HierarchyMenuCatalog.MenuId.ParseAllItems,
            kind = "file",
            uri = new Uri(topPath).AbsoluteUri,
            label = "top",
            fsPath = topPath,
        });

        string text = invoked.GetProperty("text").GetString() ?? string.Empty;
        Assert.Contains("Parsed", text);
        // Two instances exist (u_mid, u_leaf), so the report must not say 0.
        Assert.DoesNotContain("Parsed 0", text);
        // It must not answer with an error for a design that parses fine.
        Assert.Equal(JsonValueKind.Null, invoked.GetProperty("message").ValueKind);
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
