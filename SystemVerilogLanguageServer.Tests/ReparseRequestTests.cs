using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using SystemVerilogCore;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The re-parse request flag: a file edit marks the file item and every item
/// below it, a parse clears it, and "Parse All Items" ignores it entirely.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why the flag exists.</b> A re-parse pass would otherwise walk the whole
/// design on every keystroke. <c>VerilogItem.ReparseRequested</c> lets it skip
/// the items an edit did not touch.
/// </para>
/// <para>
/// <b>Why the escape hatch exists.</b> Propagation can miss - an edit that
/// changes what a file EXPORTS, a project parsed after the request, a node
/// created afterwards. Rather than making the propagation complete (a much
/// harder problem than the saving is worth), "Parse All Items" re-parses
/// everything and needs no trust in the flags at all.
/// </para>
/// </remarks>
public class ReparseRequestTests : IDisposable
{
    private readonly string _root;

    public ReparseRequestTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_rr_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
    }

    private InMemoryProject CreateProject(out InMemorySystemVerilogCore core)
    {
        core = new InMemorySystemVerilogCore();
        InMemoryProject project = (InMemoryProject)core.GetOrCreateProjectPublic("probe");
        project.SetPluginRootPath(_root);
        return project;
    }

    private InMemoryFile Add(InMemoryProject project, string name, string text)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, text);
        return project.AddOrUpdateFile(new Uri(path).AbsoluteUri, path, text, true);
    }

    /// <summary>Collects every item below <paramref name="item"/>, depth first.</summary>
    private static List<SystemVerilogCore.Data.VerilogItem> Descendants(
        SystemVerilogCore.Data.VerilogItem item)
    {
        List<SystemVerilogCore.Data.VerilogItem> result = new();
        foreach (SystemVerilogCore.Data.VerilogItem child in item.Items.GetSnapShot())
        {
            result.Add(child);
            result.AddRange(Descendants(child));
        }
        return result;
    }

    /// <summary>
    /// A new item starts requesting a parse: nothing has parsed it yet.
    /// </summary>
    [Fact]
    public void ANewItem_RequestsAParse()
    {
        InMemoryProject project = CreateProject(out _);
        InMemoryFile top = Add(project, "top.sv", "module top(); endmodule\n");

        Assert.True(top.ReparseRequested);
    }

    /// <summary>
    /// Editing a file marks the file item AND every instance below it.
    /// </summary>
    /// <remarks>
    /// The propagation this feature is about. An instance stands for a block of
    /// the edited file parsed with its own parameter overrides, so its result is
    /// just as stale as the file's.
    /// </remarks>
    [Fact]
    public void AnEdit_MarksTheFileAndEveryItemBelowIt()
    {
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        InMemoryFile top = Add(project, "top.sv",
            "module top();\n leaf u_a();\n leaf u_b();\n endmodule\n");
        Add(project, "leaf.sv", "module leaf(); endmodule\n");

        List<InMemoryFile> files = new(project.FilesInternal);
        LspHandler.IndexFilesForTest(files, CancellationToken.None);
        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, top, CancellationToken.None);

        List<SystemVerilogCore.Data.VerilogItem> items = Descendants(top);
        Assert.NotEmpty(items);

        // Everything is parsed and cleared.
        Assert.False(top.ReparseRequested);
        foreach (SystemVerilogCore.Data.VerilogItem item in items)
        {
            Assert.False(item.ReparseRequested, item.Name + " must be parsed and cleared");
        }

        // Edit the file: the file and every item below it must ask again.
        top.SetText("module top();\n leaf u_a();\n endmodule\n", 2);

        Assert.True(top.ReparseRequested, "the edited file must request a re-parse");
        foreach (SystemVerilogCore.Data.VerilogItem item in items)
        {
            Assert.True(item.ReparseRequested, item.Name + " must be marked by the edit");
        }
    }

    /// <summary>
    /// An instance item reaches the file it is parsed from, so the file can
    /// propagate without searching the tree.
    /// </summary>
    /// <remarks>
    /// The weak reference the feature adds. A file node IS its own source; an
    /// instance inherits its parent's source, which is the file the chain
    /// started in.
    /// </remarks>
    [Fact]
    public void AnInstanceItem_ReachesItsSourceFile()
    {
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        InMemoryFile top = Add(project, "top.sv", "module top(); mid u_mid(); endmodule\n");
        Add(project, "mid.sv", "module mid(); leaf u_leaf(); endmodule\n");
        Add(project, "leaf.sv", "module leaf(); endmodule\n");

        List<InMemoryFile> files = new(project.FilesInternal);
        LspHandler.IndexFilesForTest(files, CancellationToken.None);
        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, top, CancellationToken.None);

        // The file node is its own source.
        Assert.Same(top, top.SourceItem);

        // Every item below the file points back at that file.
        List<SystemVerilogCore.Data.VerilogItem> items = Descendants(top);
        Assert.NotEmpty(items);
        foreach (SystemVerilogCore.Data.VerilogItem item in items)
        {
            Assert.Same(top, item.SourceItem);
        }
    }

    /// <summary>
    /// "Parse All Items" re-derives every item even when the flags say they are
    /// current - without re-parsing content the cache already holds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The escape hatch. The flags are cleared first, so a pass that honoured
    /// them would do nothing - which is exactly the state the user is stuck in
    /// when the propagation missed. So the row must not consult the per-item
    /// verdict: every node is re-derived from its parse result and re-stamped.
    /// </para>
    /// <para>
    /// <b>Re-deriving is not re-parsing.</b> The content of a node is identified
    /// by <c>ParsedDocument.KeyGenerator</c>; when that content is already
    /// parsed, the cache answers and no parse is spent. What the row refuses to
    /// trust is the STAMP ("the text has not changed since I parsed this"), not
    /// the identity of the content - two different questions, and only the first
    /// is about staleness.
    /// </para>
    /// </remarks>
    [Fact]
    public void ParseAllItems_ReparsesEvenWhenNothingRequestsIt()
    {
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        InMemoryFile top = Add(project, "top.sv", "module top(); mid u_mid(); endmodule\n");
        InMemoryFile mid = Add(project, "mid.sv", "module mid(); endmodule\n");

        List<InMemoryFile> files = new(project.FilesInternal);
        LspHandler.IndexFilesForTest(files, CancellationToken.None);
        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, top, CancellationToken.None);

        // Nothing requests a parse now.
        Assert.False(top.ReparseRequested);
        foreach (SystemVerilogCore.Data.VerilogItem item in Descendants(top))
        {
            Assert.False(item.ReparseRequested);
        }

        // A pass that honours the flags does nothing: the parse count stays.
        int before = mid.InstanceParseCount;
        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, top, CancellationToken.None);
        Assert.Equal(before, mid.InstanceParseCount);

        // "Parse All Items" re-derives every item - it must not be skipped by
        // the per-item verdict - but the content is unchanged, so the cache
        // answers and the parse count does not move.
        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, top,
            CancellationToken.None, parseAllItems: true);
        Assert.True(core.LastWalkFileCount > 0,
            "Parse All Items must visit the design even when no item requests a re-parse");
        // <b>And it re-parses</b>: the row means "do not trust the stamps or the
        // cache", which is why it also bypasses the per-item verdict above.
        Assert.True(mid.InstanceParseCount > before,
            "Parse All Items must re-parse, not answer from the cache");
    }
}
