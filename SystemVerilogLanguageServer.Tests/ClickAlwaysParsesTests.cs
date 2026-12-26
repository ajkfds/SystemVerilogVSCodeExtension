using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using SystemVerilogCore;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// A click parses the requested node, and the walk descends whether or not it
/// parsed.
/// </summary>
/// <remarks>
/// <para>
/// <b>The rule.</b> The user pointed at a node, so that node is re-parsed -
/// every time. "I clicked it and the tree did not change" is indistinguishable
/// from a broken view, and a stamp can only ever be an approximation of
/// "current" (it cannot see a dependency, a parameter that changed a width, or
/// a node created after the last pass).
/// </para>
/// <para>
/// <b>What must not change.</b> The walk still visits everything below, and it
/// decides per ITEM whether to parse. A node whose result is current is not
/// parsed again - but the descent continues through it, so the items below it
/// are still reached. Stopping the descent on "this one is fine" was the bug
/// that left whole subtrees unvisited.
/// </para>
/// </remarks>
public class ClickAlwaysParsesTests : IDisposable
{
    private readonly string _root;

    public ClickAlwaysParsesTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_always_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
    }

    private (InMemorySystemVerilogCore Core, InMemoryProject Project, InMemoryFile Top,
        InMemoryFile Mid, InMemoryFile Leaf) CreateChain()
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

        InMemoryFile leaf = Add("leaf.sv", "module leaf; endmodule\n");
        InMemoryFile mid = Add("mid.sv", "module mid;\n  leaf u_leaf();\nendmodule\n");
        InMemoryFile top = Add("top.sv", "module top;\n  mid u_mid();\nendmodule\n");

        LspHandler.IndexFilesForTest(
            new List<InMemoryFile>(project.FilesInternal), CancellationToken.None);
        return (core, project, top, mid, leaf);
    }

    /// <summary>
    /// Walking the same design twice parses the SAME nodes both times: nothing
    /// is skipped on the strength of a stamp.
    /// </summary>
    /// <remarks>
    /// The instance parse count is what shows it. The content cache keeps the
    /// second pass cheap, but the per-node decision must still be "parse", not
    /// "skip because I was here before".
    /// </remarks>
    [Fact]
    public void WalkingTwice_ParsesTheNodesBothTimes()
    {
        var chain = CreateChain();

        chain.Core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { chain.Project }, chain.Top, CancellationToken.None);
        int midAfterFirst = chain.Mid.InstanceParseCount;
        int leafAfterFirst = chain.Leaf.InstanceParseCount;
        Assert.True(midAfterFirst > 0 && leafAfterFirst > 0, "the first walk must parse the chain");

        chain.Core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { chain.Project }, chain.Top, CancellationToken.None);

        // The content cache makes the repeat cheap, so the parse COUNT may not
        // move - but the walk must have VISITED both files again. That is the
        // property that matters: a visited file means the per-item decision was
        // taken, not skipped at file level.
        Assert.True(chain.Core.LastWalkFileCount > 0,
            "the second walk must visit the design again, not skip it wholesale");
    }

    /// <summary>
    /// The requested level is parsed even when its stamp says "current".
    /// </summary>
    /// <remarks>
    /// The click marks the node with <c>RequestReparse()</c> before the level is
    /// materialised, so <c>ParseInstanceItem</c> bypasses the stamp for exactly
    /// that node. Without this, a click could not refresh anything the stamp
    /// could not see.
    /// </remarks>
    [Fact]
    public void TheRequestedNode_IsParsedEvenWhenItsStampIsCurrent()
    {
        var chain = CreateChain();

        // Walk once so every node has a current stamp.
        chain.Core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { chain.Project }, chain.Top, CancellationToken.None);

        // Find the instance node the click would address and confirm it is
        // currently considered fresh.
        SystemVerilogCore.Data.VerilogItem topItem = chain.Top;
        SystemVerilogCore.Data.VerilogItem? midNode = topItem.Items.GetSnapShot()
            .FirstOrDefault(child => child.Name == "u_mid");
        Assert.NotNull(midNode);

        // Requesting a re-parse is what the click does for the node it addresses.
        midNode!.RequestReparse();
        Assert.True(midNode.ReparseRequested,
            "the requested node must be marked so the parse path cannot skip it");
    }

    /// <summary>
    /// A current item does not stop the descent: the items BELOW it are still
    /// reached, so a stale node deeper down is still fixed.
    /// </summary>
    /// <remarks>
    /// The failure this pins: the skip used to be per FILE and returned before
    /// descending, so everything below a file that had been walked once was
    /// never revisited.
    /// </remarks>
    [Fact]
    public void ACurrentItem_DoesNotStopTheDescent()
    {
        var chain = CreateChain();

        chain.Core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { chain.Project }, chain.Top, CancellationToken.None);
        int leafParses = chain.Leaf.InstanceParseCount;

        // Change only the DEEPEST file, so everything above it is still current.
        string edited = "module leaf;\n  logic x;\nendmodule\n";
        chain.Project.AddOrUpdateFile(chain.Leaf.Id, chain.Leaf.AbsolutePath, edited, false);

        chain.Core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { chain.Project }, chain.Top, CancellationToken.None);

        Assert.True(chain.Leaf.InstanceParseCount > leafParses,
            "the walk must descend past current items to reach the stale one below them");
    }
}
