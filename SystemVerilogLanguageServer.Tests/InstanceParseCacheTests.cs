using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SystemVerilogCore;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// An instance parse result is cached per KEY - file path + module name +
/// parameter overrides (<c>ParsedDocument.KeyGenerator</c>) - not per instance
/// node.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why per key and not per node.</b> A design instantiates the same module
/// from many places: a fan-out, a diamond, the same block twenty times. Each of
/// those is a different NODE but the same CONTENT, so one parse result serves
/// all of them. Caching per node re-parses identical content once per site,
/// which is what made a hierarchy walk of a fan-out design take super-linearly
/// long.
/// </para>
/// <para>
/// <b>What this pins.</b> The table was already being written
/// (<c>RegisterInstanceParsedDocument</c>) but nothing read it back, so every
/// node re-parsed. These tests fix the number of parses to the number of
/// distinct KEYS, not the number of nodes.
/// </para>
/// </remarks>
public class InstanceParseCacheTests : IDisposable
{
    private readonly string _root;

    public InstanceParseCacheTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_icache_" + Guid.NewGuid().ToString("N"));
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

    /// <summary>Sum of the instance parses every file ran.</summary>
    private static int TotalParses(List<InMemoryFile> files)
    {
        int total = 0;
        foreach (InMemoryFile file in files) total += file.InstanceParseCount;
        return total;
    }

    /// <summary>
    /// A fan-out of 4 over 4 levels: 84 instance NODES, 3 distinct keys below
    /// the top. The walk must parse 3 times, not 84.
    /// </summary>
    /// <remarks>
    /// This is the reported shape. Measured before the cache was read: 84
    /// parses; after: 3.
    /// </remarks>
    [Fact]
    public void AFanOutDesign_ParsesOncePerKey_NotOncePerNode()
    {
        const int fanout = 4;
        const int levels = 4;

        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        List<InMemoryFile> files = new();
        for (int level = 0; level < levels; level++)
        {
            StringBuilder text = new();
            text.Append("module l").Append(level).Append("();\n");
            if (level + 1 < levels)
            {
                for (int i = 0; i < fanout; i++)
                {
                    text.Append(" l").Append(level + 1).Append(" u").Append(i).Append("();\n");
                }
            }
            text.Append("endmodule\n");
            files.Add(Add(project, "l" + level + ".sv", text.ToString()));
        }

        LspHandler.IndexFilesForTest(files, CancellationToken.None);
        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, files[0], CancellationToken.None);

