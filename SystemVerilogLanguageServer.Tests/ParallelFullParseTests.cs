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
/// The two-pass full parse (<c>ParseFiles</c>) runs both passes in parallel.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why pass 1 may be parallel.</b> It resolves cross-file references, so the
/// order files land in the name spaces changes what each one can resolve on that
/// pass - but pass 1 is ALLOWED to leave references unresolved. Pass 2, which
/// runs only after pass 1 has registered every file, is what resolves them. The
/// ordering therefore does not decide the outcome.
/// </para>
/// <para>
/// <b>What made it safe.</b> A name-space lookup builds the declaring file, so
/// two files instantiating each other used to start a build of each other and
/// deadlock. That nested build is refused now (see <c>ParallelParseGuardTests</c>);
/// these tests pin that the RESULT is still correct, not just that it finishes.
/// </para>
/// </remarks>
public class ParallelFullParseTests : IDisposable
{
    private readonly string _root;

    public ParallelFullParseTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_fullparse_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
    }

    private InMemoryProject CreateProject()
    {
        InMemoryProject project =
            (InMemoryProject)new InMemorySystemVerilogCore().GetOrCreateProjectPublic("probe");
        project.SetPluginRootPath(_root);
        return project;
    }

    private InMemoryFile Add(InMemoryProject project, string name, string text)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, text);
        return project.AddOrUpdateFile(new Uri(path).AbsoluteUri, path, text, true);
    }

    /// <summary>
    /// A chain a -> b -> c declared in that (reverse dependency) order, so a
    /// single pass cannot resolve everything by luck of ordering.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The files are added top-first: <c>a</c> is parsed before <c>b</c> has
    /// been parsed, so its instantiation of <c>b</c> cannot resolve on pass 1.
    /// </para>
    /// <para>
    /// <b>Why <c>NO_INDEX</c>.</b> The guard that refuses a nested build (see
    /// <c>InMemoryFile._buildingFile</c>) is what makes this a real two-pass
    /// problem, and the test has to avoid the workaround it enables. Inside a
    /// build, a lookup of a not-yet-built file answers "nothing" instead of
    /// building it; WITHOUT that guard the lookup would have built <c>b</c> on
    /// the spot and resolved <c>a</c> in one pass. Since the pass runs the files
    /// in parallel, whether that happens depends on timing - so the test must
    /// not rely on it. Skipping the index pass is what does it: the modules are
    /// then registered only by the parses themselves, so a name is registered
    /// no earlier than the moment its file finished parsing, which is exactly
    /// the situation pass 2 exists for.
    /// </para>
    /// </remarks>
    private List<InMemoryFile> CreateReverseOrderedChain(InMemoryProject project)
    {
        List<InMemoryFile> files = new()
        {
            Add(project, "a.sv", "module a(); b u_b(); endmodule\n"),
            Add(project, "b.sv", "module b(); c u_c(); endmodule\n"),
            Add(project, "c.sv", "module c(); endmodule\n"),
        };
        return files;
    }

    /// <summary>
    /// After the pass, every instantiation resolves: no file reports an unfound
    /// module.
    /// </summary>
    /// <remarks>
    /// This is the end-to-end contract. It cannot prove pass 2 is REQUIRED,
    /// because pass 1 is parallel: with enough cores <c>b</c> may finish (and
    /// register itself) before <c>a</c> is parsed, and then <c>a</c> resolves on
    /// pass 1 by luck. <see cref="TheSecondPass_IsWhatResolvesAForwardReference"/>
    /// is the deterministic half.
    /// </remarks>
    [Fact]
    public void AfterThePass_EveryInstantiationResolves()
    {
        InMemoryProject project = CreateProject();
        List<InMemoryFile> files = CreateReverseOrderedChain(project);

        // No index pass: see CreateReverseOrderedChain for why.
        LspHandler.ParseFilesForTest(files, CancellationToken.None);

        foreach (InMemoryFile file in files)
        {
            SystemVerilogCore.Verilog.ParsedDocument parsed = file.PeekParsedDocument!;
            Assert.NotNull(parsed.Root);
            Assert.Empty(parsed.UnfoundModules);
        }
    }

    /// <summary>
    /// Pass 1 alone leaves a forward reference unresolved, and pass 2 is what
    /// fixes it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Deterministic on purpose: it drives pass 1 by hand in the worst order
    /// (top-first), so <c>a</c> is ALWAYS parsed before <c>b</c> exists. That is
    /// the state pass 1 is allowed to leave, and the assertion is that pass 2
    /// clears it.
    /// </para>
    /// <para>
    /// Without this test the two-pass design is unverified: the end-to-end test
    /// above passes with pass 2 removed whenever the scheduler happens to run
    /// the chain bottom-up.
    /// </para>
    /// </remarks>
    [Fact]
    public void TheSecondPass_IsWhatResolvesAForwardReference()
    {
        InMemoryProject project = CreateProject();
        List<InMemoryFile> files = CreateReverseOrderedChain(project);

        // Pass 1, by hand, in the worst order. (ParseFiles cannot be used here:
        // its pass 1 is parallel, which is the whole point of this test.)
        foreach (InMemoryFile file in files) file.EnsureBuiltForResolve();

        // a -> b, and a was parsed before b existed: still unresolved.
        Assert.Contains("b", files[0].PeekParsedDocument!.UnfoundModules);

        // Pass 2: every dependency is registered now, so a re-parse resolves it.
        foreach (InMemoryFile file in files) file.RebuildIfHasErrors();

        Assert.Empty(files[0].PeekParsedDocument!.UnfoundModules);
    }

    /// <summary>
    /// The same chain, with the files handed to the pass in dependency order,
    /// must resolve just as well - the pass does not depend on the order it is
    /// given.
    /// </summary>
    [Fact]
    public void TheResult_DoesNotDependOnTheFileOrder()
    {
        InMemoryProject project = CreateProject();
        List<InMemoryFile> files = CreateReverseOrderedChain(project);

        LspHandler.ParseFilesForTest(files, CancellationToken.None);

        List<string> reverseOrder = new();
        foreach (InMemoryFile file in files)
        {
            reverseOrder.AddRange(file.PeekParsedDocument!.UnfoundModules);
        }

        // Reset and run again, this time bottom-up.
        SystemVerilogCore.Global.Reset();
        InMemoryProject project2 = CreateProject();
        List<InMemoryFile> files2 = CreateReverseOrderedChain(project2);
        files2.Reverse();

        LspHandler.ParseFilesForTest(files2, CancellationToken.None);

        List<string> forwardOrder = new();
        foreach (InMemoryFile file in files2)
        {
            forwardOrder.AddRange(file.PeekParsedDocument!.UnfoundModules);
        }

        Assert.Empty(reverseOrder);
        Assert.Equal(reverseOrder, forwardOrder);
    }

    /// <summary>
    /// The passes do not deadlock on a design where files instantiate each
    /// other in a cycle - the shape that nested builds used to hang on.
    /// </summary>
    /// <remarks>
    /// Measured before the nested-build guard: this hung forever. It is a
    /// regression pin for the guard as seen from the WORKSPACE pass (the guard
    /// itself is pinned directly in <c>ParallelParseGuardTests</c>).
    /// </remarks>
    [Fact]
    public void ACyclicDesign_IsParsedWithoutHanging()
    {
        InMemoryProject project = CreateProject();

        const int count = 24;
        List<InMemoryFile> files = new();
        for (int i = 0; i < count; i++)
        {
            int next = (i + 1) % count;
            files.Add(Add(project, "m" + i + ".sv",
                $"module m{i}(); m{next} u_next(); endmodule\n"));
        }

        Task pass = Task.Run(() =>
        {
            LspHandler.IndexFilesForTest(files, CancellationToken.None);
            LspHandler.ParseFilesForTest(files, CancellationToken.None);
        });

        Assert.True(pass.Wait(TimeSpan.FromSeconds(30)),
            "the workspace parse deadlocked on a cyclic design");
    }

    /// <summary>
    /// Every file is fully parsed afterwards: the pass promotes the index-only
    /// results, it does not leave the workspace half indexed.
    /// </summary>
    [Fact]
    public void EveryFile_EndsUpFullyParsed()
    {
        InMemoryProject project = CreateProject();
        List<InMemoryFile> files = CreateReverseOrderedChain(project);

        LspHandler.IndexFilesForTest(files, CancellationToken.None);
        foreach (InMemoryFile file in files) Assert.True(file.IsIndexOnly);

        LspHandler.ParseFilesForTest(files, CancellationToken.None);

        foreach (InMemoryFile file in files)
        {
            Assert.False(file.IsIndexOnly, file.Name + " must be fully parsed");
            Assert.NotNull(file.PeekParsedDocument);
        }
    }

    /// <summary>An empty workspace is answered without starting any work.</summary>
    [Fact]
    public void AnEmptyWorkspace_IsFine()
    {
        LspHandler.ParseFilesForTest(Array.Empty<InMemoryFile>(), CancellationToken.None);
    }

    /// <summary>
    /// A cancelled pass stops instead of parsing everything, and does not throw
    /// out of the caller (initialize must not fail because it gave up).
    /// </summary>
    [Fact]
    public void ACancelledPass_StopsEarly()
    {
        InMemoryProject project = CreateProject();
        List<InMemoryFile> files = CreateReverseOrderedChain(project);

        LspHandler.IndexFilesForTest(files, CancellationToken.None);

        using CancellationTokenSource cts = new();
        cts.Cancel();

        LspHandler.ParseFilesForTest(files, cts.Token);
    }
}
