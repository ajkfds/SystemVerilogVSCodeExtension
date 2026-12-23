using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// A file arriving / changing / leaving must invalidate the hierarchy state,
/// INCLUDING the parameter-overridden instance parse cache.
/// </summary>
/// <remarks>
/// <para>
/// <b>The two caches were separate.</b> The walk's "this file is at its leaves"
/// marker was already generation-stamped, and <c>ReparseUnresolved</c> already
/// re-parsed files that reported an unresolved name - but the instance parse
/// cache (<c>GetInstancedParsedDocument</c>, keyed by project + path + module +
/// overrides) was not. Its key contains no text, so it could not see a
/// DEPENDENCY change at all: an instance parsed before the dependency arrived
/// kept serving the old tree, which is why "adding the file did not change the
/// hierarchy" and the unresolved entries stayed.
/// </para>
/// <para>
/// <b>Why these drive the handler.</b> The invalidation has to happen on the
/// path the client actually uses (a watched-file notification), not only when a
/// test calls the cache directly. Both the standard Simulation Setup row and the
/// wrapper's analysis hook read the same cache, so both are covered by fixing
/// the cache.
/// </para>
/// </remarks>
public class DependencyInvalidationTests : IDisposable
{
    private readonly string _root;

    public DependencyInvalidationTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_depinv_" + Guid.NewGuid().ToString("N"));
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

