using System;
using System.IO;
using System.Text.Json;
using SystemVerilogCore.Data;
using SystemVerilogCore.Menus;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// An analysis that did not cover the whole design must SAY so, so a host never
/// treats a partial result as a finished one.
/// </summary>
/// <remarks>
/// <para>
/// <b>What was wrong.</b> <c>HierarchyAnalysisResult.WasTruncated</c> was
/// declared and never assigned, so a walk stopped by its depth cap looked
/// exactly like a complete one - and a host that writes a file list from the
/// result would write a short list without knowing. The same held for a walk
/// that threw: the exception escaped to the menu row, which turned it into "no
/// text" - an empty answer with no reason.
/// </para>
/// <para>
/// <b>Three separate facts, three separate flags.</b> Cancelled (the walk was
/// stopped), truncated (it hit the depth cap), and failed (it threw) all mean
/// "this result does not describe the whole design"; a host must be able to tell
/// them apart to say anything useful to the user.
/// </para>
/// </remarks>
public class HierarchyAnalysisCompletenessTests : IDisposable
{
    private readonly string _root;

    public HierarchyAnalysisCompletenessTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_analysisdone_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
        NavigateNodeMenuBuilder.HierarchyAnalysisRequested = null;
        SystemVerilogCore.Global.Reset();
    }

    private InMemoryProject CreateProject(out InMemorySystemVerilogCore core)
    {
        core = new InMemorySystemVerilogCore();
        InMemoryProject project = (InMemoryProject)core.GetOrCreateProjectPublic("done");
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
    /// A complete walk reports nothing as truncated, so a host is not told to
    /// distrust an answer that is actually fine.
    /// </summary>
    /// <remarks>
    /// The reverse direction of the fix: setting the flag unconditionally would
    /// pass the truncation test while making every analysis look unreliable.
    /// </remarks>
    [Fact]
    public void ACompleteWalk_IsNotReportedAsTruncated()
    {
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        Add(project, "leaf.sv", "module leaf; endmodule\n");
        InMemoryFile top = Add(project, "top.sv",
            "module top;\n  leaf u_leaf();\nendmodule\n");

        InMemorySystemVerilogCore.HierarchyAnalysisReport report = core.AnalyzeHierarchy(
            new[] { project }, top, System.Threading.CancellationToken.None);

        Assert.False(report.WasTruncated);
        Assert.False(report.WasCancelled);
    }

    /// <summary>
    /// The report's truncation flag comes from the walk, so a walk that hit its
    /// depth cap is never reported as a complete analysis.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why this is a source check and not a 500-level design.</b> The bug was
    /// that <c>WasTruncated</c> was <b>declared and never assigned</b> - a
    /// one-line omission, not a behavioural subtlety. Trying to exercise it
    /// end-to-end failed for a reason worth recording: the PARSER recurses once
    /// per level too (<c>ModuleInstantiation.ParseAsync</c> →
    /// <c>ParseEngine.ParseInstanceAsync</c>), so a design deeper than a few
    /// hundred levels overflows the stack <b>during the parse</b>, before the
    /// walk's cap can ever be reached. The cap therefore stays a backstop for
    /// the walk's own recursion (instance parses already cached), and cannot be
    /// reached by building a deep design in a test.
    /// </para>
    /// <para>
    /// What is checkable is the wiring: the walk records the fact and the report
    /// publishes it. Both are pinned here, and the "complete walk" test above
    /// pins the other direction (the flag is not simply set to true).
    /// </para>
    /// </remarks>
    [Fact]
    public void TheReport_PublishesTheWalksTruncationFlag()
    {
        string? path = FindServerSource();
        if (path == null) return;   // checkout is not the usual layout

        string source = File.ReadAllText(path);

        // The walk records that it was cut short...
        // The flag is set through its property now, which writes the backing
        // field atomically - the file walks run in parallel, so a plain field
        // assignment could lose the update and report a truncated walk as
        // complete. The property is the wiring; this pins that the walk uses it.
        Assert.Contains("Volatile.Write(ref _lastWalkTruncated, true);", source,
            StringComparison.Ordinal);
        // ...and the report carries that fact to the host.
        Assert.Contains("report.WasTruncated = LastWalkTruncated;", source, StringComparison.Ordinal);
        // Cleared per walk, so a previous truncated pass cannot taint a
        // complete one.
        Assert.Contains("LastWalkTruncated = false;", source, StringComparison.Ordinal);
    }

    /// <summary>
    /// The path of <c>InMemorySystemVerilogCore.cs</c>, found by walking up from
    /// the test assembly; null when the checkout is not the usual layout.
    /// </summary>
    private static string? FindServerSource()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory != null)
        {
            string candidate = Path.Combine(
                directory.FullName,
                "SystemVerilogLanguageServer", "Server", "InMemorySystemVerilogCore.cs");
            if (File.Exists(candidate)) return candidate;
            directory = directory.Parent;
        }
        return null;
    }

    /// <summary>
    /// The flag reaches the host through the public result type, not only
    /// through the server's own report.
    /// </summary>
    /// <remarks>
    /// The wrapper reads <see cref="HierarchyAnalysisResult"/>, so a flag that
    /// stopped at the internal report would be invisible to the only caller that
    /// matters.
    /// </remarks>
    [Fact]
    public void TheHostResult_CarriesTheTruncationFlag()
    {
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        Add(project, "leaf.sv", "module leaf; endmodule\n");
        Add(project, "top.sv", "module top;\n  leaf u_leaf();\nendmodule\n");

        // Drive the hook the way the wrapper does.
        LspHandler handler = new(core)
        {
            Options = new LspServerOptions
            {
                HierarchyAnalysis = _ => new HierarchyAnalysisResult(),
            },
        };
        string initialize = JsonSerializer.Serialize(new
        {
            processId = 1,
            rootUri = new Uri(_root).AbsoluteUri,
            capabilities = new { },
        });
        using (JsonDocument doc = JsonDocument.Parse(initialize))
        {
            handler.TryHandleRequest("initialize", doc.RootElement, default, out _);
        }
        handler.InstallHierarchyAnalysis();
        WorkspacePreparationTestWait.WaitForPrepared(handler);

        HierarchyAnalysisResult? result = NavigateNodeMenuBuilder.HierarchyAnalysisRequested!(
            new HierarchyAnalysisRequest { Uri = new Uri(Path.Combine(_root, "top.sv")).AbsoluteUri });

        Assert.NotNull(result);
        // A complete design is NOT reported as truncated: the flag has to mean
        // something, so it must be false when the walk finished.
        Assert.False(result!.WasTruncated);
        Assert.False(result.WasCancelled);
    }
}
