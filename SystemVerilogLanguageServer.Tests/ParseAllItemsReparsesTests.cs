using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using SystemVerilogCore;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// "Parse All Items" re-parses (it does not answer from the cache), but only
/// ONCE per content key within that pass.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why the distinction matters.</b> The row exists because the user believes
/// the cached result is wrong, so answering from the cache would defeat it. But a
/// design is a fan-out: one module instantiated from twenty places has twenty
/// nodes with the SAME content key, and re-parsing it twenty times is the
/// super-linear cost that made whole-design walks take minutes.
/// </para>
/// <para>
/// <b>Simulation Setup is the opposite case.</b> It reads the design to collect a
/// file list; it is not repairing anything, so it keeps using the cache. Both
/// behaviours are pinned here so neither can silently become the other.
/// </para>
/// </remarks>
public class ParseAllItemsReparsesTests : IDisposable
{
    private readonly string _root;

    public ParseAllItemsReparsesTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_allitems_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
    }

    private (InMemorySystemVerilogCore Core, InMemoryProject Project, InMemoryFile Top,
        InMemoryFile Mid) CreateFanOut(int instances)
    {
        InMemorySystemVerilogCore core = new();
        InMemoryProject project = (InMemoryProject)core.GetOrCreateProjectPublic("probe");
        project.SetPluginRootPath(_root);

        InMemoryFile Add(string name, string text)
        {
            string path = Path.Combine(_root, name);
            File.WriteAllText(path, text);
            return project.AddOrUpdateFile(new Uri(path).AbsoluteUri, path, text, true);
        }

        Add("leaf.sv", "module leaf; endmodule\n");
        InMemoryFile mid = Add("mid.sv", "module mid;\n  leaf u_leaf();\nendmodule\n");

        System.Text.StringBuilder text = new("module top;\n");
        for (int i = 0; i < instances; i++) text.Append("  mid u_mid" + i + "();\n");
        text.Append("endmodule\n");
        InMemoryFile top = Add("top.sv", text.ToString());

        LspHandler.IndexFilesForTest(
            new List<InMemoryFile>(project.FilesInternal), CancellationToken.None);
        return (core, project, top, mid);
    }

    /// <summary>
    /// A plain walk uses the cache, so a second pass over an unchanged design
    /// parses nothing new.
    /// </summary>
    [Fact]
    public void APlainWalk_ReusesTheCache()
    {
        var design = CreateFanOut(instances: 8);

        design.Core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { design.Project }, design.Top, CancellationToken.None);
        int afterFirst = design.Mid.InstanceParseCount;
        Assert.Equal(1, afterFirst);   // fan-out of one content = one parse

        design.Core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { design.Project }, design.Top, CancellationToken.None);

        Assert.Equal(afterFirst, design.Mid.InstanceParseCount);
    }

    /// <summary>
    /// "Parse All Items" parses the content AGAIN (the cache does not answer for
    /// it), but only once - not once per node.
    /// </summary>
    [Fact]
    public void ParseAllItems_Reparses_ButOnlyOncePerKey()
    {
        var design = CreateFanOut(instances: 8);

        design.Core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { design.Project }, design.Top, CancellationToken.None);
        int afterPlainWalk = design.Mid.InstanceParseCount;
        Assert.Equal(1, afterPlainWalk);

        design.Core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { design.Project }, design.Top,
            CancellationToken.None, parseAllItems: true);

        // ONE more parse: the cache was bypassed for the first node with this
        // key, and the other seven reused that fresh result. Without the per-key
        // part this would be 1 + 8.
        Assert.Equal(afterPlainWalk + 1, design.Mid.InstanceParseCount);
    }

    /// <summary>
    /// Each "Parse All Items" pass parses again: the bypass is per PASS, so a
    /// second invocation is not silently answered from the first one's result.
    /// </summary>
    [Fact]
    public void ASecordParseAllItems_ParsesAgain()
    {
        var design = CreateFanOut(instances: 2);

        design.Core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { design.Project }, design.Top,
            CancellationToken.None, parseAllItems: true);
        int afterFirst = design.Mid.InstanceParseCount;

        design.Core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { design.Project }, design.Top,
            CancellationToken.None, parseAllItems: true);

        Assert.Equal(afterFirst + 1, design.Mid.InstanceParseCount);
    }
}
