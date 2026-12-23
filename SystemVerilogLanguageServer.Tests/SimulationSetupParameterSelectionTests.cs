using System;
using System.IO;
using System.Text.Json;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The compile list must be collected from each instance's
/// PARAMETER-APPLIED parse, not from the declaring file's plain parse.
/// </summary>
/// <remarks>
/// <para>
/// <b>The defect this pins.</b> <c>SimulationSetup</c> already walked the same
/// module once per parameter set (the walk's identity is
/// <c>ParsedDocument.KeyGenerator</c>, which carries the overrides), but it read
/// the FILE's plain parse for every one of those walks. That parse carries the
/// DECLARED defaults, so <c>child #(.W(4)) u_a()</c> and
/// <c>child #(.W(8)) u_b()</c> were both walked as <c>W = 8</c>: the
/// <c>generate if</c> branch selected by <c>W == 4</c> was never read, and the
/// files under it were missing from the compile list - with nothing in the
/// answer saying so.
/// </para>
/// <para>
/// <b>Why a whole-handler test.</b> The bug only shows when a real parse with
/// the overrides applied exists (or can be produced): the fix reads it from the
/// instance cache, and produces it on demand when the cache is cold. Both paths
/// are exercised here, and no <c>rtl/reparse</c> is sent first, so the cache is
/// cold at the moment the row runs.
/// </para>
/// </remarks>
public class SimulationSetupParameterSelectionTests : IDisposable
{
    private readonly string _root;

    public SimulationSetupParameterSelectionTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_simsel_" + Guid.NewGuid().ToString("N"));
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
        // The workspace scan runs in the background (see WorkspacePreparationTestWait).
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

    /// <summary>
    /// Invokes the Simulation Setup row on <paramref name="topPath"/> and returns
    /// the text it produced (empty when the row could not collect a setup).
    /// </summary>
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
    /// A module whose <c>generate if</c> selects a different dependency per
    /// parameter value: both branches' files must be in the compile list.
    /// </summary>
    /// <remarks>
    /// The default is <c>W = 8</c>, and the FIRST instantiation overrides it to
    /// 4. Reading the plain parse for both walks therefore loses
    /// <c>narrow_dep.sv</c>; reading each instance's own parse finds both.
    /// </remarks>
    [Fact]
    public void TwoInstancesWithDifferentOverrides_CollectBothGenerateBranches()
    {
        File.WriteAllText(Path.Combine(_root, "narrow_dep.sv"), "module narrow_dep; endmodule\n");
        File.WriteAllText(Path.Combine(_root, "wide_dep.sv"), "module wide_dep; endmodule\n");
        File.WriteAllText(Path.Combine(_root, "child.sv"),
            "module child #(parameter int W = 8);\n" +
            "  generate\n" +
            "    if (W == 4) begin : g_narrow\n" +
            "      narrow_dep u_dep();\n" +
            "    end else begin : g_wide\n" +
            "      wide_dep u_dep();\n" +
            "    end\n" +
            "  endgenerate\n" +
            "endmodule\n");
        string topPath = Path.Combine(_root, "top.sv");
        File.WriteAllText(topPath,
            "module top;\n" +
            "  child #(.W(4)) u_narrow();\n" +
            "  child #(.W(8)) u_wide();\n" +
            "endmodule\n");

        LspHandler handler = CreateHandler();
        string text = SimulationSetupText(handler, topPath, "top");

        Assert.Contains("top: top", text);
        // The W=8 branch is what the declared defaults select, so it was always
        // collected; the W=4 branch is the one the defect dropped.
        Assert.Contains("wide_dep.sv", text);
        Assert.Contains("narrow_dep.sv", text);
    }

    /// <summary>
    /// The reverse direction: a single instance that overrides the parameter
    /// away from the declared default must be collected as ITSELF, so the branch
    /// the default would have selected must NOT appear.
    /// </summary>
    /// <remarks>
    /// Without this, "collect every branch" (or "read the plain parse and also
    /// walk it once more") would pass the test above while still being wrong:
    /// the answer has to describe the design the overrides produce.
    /// </remarks>
    [Fact]
    public void AnOverriddenInstance_DoesNotCollectTheDefaultBranch()
    {
        File.WriteAllText(Path.Combine(_root, "narrow_dep.sv"), "module narrow_dep; endmodule\n");
        File.WriteAllText(Path.Combine(_root, "wide_dep.sv"), "module wide_dep; endmodule\n");
        File.WriteAllText(Path.Combine(_root, "child.sv"),
            "module child #(parameter int W = 8);\n" +
            "  generate\n" +
            "    if (W == 4) begin : g_narrow\n" +
            "      narrow_dep u_dep();\n" +
            "    end else begin : g_wide\n" +
            "      wide_dep u_dep();\n" +
            "    end\n" +
            "  endgenerate\n" +
            "endmodule\n");
        string topPath = Path.Combine(_root, "top.sv");
        File.WriteAllText(topPath,
            "module top;\n" +
            "  child #(.W(4)) u_narrow();\n" +
            "endmodule\n");

        LspHandler handler = CreateHandler();
        string text = SimulationSetupText(handler, topPath, "top");

        Assert.Contains("narrow_dep.sv", text);
        Assert.DoesNotContain("wide_dep.sv", text);
    }

    /// <summary>
    /// A collection that cannot describe the design must produce NO setup, not a
    /// short one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The refusal is the point.</b> A backend that receives a short file list
    /// cannot tell it is short, so a plausible-looking wrong answer is worse than
    /// no answer. The reason is written to <c>Messages</c> (and the log), so
    /// "why is there no answer" stays answerable.
    /// </para>
    /// <para>
    /// The state is real, not injected: an INDEX parse (the hierarchy's first
    /// load) stops at the building-block header, so its bodies - and every
    /// instantiation in them - were never read. Walking that would report the
    /// module as having no dependencies at all, which is exactly the silent
    /// short answer this rule forbids.
    /// </para>
    /// </remarks>
    [Fact]
    public void AnIndexOnlyParse_IsRefusedRatherThanWalkedAsEmpty()
    {
        InMemorySystemVerilogCore core = new();
        InMemoryProject project = (InMemoryProject)core.GetOrCreateProjectPublic("simsel_index");
        project.SetPluginRootPath(_root);

        File.WriteAllText(Path.Combine(_root, "wide_dep.sv"), "module wide_dep; endmodule\n");
        string topPath = Path.Combine(_root, "top.sv");
        File.WriteAllText(topPath,
            "module top;\n  wide_dep u_dep();\nendmodule\n");

        InMemoryFile top = Add(project, "top.sv");
        Add(project, "wide_dep.sv");

        // Index only: the names are known, the bodies are not.
        LspHandler.IndexFilesForTest(new[] { top }, System.Threading.CancellationToken.None);

        SystemVerilogCore.Data.SimulationSetup? setup =
            SystemVerilogCore.Data.SimulationSetup.Create(top, "top");

        // Asserted as a bool, not Assert.Null: a setup is a cyclic graph
        // (RootSetup / ProjectSetups point at each other), so xUnit's failure
        // formatting of a non-null one overflows the stack and takes the test
        // host down - which would hide the real failure.
        Assert.True(setup == null,
            "an index parse must not be walked as if it had no instantiations");
    }

    private InMemoryFile Add(InMemoryProject project, string name)
    {
        string path = Path.Combine(_root, name);
        string text = File.ReadAllText(path);
        project.AddOrUpdateFile(new Uri(path).AbsoluteUri, path, text, true);
        return (InMemoryFile)project.FindFile(new Uri(path).AbsoluteUri)!;
    }
}
