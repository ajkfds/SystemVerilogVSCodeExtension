using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using SystemVerilogCore;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// An <c>`include</c> resolves inside the workspace root the including file
/// lives under, and nowhere else.
/// </summary>
/// <remarks>
/// <para>
/// A project can own several workspace roots (a multi-root workspace adds a
/// folder to one project), and a project-relative path is only unique WITHIN a
/// root: <c>"defs.vh"</c> means "the defs.vh beside this file's root", not "any
/// defs.vh in any folder this project owns".
/// </para>
/// <para>
/// <b>What went wrong.</b> <c>ResolveIncludeSourceFile</c> matched the relative
/// path against every root the project owned, so a file in folder B doing
/// <c>`include "defs.vh"</c> picked up folder A's defs.vh. That is a
/// cross-project reference through a directive which has no way to spell one -
/// and it silently compiled the wrong header.
/// </para>
/// </remarks>
public class CrossRootIncludeTests : IDisposable
{
    private readonly string _rootA;
    private readonly string _rootB;

    public CrossRootIncludeTests()
    {
        string root = Path.Combine(Path.GetTempPath(), "svlsp_inc_" + Guid.NewGuid().ToString("N"));
        _rootA = Path.Combine(root, "A");
        _rootB = Path.Combine(root, "B");
        Directory.CreateDirectory(_rootA);
        Directory.CreateDirectory(_rootB);
    }

    public void Dispose()
    {
        try { Directory.Delete(Path.GetDirectoryName(_rootA)!, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
    }

    /// <summary>
    /// One project owning BOTH roots, so the relative path is ambiguous unless
    /// the lookup is narrowed to the including file's root.
    /// </summary>
    private InMemoryProject CreateProjectOwningBothRoots(out InMemorySystemVerilogCore core)
    {
        core = new InMemorySystemVerilogCore();
        InMemoryProject project = (InMemoryProject)core.GetOrCreateProjectPublic("projA");
        project.SetPluginRootPath(_rootA);
        // A second workspace folder added to the SAME project.
        project.WorkspaceRoots.Add(_rootB);
        return project;
    }

    private InMemoryFile Add(InMemoryProject project, string path, string text, bool isVerilog)
    {
        File.WriteAllText(path, text);
        return project.AddOrUpdateFile(new Uri(path).AbsoluteUri, path, text, isVerilog);
    }

    /// <summary>
    /// A file in root B does NOT see root A's header, even though one project
    /// owns both roots and both contain a <c>defs.vh</c>.
    /// </summary>
    /// <remarks>
    /// The reported bug. Measured before the fix: the include resolved to
    /// <c>A/defs.vh</c>; after: it does not resolve at all, which is correct
    /// because B has no defs.vh.
    /// </remarks>
    [Fact]
    public void AnInclude_DoesNotCrossRoots()
    {
        InMemoryProject project = CreateProjectOwningBothRoots(out InMemorySystemVerilogCore core);

        Add(project, Path.Combine(_rootA, "defs.vh"), "`define FROM_A 1\n", false);
        InMemoryFile bFile = Add(project, Path.Combine(_rootB, "b.sv"),
            "`include \"defs.vh\"\nmodule b(); endmodule\n", true);

        LspHandler.IndexFilesForTest(new List<InMemoryFile>(project.FilesInternal),
            CancellationToken.None);
        bFile.ForceBuild();

        SystemVerilogCore.Verilog.ParsedDocument parsed = bFile.PeekParsedDocument!;

        Assert.True(parsed.IncludeFiles.Count == 0,
            "the include must not resolve across roots, but it found: " +
            string.Join(",", parsed.IncludeFiles.Keys));
    }

    /// <summary>
    /// A header in the file's OWN root still resolves: the guard must not break
    /// the ordinary case.
    /// </summary>
    /// <remarks>
    /// The direction the fix must not break. Narrowing to the wrong root (or to
    /// none) would pass the test above and break every real include.
    /// </remarks>
    [Fact]
    public void AnInclude_InTheSameRoot_StillResolves()
    {
        InMemoryProject project = CreateProjectOwningBothRoots(out InMemorySystemVerilogCore core);

        // Same name in BOTH roots: the one in the including file's root must win.
        Add(project, Path.Combine(_rootA, "defs.vh"), "`define FROM_A 1\n", false);
        Add(project, Path.Combine(_rootB, "defs.vh"), "`define FROM_B 1\n", false);
        InMemoryFile bFile = Add(project, Path.Combine(_rootB, "b.sv"),
            "`include \"defs.vh\"\nmodule b(); endmodule\n", true);

        LspHandler.IndexFilesForTest(new List<InMemoryFile>(project.FilesInternal),
            CancellationToken.None);
        bFile.ForceBuild();

        SystemVerilogCore.Verilog.ParsedDocument parsed = bFile.PeekParsedDocument!;

        Assert.Single(parsed.IncludeFiles);
        SystemVerilogCore.Data.VerilogIncludeFile include =
            new List<SystemVerilogCore.Data.VerilogIncludeFile>(
                parsed.IncludeFiles.Values)[0];
        Assert.NotNull(include.SourceFile);
        // `Id` is the document URI, so compare the decoded absolute path.
        string sourcePath = new Uri(include.SourceFile!.Id).LocalPath;
        Assert.StartsWith(_rootB, sourcePath, StringComparison.OrdinalIgnoreCase);
    }
}
