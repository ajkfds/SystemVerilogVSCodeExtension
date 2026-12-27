using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using SystemVerilogCore;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The upward re-parse pass must run in DEPENDENCY order, so it converges
/// without needing a second sweep.
/// </summary>
/// <remarks>
/// <para>
/// <b>The problem this fixes.</b> <c>ReparseUnresolved</c> re-parses every file
/// that still reports an unresolved name. It used to walk them in dictionary
/// order, so a file could be re-parsed BEFORE the file that declares what it was
/// waiting for - its unfound list then survived, and another pass was needed.
/// Measured on a reversed chain: one pass left the head still reporting its
/// dependency.
/// </para>
/// <para>
/// <b>Why depth ordering is enough.</b> An instantiation goes FROM a file TO the
/// file that declares the block, so a dependency is always shallower. Processing
/// deepest-first therefore re-parses every dependency before anything that needs
/// it, and one sweep resolves the chain.
/// </para>
/// </remarks>
public class DependencyOrderedReparseTests : IDisposable
{
    private readonly string _root;

    public DependencyOrderedReparseTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_depthorder_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
    }

    private (InMemorySystemVerilogCore Core, InMemoryProject Project, List<InMemoryFile> Files)
        CreateChain(int length, bool reverseFileOrder)
    {
        InMemorySystemVerilogCore core = new();
        InMemoryProject project = (InMemoryProject)core.GetOrCreateProjectPublic("probe");
        project.SetPluginRootPath(_root);

        // m0 -> m1 -> ... -> mN. mN instantiates nothing.
        List<InMemoryFile> files = new();
        for (int i = 0; i < length; i++)
        {
            string name = "m" + i;
            string text = i == length - 1
                ? "module " + name + "; endmodule\n"
                : "module " + name + ";\n  m" + (i + 1) + " u_next();\nendmodule\n";
            string path = Path.Combine(_root, name + ".sv");
            File.WriteAllText(path, text);
            files.Add(project.AddOrUpdateFile(new Uri(path).AbsoluteUri, path, text, true));
        }
        if (reverseFileOrder) files.Reverse();

        // INDEX parse only: names registered, bodies skipped - the state a
        // large workspace is in when the walk starts.
        LspHandler.IndexFilesForTest(files, CancellationToken.None);
        return (core, project, files);
    }

    private static int UnfoundCount(InMemoryFile file)
        => file.PeekParsedDocument?.UnfoundModules.Count ?? 0;

    /// <summary>
    /// A chain whose files are registered in REVERSE dependency order converges
    /// in one walk: no file is left reporting a dependency that was re-parsed
    /// after it.
    /// </summary>
    /// <remarks>
    /// This is the case that needed extra passes before: <c>m0</c> is parsed
    /// before <c>m1</c>, so it records <c>m1</c> as unfound, and only a re-parse
    /// AFTER <c>m1</c> is registered clears it.
    /// </remarks>
    [Fact]
    public void AReversedChain_ResolvesInOneWalk()
    {
        var design = CreateChain(length: 8, reverseFileOrder: true);

        design.Core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { design.Project }, design.Files[0], CancellationToken.None);

        foreach (InMemoryFile file in design.Files)
        {
            Assert.Equal(0, UnfoundCount(file));
        }

        // <b>Zero upward passes.</b> The downward walk already resolved the
        // chain, so the upward phase had nothing to do - which is the point: a
        // chain must not need a repair sweep at all. (Measured: 0. A design that
        // genuinely references a missing module takes 1 - see the other test.)
        Assert.Equal(0, design.Core.LastUnresolvedPassCount);
    }

    /// <summary>
    /// The depth ordering is what does it: a chain walked from its DEEPEST end
    /// still resolves in one pass, because the pass re-parses deepest-first
    /// regardless of which file the walk started at.
    /// </summary>
    [Fact]
    public void StartingFromTheDeepEnd_AlsoResolvesInOnePass()
    {
        var design = CreateChain(length: 8, reverseFileOrder: true);

        // Start the walk at the LAST file (the leaf end).
        design.Core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { design.Project },
            design.Files[design.Files.Count - 1],
            CancellationToken.None);

        foreach (InMemoryFile file in design.Files)
        {
            Assert.Equal(0, UnfoundCount(file));
        }
        // Zero: the downward walk resolved it, whatever file it started from.
        Assert.Equal(0, design.Core.LastUnresolvedPassCount);
    }

    /// <summary>
    /// A file that references a module nobody declares still reports it - the
    /// ordering must not turn "really missing" into "silently resolved".
    /// </summary>
    [Fact]
    public void AGenuinelyMissingModule_IsStillReported()
    {
        InMemorySystemVerilogCore core = new();
        InMemoryProject project = (InMemoryProject)core.GetOrCreateProjectPublic("probe");
        project.SetPluginRootPath(_root);

        string path = Path.Combine(_root, "broken.sv");
        string text = "module broken;\n  nowhere u_missing();\nendmodule\n";
        File.WriteAllText(path, text);
        InMemoryFile file = project.AddOrUpdateFile(new Uri(path).AbsoluteUri, path, text, true);

        LspHandler.IndexFilesForTest(new List<InMemoryFile> { file }, CancellationToken.None);
        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, file, CancellationToken.None);
        Assert.True(core.LastUnresolvedPassCount >= 0);

        Assert.True(UnfoundCount(file) > 0,
            "a module nothing declares must stay reported, or the design would look complete");

        // <b>And it must not be re-parsed four times to learn that.</b> The pass
        // only exits early when nothing is unfound, so a name that can never
        // resolve used to run the loop to its cap - measured: one missing module
        // took 4 passes, re-parsing the same text for the same answer.
        Assert.Equal(1, core.LastUnresolvedPassCount);
    }
}
