using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using SystemVerilogCore;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// Simulation Setup must not report a module as unresolved when it IS declared.
/// </summary>
/// <remarks>
/// <para>
/// A parse records the names it could not resolve in
/// <c>ParsedDocument.UnfoundModules</c>, and that list is never cleared by a
/// later pass - only a NEW parse result replaces it. A file parsed before the
/// file that declares its dependency therefore keeps reporting "unfound module"
/// for the rest of the session, and the setup prints those entries verbatim.
/// </para>
/// <para>
/// <b>This is the reported symptom</b>: "unresolved file がたくさんあります" when
/// invoking Simulation Setup. The walk alone does not fix it, because
/// <c>EnsureBuiltForResolve</c> is a no-op for a file that already has a full
/// parse.
/// </para>
/// </remarks>
public class SimulationSetupUnfoundTests : IDisposable
{
    private readonly string _root;

    public SimulationSetupUnfoundTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_unfound_" + Guid.NewGuid().ToString("N"));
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
        project.AddOrUpdateFile(new Uri(path).AbsoluteUri, path, text, true);
        return (InMemoryFile)project.FindFile(new Uri(path).AbsoluteUri)!;
    }

    /// <summary>
    /// The setup of a chain reports no unresolved module, whatever order the
    /// files were parsed in.
    /// </summary>
    /// <remarks>
    /// The files are added dependent-first, which is the worst order: <c>top</c>
    /// is parsed while <c>mid</c> and <c>leaf</c> are still unparsed, so it
    /// records both as unfound. The walk then parses them, and the second pass
    /// has to clear the stale entries.
    /// </remarks>
    [Fact]
    public void AChain_ReportsNoUnresolvedModules()
    {
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);

        // Dependent first: the parse of top cannot resolve mid / leaf.
        InMemoryFile top = Add(project, "top.sv", "module top(); mid u_mid(); endmodule\n");
        Add(project, "mid.sv", "module mid(); leaf u_leaf(); endmodule\n");
        Add(project, "leaf.sv", "module leaf(); endmodule\n");

        List<InMemoryFile> files = new(project.FilesInternal);

        // NO index pass: the modules are registered only by the parses
        // themselves, so top's parse sees neither mid nor leaf and records them
        // as unfound. That is the state Simulation Setup must not report.

        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, top, CancellationToken.None);

        // No file still claims an unresolved module.
        foreach (InMemoryFile file in files)
        {
            SystemVerilogCore.Verilog.ParsedDocument parsed = file.PeekParsedDocument!;
            Assert.True(parsed.UnfoundModules.Count == 0,
                file.Name + " still reports unfound: [" +
                string.Join(",", parsed.UnfoundModules) + "]");
        }

        SystemVerilogCore.Data.SimulationSetup? setup =
            SystemVerilogCore.Data.SimulationSetup.Create(top, "top");
        Assert.NotNull(setup);
        Assert.Empty(setup!.UnfoundModules);
        Assert.Equal(3, setup.Files.Count);
    }

    /// <summary>
    /// A module that genuinely is not declared is STILL reported: the second
    /// pass must not paper over a real missing dependency.
    /// </summary>
    /// <remarks>
    /// The direction the fix must not break. Clearing the list unconditionally
    /// (or skipping the report) would pass the test above and hide a broken
    /// design.
    /// </remarks>
    [Fact]
    public void AReallyMissingModule_IsStillReported()
    {
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        InMemoryFile top = Add(project, "top.sv",
            "module top(); nowhere u_missing(); endmodule\n");

        LspHandler.IndexFilesForTest(new[] { top }, CancellationToken.None);
        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, top, CancellationToken.None);

        SystemVerilogCore.Data.SimulationSetup? setup =
            SystemVerilogCore.Data.SimulationSetup.Create(top, "top");

        Assert.NotNull(setup);
        Assert.NotEmpty(setup!.UnfoundModules);
    }
}
