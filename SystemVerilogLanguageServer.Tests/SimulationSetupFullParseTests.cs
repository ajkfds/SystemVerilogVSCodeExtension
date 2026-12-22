using System;
using System.IO;
using System.Text.Json;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The Simulation Setup row must describe the WHOLE design, not just the levels
/// the user happened to click.
/// </summary>
/// <remarks>
/// <para>
/// <b>The bug this pins.</b> The collector walks the instance tree, and an
/// instance node carries its parameter-overridden parse only once it has been
/// EXPANDED (<c>VerilogInstanceItem.ParsedResult</c> starts null). A design the
/// user had not clicked through therefore looked empty below the top file, and
/// the compile list came back silently short - the worst kind of wrong, because
/// nothing in the answer says a file is missing.
/// </para>
/// <para>
/// <b>What the row does now.</b> It parses the hierarchy down to the leaves,
/// synchronously, before collecting. These tests drive only the menu invocation -
/// no <c>rtl/reparse</c>, no tree expansion - so a passing test means the row
/// completed the parse itself.
/// </para>
/// </remarks>
public class SimulationSetupFullParseTests : IDisposable
{
    private readonly string _root;

    public SimulationSetupFullParseTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_simfull_" + Guid.NewGuid().ToString("N"));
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
        // The preparation runs in the background (see WorkspacePreparationTestWait).
        WorkspacePreparationTestWait.WaitForPrepared(handler);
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

    private static string SimulationSetupText(LspHandler handler, string topPath, string label)
    {
        JsonElement invoked = Request(handler, "rtl/hierarchyMenuInvoke", new
        {
            id = SystemVerilogCore.Menus.HierarchyMenuCatalog.MenuId.SimulationSetup,
            kind = "file",
            uri = new Uri(topPath).AbsoluteUri,
            label,
        });
        return invoked.GetProperty("text").GetString() ?? string.Empty;
    }

    /// <summary>
    /// Three levels of instantiation, never expanded. The bottom file must still
    /// be in the compile list.
    /// </summary>
    [Fact]
    public void ADepthThreeDesign_IsListedWithoutAnyExpansion()
    {
        File.WriteAllText(Path.Combine(_root, "leaf.sv"),
            "module leaf; endmodule\n");
        File.WriteAllText(Path.Combine(_root, "mid.sv"),
            "module mid;\n  leaf u_leaf();\nendmodule\n");
        string topPath = Path.Combine(_root, "top.sv");
        File.WriteAllText(topPath,
            "module top;\n  mid u_mid();\nendmodule\n");

        LspHandler handler = CreateHandler();
        string text = SimulationSetupText(handler, topPath, "top");

        Assert.Contains("top: top", text);
        Assert.Contains("top.sv", text);
        Assert.Contains("mid.sv", text);
        // The deepest file is the one the old behaviour missed: nothing had
        // expanded u_mid, so its parse result was null and the walk stopped.
        Assert.Contains("leaf.sv", text);
    }

    /// <summary>
    /// The walk really parses the INSTANCE tree, not just the files: after the
    /// row is invoked, the instance nodes carry their own parse results.
    /// </summary>
    /// <remarks>
    /// This is the difference the change is about. A file-level parse leaves
    /// <c>VerilogInstanceItem.ParsedResult</c> null (it is filled on expansion),
    /// and the collector reads that field - so a file-level parse is not a
    /// substitute, however many files it covers.
    /// </remarks>
    [Fact]
    public void InvokingTheRow_ParsesTheInstanceNodes()
    {
        File.WriteAllText(Path.Combine(_root, "leaf.sv"), "module leaf; endmodule\n");
        File.WriteAllText(Path.Combine(_root, "mid.sv"),
            "module mid;\n  leaf u_leaf();\nendmodule\n");
        string topPath = Path.Combine(_root, "top.sv");
        File.WriteAllText(topPath, "module top;\n  mid u_mid();\nendmodule\n");

        InMemorySystemVerilogCore core = new();
        LspHandler handler = new(core);
        string initialize = JsonSerializer.Serialize(new
        {
            processId = 1,
            rootUri = new Uri(_root).AbsoluteUri,
            capabilities = new { },
        });
        using (JsonDocument doc = JsonDocument.Parse(initialize))
        {
            handler.TryHandleRequest("initialize", doc.RootElement, default, out _);
        }
        // The scan runs in the background now, so the files are not registered
        // yet when initialize returns.
        WorkspacePreparationTestWait.WaitForPrepared(handler);

        // Before: the instance tree has not been walked.
        InMemoryFile top = FindFile(core, topPath);
        Assert.Null(FirstInstance(top)?.ParsedResult);

        SimulationSetupText(handler, topPath, "top");

        // After: the instance nodes were parsed, including the nested one.
        SystemVerilogCore.Data.VerilogInstanceItem? mid = FirstInstance(top);
        Assert.NotNull(mid);
        Assert.NotNull(mid!.ParsedResult);

        InMemoryFile midFile = FindFile(core, Path.Combine(_root, "mid.sv"));
        SystemVerilogCore.Data.VerilogInstanceItem? leaf = FirstInstance(midFile);
        Assert.NotNull(leaf);
        Assert.NotNull(leaf!.ParsedResult);
    }