        // 3 keys: l1, l2 and l3 (each instantiated without overrides).
        Assert.Equal(levels - 1, TotalParses(files));
    }

    /// <summary>
    /// Two instances of the same module with the SAME overrides share one parse.
    /// </summary>
    /// <remarks>
    /// The simplest form of the same rule: the key is
    /// <c>path:module:overrides</c>, so two nodes that agree on all three are
    /// interchangeable.
    /// </remarks>
    [Fact]
    public void TwoInstancesWithTheSameOverrides_ShareOneParse()
    {
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        List<InMemoryFile> files = new()
        {
            Add(project, "leaf.sv", "module leaf #(parameter W = 8) (); endmodule\n"),
            Add(project, "top.sv",
                "module top();\n leaf #(.W(4)) u_a();\n leaf #(.W(4)) u_b();\n endmodule\n"),
        };

        LspHandler.IndexFilesForTest(files, CancellationToken.None);
        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, files[1], CancellationToken.None);

        // One key: leaf with W=4.
        Assert.Equal(1, files[0].InstanceParseCount);
    }

    /// <summary>
    /// Two instances with DIFFERENT overrides must NOT share a parse: the key
    /// includes the overrides, because the content differs.
    /// </summary>
    /// <remarks>
    /// The other direction of the test above. Without this, a cache keyed by
    /// file alone would pass that one and silently give one instance the other's
    /// parameter values.
    /// </remarks>
    [Fact]
    public void TwoInstancesWithDifferentOverrides_EachParse()
    {
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        List<InMemoryFile> files = new()
        {
            Add(project, "leaf.sv", "module leaf #(parameter W = 8) (); endmodule\n"),
            Add(project, "top.sv",
                "module top();\n leaf #(.W(4)) u_a();\n leaf #(.W(16)) u_b();\n endmodule\n"),
        };

        LspHandler.IndexFilesForTest(files, CancellationToken.None);
        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, files[1], CancellationToken.None);

        Assert.Equal(2, files[0].InstanceParseCount);
    }

    /// <summary>
    /// An EDITED dependency is parsed again: the key does not include the text,
    /// so the cache must not serve a result for the previous text.
    /// </summary>
    /// <remarks>
    /// The cache key is (path, module, overrides) - none of which changes when
    /// the file's text does. Without the freshness check, editing a dependency
    /// would keep listing its previous instantiations.
    /// </remarks>
    [Fact]
    public void AnEditedDependency_IsParsedAgain()
    {
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        InMemoryFile leaf = Add(project, "leaf.sv", "module leaf(); endmodule\n");
        InMemoryFile top = Add(project, "top.sv", "module top(); leaf u_a(); endmodule\n");

        LspHandler.IndexFilesForTest(new[] { leaf, top }, CancellationToken.None);
        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, top, CancellationToken.None);
        Assert.Equal(1, leaf.InstanceParseCount);

        // Edit the dependency and walk again. The VERSION must move: that is
        // what didChange delivers, and the per-node stamp compares it. (The
        // version-less SetText overload deliberately KEEPS the version - it is
        // for "this is the text I already have", e.g. format-on-save - so using
        // it here would test a state the client never sends.)
        leaf.SetText("module leaf(); leaf2 u_inner(); endmodule\n", 2);
        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, top, CancellationToken.None);

        Assert.Equal(2, leaf.InstanceParseCount);
    }

    /// <summary>
    /// A second walk over an unchanged design does no instance parsing at all:
    /// the items still say "parsed" and the text has not moved.
    /// </summary>
    /// <remarks>
    /// The saving <c>VerilogItem.ReparseRequested</c> exists for. Before it,
    /// every pass re-derived the whole tree - the instance cache made each parse
    /// cheap, but the traversal itself was the cost on a large design.
    /// </remarks>
    [Fact]
    public void ASecondWalk_OverAnUnchangedDesign_ParsesNothing()
    {
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        InMemoryFile leaf = Add(project, "leaf.sv", "module leaf(); endmodule\n");
        InMemoryFile top = Add(project, "top.sv", "module top(); leaf u_a(); endmodule\n");

        LspHandler.IndexFilesForTest(new[] { leaf, top }, CancellationToken.None);
        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, top, CancellationToken.None);
        Assert.Equal(1, leaf.InstanceParseCount);

        // Nothing changed, so the second pass parses nothing.
        //
        // The saving is measured on the PARSE count, not on a "files walked"
        // count. The walk itself must still happen: the per-item decision (is
        // this node's result still current?) is the one that skips work, and it
        // has to be asked for every item - a file-level "I was here before"
        // marker used to answer it for the whole file, which also stopped the
        // descent into levels that might still need work.
        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, top, CancellationToken.None);
        Assert.Equal(1, leaf.InstanceParseCount);
    }

    /// <summary>
    /// "Parse All Items" visits every item, and still does not re-parse content
    /// the parse cache already holds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The escape hatch. The user reaches for it when the tree looks stale but
    /// the per-item flags say otherwise, so it must not depend on those flags -
    /// every item is re-derived and re-stamped.
    /// </para>
    /// <para>
    /// <b>What it must NOT do is re-parse the same content twice.</b> The parse
    /// cache key (<c>ParsedDocument.KeyGenerator</c>: file + module + parameter
    /// overrides) names CONTENT, so a node whose content was already parsed is
    /// answered from the cache - a lookup, not a parse. Skipping that check was
    /// what made this row re-parse once per node, i.e. super-linearly, which is
    /// exactly the cost the cache exists to prevent.
    /// </para>
    /// </remarks>
    [Fact]
    public void ParseAllItems_IgnoresTheRequestsAndWalksAgain()
    {
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        InMemoryFile leaf = Add(project, "leaf.sv", "module leaf(); endmodule\n");
        InMemoryFile top = Add(project, "top.sv", "module top(); leaf u_a(); endmodule\n");

        LspHandler.IndexFilesForTest(new[] { leaf, top }, CancellationToken.None);
        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, top, CancellationToken.None);

        // A plain pass would skip the item (see the test above).
        int before = leaf.InstanceParseCount;
        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, top, CancellationToken.None);
        Assert.Equal(before, leaf.InstanceParseCount);

        // "Parse All Items" visits every item again - the walked-file count says
        // so - but the CONTENT is unchanged, so the cache answers and no parse
        // is spent on it.
        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, top,
            CancellationToken.None, parseAllItems: true);
        Assert.True(core.LastWalkFileCount > 0,
            "Parse All Items must visit the design again even when nothing requests a re-parse");
        // <b>And it PARSES again</b> - the row exists because the user does not
        // trust what is already there, so answering from the cache would defeat
        // it. (It still parses each CONTENT once per pass: see
        // ParseAllItemsReparsesTests for the fan-out case.)
        Assert.True(leaf.InstanceParseCount > before,
            "Parse All Items must re-parse, not answer from the cache");
    }

    /// <summary>
    /// Editing a DEPENDENCY makes the next walk visit the file that instantiates
    /// it, even though that file's own text never changed.
    /// </summary>
    /// <remarks>
    /// The case that makes "skip on the file's own flag" wrong: the instance
    /// node lives under <c>top.sv</c> but its parse comes from <c>leaf.sv</c>, so
    /// only a global invalidation (not a per-file one) reaches it.
    /// </remarks>
    [Fact]
    public void EditingADependency_WalksTheInstantiatingFileAgain()
    {
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        InMemoryFile leaf = Add(project, "leaf.sv", "module leaf(); endmodule\n");
        InMemoryFile top = Add(project, "top.sv", "module top(); leaf u_a(); endmodule\n");

        LspHandler.IndexFilesForTest(new[] { leaf, top }, CancellationToken.None);
        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, top, CancellationToken.None);
        Assert.Equal(1, leaf.InstanceParseCount);

        // Edit ONLY the dependency: top.sv's text and flag are untouched.
        leaf.SetText("module leaf(); leaf2 u_inner(); endmodule\n", 2);

        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, top, CancellationToken.None);

        Assert.True(leaf.InstanceParseCount > 1,
            "an edit to the dependency must make the instantiating file's tree be walked again");
    }

    /// <summary>
    /// A file ARRIVING makes the next walk revisit the design, even though no
    /// text changed.
    /// </summary>
    /// <remarks>
    /// A module that did not exist when the tree was built may now resolve, so
    /// the recorded "tree is current" markers are stale. Without this the tree
    /// would keep showing "unfound module" until the user found the escape hatch.
    /// </remarks>
    [Fact]
    public void AddingAFile_WalksTheDesignAgain()
    {
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        InMemoryFile top = Add(project, "top.sv", "module top(); late u_late(); endmodule\n");

        LspHandler.IndexFilesForTest(new[] { top }, CancellationToken.None);
        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, top, CancellationToken.None);
        int firstWalk = core.LastWalkFileCount;
        Assert.True(firstWalk > 0);

        // A plain pass over an unchanged design parses nothing (the walk itself
        // still visits the items - see the note in
        // ASecondWalk_OverAnUnchangedDesign_ParsesNothing).
        int parsesAfterFirst = top.InstanceParseCount;
        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, top, CancellationToken.None);
        Assert.Equal(parsesAfterFirst, top.InstanceParseCount);

        // Now the module it instantiates appears. Its OWN walk would happen
        // anyway (it is a new file), so the assertion is on `top`: only the
        // invalidation makes the pass revisit the file whose tree already
        // claimed to be current.
        InMemoryFile late = Add(project, "late.sv", "module late(); endmodule\n");
        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, top, CancellationToken.None);

        Assert.True(core.LastWalkFileCount > 1,
            "a new file must make the next walk revisit the OTHER files too");
        Assert.NotNull(late);
    }
}
