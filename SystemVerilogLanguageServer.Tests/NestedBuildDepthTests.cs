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
/// Resolving a cross-file name BUILDS the declaring file, so a chain
/// <c>m0 -&gt; m1 -&gt; ... -&gt; mN</c> used to be walked as nested builds: parsing
/// <c>m0</c> resolved <c>m1</c> (build), which resolved <c>m2</c> (build), ...
/// </summary>
/// <remarks>
/// <para>
/// <b>What it broke.</b> Two things, depending on threading:
/// </para>
/// <list type="bullet">
/// <item>in parallel, two files instantiating each other deadlocked on their
/// own <c>_buildLock</c>s;</item>
/// <item>sequentially, a deep chain overflowed the STACK. A Simulation-Setup
/// walk (<c>WalkAllHierarchiesToLeaves</c>) is exactly that shape and is not a
/// parallel pass, so it hit the second one: 200 modules in a chain crashed the
/// server process.</item>
/// </list>
/// <para>
/// The fix bounds how deep the nesting may go
/// (<c>InMemoryFile.MaxNestedBuildDepth</c>) rather than forbidding it outright,
/// because a foreground expand legitimately needs ONE level (resolving the child
/// module so its level can be listed).
/// </para>
/// </remarks>
public class NestedBuildDepthTests : IDisposable
{
    private readonly string _root;

    public NestedBuildDepthTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_depth_" + Guid.NewGuid().ToString("N"));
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
        InMemoryProject project =
            (InMemoryProject)core.GetOrCreateProjectPublic("probe");
        project.SetPluginRootPath(_root);
        return project;
    }

    /// <summary>A chain m0 -&gt; m1 -&gt; ... -&gt; m(N-1) -&gt; leaf.</summary>
    private List<InMemoryFile> CreateChain(InMemoryProject project, int depth)
    {
        List<InMemoryFile> files = new();
        for (int i = 0; i < depth; i++)
        {
            string text = i == depth - 1
                ? $"module m{i}(); endmodule\n"
                : $"module m{i}(); m{i + 1} u(); endmodule\n";
            string path = Path.Combine(_root, "m" + i + ".sv");
            File.WriteAllText(path, text);
            files.Add(project.AddOrUpdateFile(new Uri(path).AbsoluteUri, path, text, true));
        }
        return files;
    }

    /// <summary>
    /// A 200-deep chain walks to the leaves without overflowing the stack.
    /// </summary>
    /// <remarks>
    /// This is the reported shape: the Simulation-Setup walk is synchronous and
    /// not a parallel pass. Before the depth bound this crashed the test host
    /// with a <c>Stack overflow</c> inside
    /// <c>FindRootNamedElement</c> → <c>EnsureBuilt</c> → parse.
    /// </remarks>
    [Fact]
    public void ADeepChain_WalksToTheLeaves()
    {
        const int depth = 200;
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        List<InMemoryFile> files = CreateChain(project, depth);

        LspHandler.IndexFilesForTest(files, CancellationToken.None);

        int parsed = core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, files[0], CancellationToken.None);

        // Every link but the top is reached as an instance node.
        Assert.Equal(depth - 1, parsed);
    }

    /// <summary>
    /// The depth bound must not stop the walk from finishing: every file ends up
    /// fully parsed, not left index-only because a nested build was refused.
    /// </summary>
    /// <remarks>
    /// The walk drives the files itself, so a refusal only means "this lookup
    /// answers from what the file holds" - the walk's own pass parses it. If the
    /// bound were too aggressive the chain would stall part-way.
    /// </remarks>
    [Fact]
    public void ADeepChain_EndsUpFullyParsed()
    {
        const int depth = 200;
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        List<InMemoryFile> files = CreateChain(project, depth);

        LspHandler.IndexFilesForTest(files, CancellationToken.None);

        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, files[0], CancellationToken.None);

        foreach (InMemoryFile file in files)
        {
            Assert.False(file.IsIndexOnly, file.Name + " must be fully parsed");
        }
    }

    /// <summary>
    /// One level of nesting is still allowed, which is what a foreground expand
    /// needs: listing a module's children resolves the child module.
    /// </summary>
    /// <remarks>
    /// Without this, <c>WorkspaceHierarchyTests
    /// .ExpandBeforeBackgroundParseFinishes_ShowsInstances</c> fails - an expand
    /// that races the background parse lists an empty level.
    /// </remarks>
    [Fact]
    public void OneLevelOfNesting_IsStillAllowed()
    {
        InMemoryProject project = CreateProject(out _);

        InMemoryFile top = Add(project, "top.sv", "module top(); mid u_mid(); endmodule\n");
        InMemoryFile mid = Add(project, "mid.sv", "module mid; leaf u_leaf(); endmodule\n");
        Add(project, "leaf.sv", "module leaf; endmodule\n");

        LspHandler.IndexFilesForTest(new[] { top, mid }, CancellationToken.None);

        // Resolving mid from inside top's parse is one level: allowed.
        Assert.NotNull(
            ((SystemVerilogCore.Projects.IVerilogProject)project).Settings!
                .DefinitionNameSpace.Get("mid"));
    }

    private InMemoryFile Add(InMemoryProject project, string name, string text)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, text);
        return project.AddOrUpdateFile(new Uri(path).AbsoluteUri, path, text, true);
    }

    /// <summary>
    /// A cancelled Simulation-Setup walk stops instead of finishing the design,
    /// by throwing <see cref="OperationCanceledException"/>.
    /// </summary>
    /// <remarks>
    /// The walk checks the token between files, so a caller that gives up is not
    /// made to wait for the whole tree. Throwing (rather than returning a
    /// partial count) is the contract: the Simulation-Setup caller catches it
    /// and still runs the collector on what was parsed
    /// (<c>LspHandler.HierarchyMenu.cs</c>), so a cancelled walk costs the answer
    /// its completeness but not the whole row.
    /// </remarks>
    [Fact]
    public void ACancelledWalk_StopsEarly()
    {
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        List<InMemoryFile> files = CreateChain(project, 100);

        LspHandler.IndexFilesForTest(files, CancellationToken.None);

        using CancellationTokenSource cts = new();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            core.WalkAllHierarchiesToLeaves(
                new List<InMemoryProject> { project }, files[0], cts.Token));

        // Stopped before finishing: the LAST file of the chain was never reached.
        // (files[0] is parsed first, so it cannot be the evidence.)
        Assert.True(files[files.Count - 1].IsIndexOnly);
    }
}
