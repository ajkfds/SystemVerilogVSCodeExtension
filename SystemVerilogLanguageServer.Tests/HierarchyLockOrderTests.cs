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
/// The hierarchy lock and the per-file build lock must never be taken in both
/// orders, or two threads deadlock.
/// </summary>
/// <remarks>
/// <para>
/// <b>The reported symptom.</b> Simulation Setup runs and never returns.
/// </para>
/// <para>
/// <b>The cycle.</b> Two locks are involved:
/// </para>
/// <list type="bullet">
/// <item><c>_hierarchyUpdateSemaphore</c> - process-wide, taken by every
///   hierarchy listing (<c>GetTreeNodeChildren</c>);</item>
/// <item><c>_buildLock</c> - per file, taken while that file's symbols are
///   rebuilt.</item>
/// </list>
/// <para>
/// A listing takes the semaphore and then reaches back into <c>_buildLock</c>
/// (it parses instances). The parser takes <c>_buildLock</c> and, through
/// <c>FindInstanceItem</c>, used to reach back into the semaphore. Two threads
/// doing that at once is a classic ABBA deadlock, and the Simulation Setup row
/// is the caller that parks - it walks the whole design on the request thread.
/// </para>
/// <para>
/// <b>Why this test drives it directly.</b> A deadlock is not reliably reachable
/// through the public entry points (it needs the two threads to be inside their
/// first critical section at the same instant), so the two orders are exercised
/// on purpose, repeatedly. Without the fix the pair of tasks does not finish.
/// </para>
/// </remarks>
public class HierarchyLockOrderTests : IDisposable
{
    private readonly string _root;

    public HierarchyLockOrderTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_lockorder_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
    }

    private (LspHandler Handler, InMemorySystemVerilogCore Core, string TopPath) CreateDesign()
    {
        string leafPath = Path.Combine(_root, "leaf.sv");
        File.WriteAllText(leafPath, "module leaf; endmodule\n");
        string midPath = Path.Combine(_root, "mid.sv");
        File.WriteAllText(midPath, "module mid;\n  leaf u_leaf();\nendmodule\n");
        string topPath = Path.Combine(_root, "top.sv");
        string topText = "module top;\n  mid u_mid();\nendmodule\n";
        File.WriteAllText(topPath, topText);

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
        WorkspacePreparationTestWait.WaitForPrepared(handler);
        return (handler, core, topPath);
    }

    private static JsonElement Request(LspHandler handler, string method, object parameters)
    {
        string json = JsonSerializer.Serialize(parameters);
        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.True(handler.TryHandleRequest(method, doc.RootElement, default, out object? result));
        return JsonDocument.Parse(JsonSerializer.Serialize(result)).RootElement;
    }

    /// <summary>
    /// The Simulation Setup row finishes while hierarchy listings run on another
    /// thread - the interleaving that deadlocked.
    /// </summary>
    /// <remarks>
    /// Both sides do real work on the same design: the row walks the whole
    /// hierarchy, and the other thread lists levels (which is what takes the
    /// semaphore and parses instances). Repeated, so a rare interleaving is
    /// actually reached rather than hoped for.
    /// </remarks>
    [Fact]
    public void TheRowAndListings_DoNotDeadlock()
    {
        var design = CreateDesign();
        string topUri = new Uri(design.TopPath).AbsoluteUri;

        using CancellationTokenSource stop = new();
        Exception? listFailure = null;

        // A second thread keeps listing the top level: that takes the hierarchy
        // semaphore, which is one half of the cycle.
        Task lister = Task.Run(() =>
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    try
                    {
                        Request(design.Handler, "rtl/hierarchy", new
                        {
                            expandToken = SystemVerilogLanguageServer.ExpandToken.ForFile(topUri),
                        });
                    }
                    catch (Exception) { /* a failed listing is not the point here */ }
                }
            }
            catch (Exception ex) { listFailure = ex; }
        });

        // The row runs on THIS thread, several times: each run walks the design
        // and takes the other half of the cycle.
        try
        {
            for (int i = 0; i < 5; i++)
            {
                Task<string> row = Task.Run(() => Request(design.Handler,
                    "rtl/hierarchyMenuInvoke", new
                    {
                        id = SystemVerilogCore.Menus.HierarchyMenuCatalog.MenuId.SimulationSetup,
                        kind = "file",
                        uri = topUri,
                        label = "top",
                        fsPath = design.TopPath,
                    }).GetProperty("text").GetString() ?? string.Empty);

                Assert.True(row.Wait(TimeSpan.FromSeconds(60)),
                    "Simulation Setup did not return while hierarchy listings were running"
                    + " (iteration " + i + ")");
            }
        }
        finally
        {
            stop.Cancel();
            lister.Wait(TimeSpan.FromSeconds(30));
        }

        Assert.Null(listFailure);
    }

    /// <summary>
    /// The parser must not take the hierarchy lock: it already holds the file's
    /// build lock, which the hierarchy path reaches for.
    /// </summary>
    /// <remarks>
    /// Pinned structurally, because the deadlock itself needs an unlucky
    /// interleaving: <c>FindInstanceItem</c> (called from the parser) must read
    /// the children that already exist, not ask for them through the path that
    /// serialises listings.
    /// </remarks>
    [Fact]
    public void TheParserLookup_DoesNotTakeTheHierarchyLock()
    {
        string? dir = AppContext.BaseDirectory;
        string? path = null;
        for (int i = 0; i < 8 && dir != null; i++)
        {
            string candidate = Path.Combine(
                dir, "SystemVerilogLanguageServer", "Server", "InMemorySystemVerilogCore.cs");
            if (File.Exists(candidate)) { path = candidate; break; }
            dir = Path.GetDirectoryName(dir);
        }
        Assert.NotNull(path);
        string text = File.ReadAllText(path!);

        int method = text.IndexOf("public object? FindInstanceItem(string name)", StringComparison.Ordinal);
        Assert.True(method >= 0, "FindInstanceItem is missing");
        int end = text.IndexOf("/// <summary>", method + 10, StringComparison.Ordinal);
        Assert.True(end > method, "could not delimit FindInstanceItem");
        string body = text.Substring(method, end - method);

        // It builds the children WITHOUT the hierarchy lock ...
        Assert.Contains("GetTreeNodeChildrenNoLock(", body);
        // ... and never takes the locked path, which is the other half of the
        // cycle.
        Assert.DoesNotContain("GetTreeNodeChildren(", body);
        Assert.DoesNotContain("GetTreeNodeChildrenFromCurrentParse(", body);
    }
}