    private static void Send(LspHandler handler, string method, object parameters)
    {
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(parameters));
        Assert.True(handler.TryHandleNotification(method, doc.RootElement, default),
            method + " was not handled");
    }

    private static JsonElement Request(LspHandler handler, string method, object parameters)
    {
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(parameters));
        Assert.True(handler.TryHandleRequest(method, doc.RootElement, default, out object? result),
            method + " was not handled");
        return JsonDocument.Parse(JsonSerializer.Serialize(result)).RootElement.Clone();
    }

    private static InMemoryFile Find(InMemorySystemVerilogCore core, string path)
    {
        InMemoryFile? file = core.FindFileByUri(new Uri(path).AbsoluteUri);
        Assert.NotNull(file);
        return file!;
    }

    /// <summary>
    /// The cached parameter-overridden parse, read through the CONTRACT (the
    /// host implements it explicitly, which is the path every reader uses).
    /// </summary>
    private static SystemVerilogCore.Parsing.IParsedDocument? CachedInstance(
        InMemoryFile file, string key)
        => ((SystemVerilogCore.Documents.IVerilogSourceFile)file)
            .GetInstancedParsedDocument(key);

    /// <summary>
    /// The instance parse cache is keyed WITHOUT the text, so a change to another
    /// file of the project has to expire it - otherwise a parameter-overridden
    /// instance keeps describing a design that no longer exists.
    /// </summary>
    /// <remarks>
    /// This is the core of the report: the cache and the "tree is current"
    /// marker were invalidated by different mechanisms, and only the marker
    /// noticed a dependency change.
    /// </remarks>
    [Fact]
    public void AddingAFile_ExpiresTheInstanceParseCache()
    {
        File.WriteAllText(Path.Combine(_root, "child.sv"),
            "module child #(parameter int W = 8);\n  leaf u_leaf();\nendmodule\n");
        string topPath = Path.Combine(_root, "top.sv");
        File.WriteAllText(topPath,
            "module top;\n  child #(.W(4)) u_child();\nendmodule\n");

        LspHandler handler = CreateHandler(out InMemorySystemVerilogCore core);
        InMemoryFile child = Find(core, Path.Combine(_root, "child.sv"));

        // Warm the cache the way the real caller does: run the row, which walks
        // the design and parses each instance with its overrides.
        _ = SimulationSetupText(handler, topPath);
        Assert.True(CachedInstanceCount(child) > 0,
            "the row must have parsed the instance and cached the result");

        // A dependency arrives.
        File.WriteAllText(Path.Combine(_root, "leaf.sv"), "module leaf; endmodule\n");
        Send(handler, "workspace/didChangeWatchedFiles", new
        {
            changes = new[]
            {
                new { uri = new Uri(Path.Combine(_root, "leaf.sv")).AbsoluteUri, type = 1 },
            },
        });

        // The cached instance parse must no longer be served: the design it
        // describes (one where `leaf` did not exist) is gone.
        Assert.Equal(0, CachedInstanceCount(child));
    }

    /// <summary>
    /// How many parameter-overridden parse results <paramref name="file"/> is
    /// holding.
    /// </summary>
    /// <remarks>
    /// <b>Counted through the contract, not by rebuilding a key.</b> A key the
    /// test builds itself would have to reproduce the override EXPRESSIONS
    /// exactly (the key embeds their constant value string), and getting that
    /// subtly wrong would make the test assert against an entry nobody ever
    /// registers. The count answers the same question - "is the cache still
    /// holding what the last walk put there" - without duplicating the key
    /// format.
    /// </remarks>
    private static int CachedInstanceCount(InMemoryFile file)
        => file.LiveInstanceParsedDocumentCountForTest;

    /// <summary>
    /// The reverse direction: an unchanged design keeps its cached instance
    /// parses, so a repeated analysis stays cheap.
    /// </summary>
    /// <remarks>
    /// Without this, "drop the cache on every notification" would pass the test
    /// above while making the whole optimisation useless - every row invocation
    /// would re-parse the design.
    /// </remarks>
    [Fact]
    public void AnUnchangedDesign_KeepsTheInstanceParseCache()
    {
        File.WriteAllText(Path.Combine(_root, "leaf.sv"), "module leaf; endmodule\n");
        File.WriteAllText(Path.Combine(_root, "child.sv"),
            "module child #(parameter int W = 8);\n  leaf u_leaf();\nendmodule\n");
        string topPath = Path.Combine(_root, "top.sv");
        File.WriteAllText(topPath,
            "module top;\n  child #(.W(4)) u_child();\nendmodule\n");

        LspHandler handler = CreateHandler(out InMemorySystemVerilogCore core);
        InMemoryFile child = Find(core, Path.Combine(_root, "child.sv"));

        _ = SimulationSetupText(handler, topPath);
        int warmed = CachedInstanceCount(child);
        Assert.True(warmed > 0, "the row must have parsed the instance and cached the result");

        // A watched-file notification that changes nothing (the same text).
        Send(handler, "workspace/didChangeWatchedFiles", new
        {
            changes = new[]
            {
                new { uri = new Uri(Path.Combine(_root, "leaf.sv")).AbsoluteUri, type = 2 },
            },
        });

        // Nothing about the design changed, so the work is still reusable.
        Assert.Equal(warmed, CachedInstanceCount(child));
    }

    /// <summary>
    /// The standard Simulation Setup row reflects a dependency added after it was
    /// first invoked - without restarting the server.
    /// </summary>
    /// <remarks>
    /// The row reads the instance tree, so this is the end-to-end statement of
    /// the requirement: "adding a dependency changes the hierarchy the row
    /// reports".
    /// </remarks>
    [Fact]
    public void SimulationSetup_ReflectsADependencyAddedLater()
    {
        File.WriteAllText(Path.Combine(_root, "child.sv"),
            "module child #(parameter int W = 8);\n  leaf u_leaf();\nendmodule\n");
        string topPath = Path.Combine(_root, "top.sv");
        File.WriteAllText(topPath,
            "module top;\n  child #(.W(4)) u_child();\nendmodule\n");

        LspHandler handler = CreateHandler(out _);
        string before = SimulationSetupText(handler, topPath);
        // leaf.sv does not exist yet, so it cannot be in the list.
        Assert.DoesNotContain("leaf.sv", before);

        File.WriteAllText(Path.Combine(_root, "leaf.sv"), "module leaf; endmodule\n");
        Send(handler, "workspace/didChangeWatchedFiles", new
        {
            changes = new[]
            {
                new { uri = new Uri(Path.Combine(_root, "leaf.sv")).AbsoluteUri, type = 1 },
            },
        });

        string after = SimulationSetupText(handler, topPath);
        Assert.Contains("leaf.sv", after);
    }

    private static string SimulationSetupText(LspHandler handler, string topPath)
    {
        JsonElement invoked = Request(handler, "rtl/hierarchyMenuInvoke", new
        {
            id = SystemVerilogCore.Menus.HierarchyMenuCatalog.MenuId.SimulationSetup,
            kind = "file",
            uri = new Uri(topPath).AbsoluteUri,
            label = "top",
        });
        return invoked.GetProperty("text").GetString() ?? string.Empty;
    }
}
