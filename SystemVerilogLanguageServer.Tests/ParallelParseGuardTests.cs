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
/// The full parse resolves cross-file names through the project name spaces,
/// and a name-space lookup BUILDS the declaring file. Two files that instantiate
/// each other therefore used to start a build of each other, each holding its
/// own <c>_buildLock</c>: an ABBA deadlock that hung any parallel pass, with as
/// few as two files.
/// </summary>
/// <remarks>
/// <para>
/// The lazy build is deliberately KEPT (a hover / completion lookup must still
/// parse the declaring file). What is refused is the NESTED build: while one
/// file is building, a lookup that would build a different file answers from
/// what that file already holds. The pass that is running builds it anyway, and
/// the second pass (<c>RebuildIfHasErrors</c>) resolves what the first could
/// not.
/// </para>
/// <para>
/// <b>Why these tests start with the index pass.</b> Before the index pass a
/// cross-lookup simply MISSES (nothing is registered), so no nested build
/// starts and a parallel full parse finishes even without the guard. The index
/// pass registers every NAME first, which is exactly what makes the lookups hit
/// - so a regression here would only show up with the index pass in front.
/// </para>
/// </remarks>
public class ParallelParseGuardTests : IDisposable
{
    private readonly string _root;

    public ParallelParseGuardTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_guard_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
    }

    /// <summary>Files that instantiate each other in a cycle.</summary>
    private List<InMemoryFile> CreateCyclicProject(int count, out InMemoryProject project)
    {
        project = (InMemoryProject)new InMemorySystemVerilogCore().GetOrCreateProjectPublic("probe");
        project.SetPluginRootPath(_root);

        List<InMemoryFile> files = new();
        for (int i = 0; i < count; i++)
        {
            int next = (i + 1) % count;
            StringBuilder text = new();
            text.Append("module m").Append(i).Append(" #(parameter W = 8) (\n");
            text.Append("  input logic clk\n);\n");
            text.Append("  m").Append(next).Append(" u_next();\n");
            text.Append("endmodule\n");

            string path = Path.Combine(_root, "m" + i + ".sv");
            File.WriteAllText(path, text.ToString());
            files.Add(project.AddOrUpdateFile(
                new Uri(path).AbsoluteUri, path, text.ToString(), true));
        }
        return files;
    }

    /// <summary>
    /// Runs <paramref name="body"/> on two threads as workers of a parallel
    /// pass, and reports whether BOTH finished within
    /// <paramref name="timeout"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two threads, not <c>Parallel.For</c>: the deadlock is an ABBA cycle
    /// between exactly two builds, so two callers are the minimal shape that
    /// reproduces it. A <c>Parallel.For</c> may schedule both iterations onto
    /// one thread and hide the bug.
    /// </para>
    /// <para>
    /// Each thread is marked with <c>BeginParallelPass</c> because that is what
    /// the real pass does - the nested-build guard is scoped to a pass worker
    /// (a foreground expand keeps the lazy build). Without the marking this
    /// test would be exercising a configuration the server never runs.
    /// </para>
    /// </remarks>
    private static bool RunOnTwoThreads(Action<int> body, TimeSpan timeout)
    {
        using CountdownEvent both = new(initialCount: 2);
        void Run(int parity)
        {
            using IDisposable pass = InMemoryFile.BeginParallelPass();
            try { body(parity); }
            catch (Exception) { /* a per-file failure is not what this measures */ }
            finally { both.Signal(); }
        }

        Thread a = new(() => Run(0)) { IsBackground = true };
        Thread b = new(() => Run(1)) { IsBackground = true };
        a.Start();
        b.Start();
        return both.Wait(timeout);
    }

    /// <summary>
    /// The reported failure: a parallel full parse of mutually-instantiating
    /// files, after the index pass registered their names.
    /// </summary>
    /// <remarks>
    /// Without the guard this hangs forever (measured: never returns). With it,
    /// the pass finishes. The assertion is on "finished", not on elapsed time:
    /// a deadlocked pass never returns, which is the correct signal.
    /// </remarks>
    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    public void ParallelFullParse_AfterTheIndexPass_DoesNotDeadlock(int count)
    {
        List<InMemoryFile> files = CreateCyclicProject(count, out _);

        // Registers every module NAME (bodies skipped), so every cross-lookup
        // now HITS and would nest a build of the other file.
        LspHandler.IndexFilesForTest(files, CancellationToken.None);

        bool finished = RunOnTwoThreads(
            parity =>
            {
                for (int i = parity; i < count; i += 2) files[i].EnsureBuiltForResolve();
            },
            TimeSpan.FromSeconds(20));

        Assert.True(finished, "the parallel full parse deadlocked (nested build of another file)");
    }

    /// <summary>
    /// The lazy build is still there: a reader that is NOT inside any build
    /// still resolves a cross-file name, which means the declaring file was
    /// parsed on demand.
    /// </summary>
    /// <remarks>
    /// This is the half the guard must not break. Answering from "what the file
    /// already holds" is only allowed inside a build; a hover or a completion
    /// request is not inside one and must still build.
    /// </remarks>
    [Fact]
    public void ALookupOutsideABuild_StillParsesTheDeclaringFile()
    {
        List<InMemoryFile> files = CreateCyclicProject(2, out InMemoryProject project);

        LspHandler.IndexFilesForTest(files, CancellationToken.None);

        SystemVerilogCore.Verilog.VerilogProjectSettings settings =
            (SystemVerilogCore.Verilog.VerilogProjectSettings)
            ((SystemVerilogCore.Projects.IVerilogProject)project).Settings!;

        // m1 is declared by files[1], which is still index-only: resolving it
        // from here (no build in progress) has to parse that file.
        object? element = settings.DefinitionNameSpace.Get("m1");

        Assert.NotNull(element);
        Assert.False(files[1].IsIndexOnly, "the lazy lookup must have built the declaring file");
    }

    /// <summary>
    /// A build in progress does not lose the file it is building: the nested
    /// lookup answers "not there yet" rather than clearing the outer file's
    /// tables and leaving them empty.
    /// </summary>
    /// <remarks>
    /// <c>Rebuild</c> empties the tables and then relies on <c>EnsureBuilt</c>
    /// to refill them. If the guard skipped that build, the file would be left
    /// cleared - so the guard has to be checked BEFORE the clears. This pins
    /// that ordering.
    /// </remarks>
    [Fact]
    public void TheFileBeingBuilt_KeepsItsParseResult()
    {
        List<InMemoryFile> files = CreateCyclicProject(2, out _);

        LspHandler.IndexFilesForTest(files, CancellationToken.None);

        // Full parse of every file (sequential, so nothing is racing).
        foreach (InMemoryFile file in files) file.EnsureBuiltForResolve();

        SystemVerilogCore.Verilog.ParsedDocument? first = files[0].PeekParsedDocument;
        Assert.NotNull(first);

        // A second pass must not leave the file with no parse result.
        foreach (InMemoryFile file in files) file.RebuildIfHasErrors();

        Assert.NotNull(files[0].PeekParsedDocument);
    }
}