    private static InMemoryFile FindFile(InMemorySystemVerilogCore core, string path)
    {
        InMemoryFile? found = core.FindFileByUri(new Uri(path).AbsoluteUri);
        Assert.NotNull(found);
        return found!;
    }

    /// <summary>The first instance child of <paramref name="file"/>'s tree node.</summary>
    private static SystemVerilogCore.Data.VerilogInstanceItem? FirstInstance(InMemoryFile file)
    {
        foreach (SystemVerilogCore.Tree.IVerilogTreeNode child in
                 file.GetTreeNodeChildrenPublic(file.CreateTreeNode()))
        {
            if (child is SystemVerilogCore.Data.VerilogInstanceItem instance) return instance;
        }
        return null;
    }

    /// <summary>
    /// A design with no instantiation at all still answers, and does not walk
    /// anything: the row must not become slower for the trivial case.
    /// </summary>
    [Fact]
    public void ADesignWithoutInstantiations_StillAnswers()
    {
        string topPath = Path.Combine(_root, "top.sv");
        File.WriteAllText(topPath, "module top; endmodule\n");

        LspHandler handler = CreateHandler();
        string text = SimulationSetupText(handler, topPath, "top");

        Assert.Contains("top: top", text);
        Assert.Contains("top.sv", text);
    }

    /// <summary>
    /// Opening the node MENU must not parse the design: the whole-hierarchy walk
    /// belongs to invoking the row, not to listing the rows.
    /// </summary>
    /// <remarks>
    /// The walk is expensive (every module below the top), and a user opens the
    /// menu to look at what is available. Running it there would put a full
    /// design parse behind a right click.
    /// </remarks>
    [Fact]
    public void OpeningTheMenu_DoesNotParseTheHierarchy()
    {
        File.WriteAllText(Path.Combine(_root, "leaf.sv"), "module leaf; endmodule\n");
        File.WriteAllText(Path.Combine(_root, "mid.sv"),
            "module mid;\n  leaf u_leaf();\nendmodule\n");
        string topPath = Path.Combine(_root, "top.sv");
        File.WriteAllText(topPath, "module top;\n  mid u_mid();\nendmodule\n");

        LspHandler handler = CreateHandler();

        // Only BUILD the menu (rtl/hierarchyMenu), never invoke a row.
        JsonElement menu = Request(handler, "rtl/hierarchyMenu", new
        {
            kind = "file",
            uri = new Uri(topPath).AbsoluteUri,
            label = "top",
        });
        Assert.True(menu.TryGetProperty("entries", out _), "the menu must answer");

        // The instance tree is still unparsed, so the deep file has no instance
        // node with a result yet. Reading the setup would now parse; here the
        // assertion is simply that the menu itself did not.
        Assert.DoesNotContain(
            "simulation setup: parsed",
            string.Join("\n", DrainLogs()));
    }

    private static System.Collections.Generic.List<string> DrainLogs()
    {
        System.Collections.Generic.List<SystemVerilogCore.LogEntry> entries = new();
        SystemVerilogCore.Global.Drain(entries, 500);
        System.Collections.Generic.List<string> lines = new();
        foreach (SystemVerilogCore.LogEntry entry in entries) lines.Add(entry.Message);
        return lines;
    }
}
