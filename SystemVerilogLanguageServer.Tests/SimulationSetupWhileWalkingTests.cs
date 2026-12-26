using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The Simulation Setup row must RETURN, even while a background hierarchy walk
/// is running.
/// </summary>
/// <remarks>
/// <para>
/// <b>The reported symptom.</b> Simulation Setup sometimes never comes back: the
/// row runs and no answer arrives.
/// </para>
/// <para>
/// <b>Why this can hang.</b> The row walks the whole design synchronously on the
/// LSP request thread, and every level it lists goes through
/// <c>InMemoryFile.GetTreeNodeChildren</c>, which takes ONE process-wide lock
/// (<c>_hierarchyUpdateSemaphore</c>). A background walk
/// (<c>StartHierarchyWalk</c>, started by a click) lists levels through the same
/// lock - and, before each level, calls <c>WaitForForegroundHierarchy</c> while
/// it is NOT holding it. The two therefore interleave, and the row's walk can
/// spend its whole time queueing behind the background walk's per-level parses.
/// </para>
/// <para>
/// <b>What is asserted.</b> Not "it is fast" - a whole-design parse is slow by
/// nature - but that it COMPLETES within a generous bound while a background
/// walk is competing for the same lock. A hang shows up as a timeout, which is
/// the failure the user reported.
/// </para>
/// </remarks>
public class SimulationSetupWhileWalkingTests : IDisposable
{
    private readonly string _root;

    public SimulationSetupWhileWalkingTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_simwalk_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
    }

    private LspHandler CreateHandler()
    {
        InMemorySystemVerilogCore core = new();
        LspHandler handler = new(core);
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
        string json = JsonSerializer.Serialize(parameters);
        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.True(handler.TryHandleRequest(method, doc.RootElement, default, out object? result));
        return JsonDocument.Parse(JsonSerializer.Serialize(result)).RootElement;
    }

    /// <summary>
    /// A chain deep enough that a background walk is still busy while the row
    /// runs: top -> mid -> leaf, repeated across several tops.
    /// </summary>
    private void WriteDesign(int tops, int depth)
    {
        for (int t = 0; t < tops; t++)
        {
            for (int d = 0; d < depth; d++)
            {
                string name = "m" + t + "_" + d;
                string next = "m" + t + "_" + (d + 1);
                string text = d == depth - 1
                    ? "module " + name + "; endmodule\n"
                    : "module " + name + ";\n  " + next + " u_next();\nendmodule\n";
                File.WriteAllText(Path.Combine(_root, name + ".sv"), text);
            }
        }
    }

    /// <summary>
    /// The row completes while a background walk competes for the tree lock.
    /// </summary>
    /// <remarks>
    /// The background walk is started exactly as a click starts it
    /// (<c>StartHierarchyWalk</c>) and is deliberately left running; the row is
    /// then invoked on this thread. If the two deadlock, this test times out -
    /// which is the reported failure.
    /// </remarks>
    [Fact]
    public void TheRow_CompletesWhileABackgroundWalkRuns()
    {
        WriteDesign(tops: 6, depth: 6);
        LspHandler handler = CreateHandler();
        string topPath = Path.Combine(_root, "m0_0.sv");

        // A click on a deep node starts the background walk (cancellable, yields
        // to foreground requests).
        System.Reflection.FieldInfo? coreField = typeof(LspHandler).GetField(
            "_core", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        Assert.NotNull(coreField);
        InMemorySystemVerilogCore core =
            (InMemorySystemVerilogCore)coreField!.GetValue(handler)!;
        core.BackgroundHierarchyWalkEnabled = true;
        core.StartHierarchyWalk(new InMemorySystemVerilogCore.HierarchyWalkRoot
        {
            Uri = new Uri(topPath).AbsoluteUri,
        });

        // Invoke the row. It must ANSWER; a hang would block this thread and the
        // test would be killed by xUnit's timeout rather than failing an assert.
        Task<string> row = Task.Run(() => SimulationSetupText(handler, topPath));
        bool finished = row.Wait(TimeSpan.FromSeconds(60));
        Assert.True(finished,
            "Simulation Setup did not return while a background hierarchy walk was running");
        Assert.False(string.IsNullOrEmpty(row.Result),
            "the row must answer with the compile list, not an empty result");
    }

    private static string SimulationSetupText(LspHandler handler, string topPath)
    {
        JsonElement invoked = Request(handler, "rtl/hierarchyMenuInvoke", new
        {
            id = SystemVerilogCore.Menus.HierarchyMenuCatalog.MenuId.SimulationSetup,
            kind = "file",
            uri = new Uri(topPath).AbsoluteUri,
            label = "m0_0",
            fsPath = topPath,
        });
        return invoked.GetProperty("text").GetString() ?? string.Empty;
    }
}
