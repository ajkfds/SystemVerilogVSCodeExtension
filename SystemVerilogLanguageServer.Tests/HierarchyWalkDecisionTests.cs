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
/// How a walk decides to parse, and what stops it.
/// </summary>
/// <remarks>
/// <para>
/// Four rules, and they are easy to confuse with each other because three of
/// them are about "not doing work":
/// </para>
/// <list type="number">
/// <item><b>Content identity always wins.</b> The parse cache key
/// (<c>ParsedDocument.KeyGenerator</c>) names file + module + parameter
/// overrides, so the same key is the same document parsed the same way. It is
/// consulted in EVERY pass, "Parse All Items" included - re-parsing identical
/// content is never what any row asked for.</item>
/// <item><b>The per-item verdict skips the parse, not the descent.</b> "This
/// node's result is still current" means "do not parse it again"; the children
/// may still need work, so the walk continues into them.</item>
/// <item><b>A click cancels the walk it replaced</b> - whichever file that walk
/// was for. The user has one selection, and the abandoned walk would otherwise
/// compete with the new one for the parse semaphore.</item>
/// <item><b>A whole-design re-parse is never cancelled mid-way.</b> It runs
/// synchronously to the leaves, because a partial design is a wrong answer for
/// the caller (a compile file list), not a slow one.</item>
/// </list>
/// </remarks>
public class HierarchyWalkDecisionTests : IDisposable
{
    private readonly string _root;

    public HierarchyWalkDecisionTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_walkdecision_" + Guid.NewGuid().ToString("N"));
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

        // top -> mid -> leaf, so "skip this item but keep descending" has two
        // levels below the skipped one to reach.
        InMemoryFile leaf = Add("leaf.sv", "module leaf(); endmodule\n");
        InMemoryFile mid = Add("mid.sv", "module mid(); leaf u_leaf(); endmodule\n");
        InMemoryFile top = Add("top.sv", "module top(); mid u_mid(); endmodule\n");

        LspHandler.IndexFilesForTest(new List<InMemoryFile>(project.FilesInternal), CancellationToken.None);
        return (core, project, top, mid, leaf);
    }

    /// <summary>
    /// Rule 2: a current item is not parsed again, and the walk still reaches
    /// the items BELOW it.
    /// </summary>
    /// <remarks>
    /// The failure this pins: the skip used to be applied per FILE and returned
    /// before descending, so everything below a file that had been walked once
    /// was never revisited - even when a node down there was stale.
    /// </remarks>
    [Fact]
    public void ACurrentItem_IsNotParsedAgain_ButTheWalkStillReachesItsChildren()
    {
        var chain = CreateChain();
        chain.Core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { chain.Project }, chain.Top, CancellationToken.None);

        int midParses = chain.Mid.InstanceParseCount;
        int leafParses = chain.Leaf.InstanceParseCount;
        Assert.True(midParses > 0 && leafParses > 0, "the first walk must parse the chain");

        // Mark the LEVELS stale below mid only: leaf's content changes, so the
        // node under mid must be re-parsed while mid itself stays current.
        string editedLeaf = "module leaf();\n  logic x;\nendmodule\n";
        chain.Project.AddOrUpdateFile(
            chain.Leaf.Id, chain.Leaf.AbsolutePath, editedLeaf, false);

        chain.Core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { chain.Project }, chain.Top, CancellationToken.None);

        Assert.True(chain.Leaf.InstanceParseCount > leafParses,
            "the walk must descend past a current item to reach the stale one below it");
    }

    /// <summary>
    /// Rule 1: the content cache is consulted even by "Parse All Items".
    /// </summary>
    /// <remarks>
    /// That row refuses to trust the per-item STAMP ("the text has not changed
    /// since I parsed this") AND the content cache: the user reached for it
    /// because they believe what is there is wrong. What it must still not do is
    /// parse the same content once per NODE - the per-pass key set prevents that
    /// (see ParseAllItemsReparsesTests).
    /// </remarks>
    [Fact]
    public void ParseAllItems_Reparses()
    {
        var chain = CreateChain();
        chain.Core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { chain.Project }, chain.Top, CancellationToken.None);

        int midParses = chain.Mid.InstanceParseCount;
        int leafParses = chain.Leaf.InstanceParseCount;

        chain.Core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { chain.Project }, chain.Top,
            CancellationToken.None, parseAllItems: true);

        Assert.True(chain.Core.LastWalkFileCount > 0,
            "Parse All Items must visit every item");
        // <b>It re-parses</b>: the row's whole point is "do not trust what is
        // already there", so the content cache must not answer for it. Each
        // content is still parsed only ONCE per pass (see
        // ParseAllItemsReparsesTests for the fan-out case).
        Assert.True(chain.Mid.InstanceParseCount > midParses);
        Assert.True(chain.Leaf.InstanceParseCount > leafParses);
    }

    /// <summary>
    /// Rule 1 again, stated as the property that matters: N nodes resolving to
    /// the same content cost ONE parse.
    /// </summary>
    /// <remarks>
    /// A fan-out: one module instantiated from several places, all with the same
    /// parameter overrides. The nodes are different (different instance paths)
    /// but their content key is identical, so the cache answers for all but the
    /// first.
    /// </remarks>
    [Fact]
    public void NodesWithTheSameContent_CostOneParse_EvenInParseAllItems()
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

        InMemoryFile leaf = Add("leaf.sv", "module leaf(); endmodule\n");
        InMemoryFile top = Add("top.sv",
            "module top();\n" +
            "  leaf u_a();\n  leaf u_b();\n  leaf u_c();\n" +
            "endmodule\n");

        LspHandler.IndexFilesForTest(new List<InMemoryFile>(project.FilesInternal), CancellationToken.None);
        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, top,
            CancellationToken.None, parseAllItems: true);

        Assert.Equal(1, leaf.InstanceParseCount);
    }

    /// <summary>
    /// Rule 4: a whole-design re-parse finishes even when a click cancels every
    /// background walk while it is running.
    /// </summary>
    /// <remarks>
    /// The two use different mechanisms on purpose: a click cancels the
    /// BACKGROUND walks (which are speculative), while this pass runs
    /// synchronously on the caller's thread with a token nobody else holds. A
    /// compile file list that stops half-way is a wrong answer, not a slow one.
    /// </remarks>
    [Fact]
    public void AWholeDesignReParse_IsNotStoppedByAClick()
    {
        var chain = CreateChain();
        chain.Core.BackgroundHierarchyWalkEnabled = true;

        // Start the whole-design pass on its own thread and cancel every
        // background walk while it runs - i.e. what a click does.
        Exception? failure = null;
        Thread worker = new(() =>
        {
            try
            {
                chain.Core.WalkAllHierarchiesToLeaves(
                    new List<InMemoryProject> { chain.Project }, chain.Top,
                    CancellationToken.None, parseAllItems: true);
            }
            catch (Exception ex) { failure = ex; }
        });
        worker.Start();

        for (int i = 0; i < 20; i++)
        {
            chain.Core.StartHierarchyWalk(
                new InMemorySystemVerilogCore.HierarchyWalkRoot { Uri = chain.Top.Id });
            Thread.Sleep(1);
        }

        Assert.True(worker.Join(TimeSpan.FromSeconds(30)), "the whole-design pass must finish");
        Assert.Null(failure);
        Assert.False(chain.Leaf.IsIndexOnly,
            "every file must have been reached: a partial design is a wrong answer");
    }
}
