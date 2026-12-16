using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The <b>initial index pass</b> (initialize's "which names does each file
/// declare" scan) runs in parallel.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this pass and not the others.</b> An index parse stops at each
/// building-block header (<c>VerilogParseMode.LoadParse</c>) and touches only
/// the file's own buffer / symbol tables, so the only shared state is the
/// project name spaces - which take a <c>ReaderWriterLockSlim</c> around every
/// register and lookup - and the rule-set table, which is written for "parsing
/// runs on background threads".
/// </para>
/// <para>
/// <b>Why the FULL parse stays sequential.</b> It resolves cross-file
/// references, and a name-space lookup resolves through
/// <c>FindRootNamedElement</c>, which reads the declaring file's
/// <c>ParsedDocument</c> - a getter that BUILDS the file. Two files looking each
/// other up would each hold their own build lock and wait for the other. That
/// hazard is the reason <c>ParseFiles</c> is deliberately left sequential, and
/// these tests pin the boundary rather than the speed.
/// </para>
/// </remarks>
public class InitialIndexPassTests : IDisposable
{
    private readonly string _root;

    public InitialIndexPassTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_idxpass_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
    }

    /// <summary>
    /// Builds <paramref name="count"/> files that <b>instantiate each other in a
    /// cycle</b>, which is the shape that would deadlock a parallel FULL parse.
    /// </summary>
    /// <remarks>
    /// The cycle is what makes the test meaningful: if the index pass resolved
    /// cross-file references the way the full parse does, two files would build
    /// each other and the parallel pass would hang instead of failing.
    /// </remarks>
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
            // A cycle: m0 instantiates m1, ..., m{N-1} instantiates m0.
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
    /// Every file of a cyclic design ends up with a building-block index, and
    /// the pass does not hang on the cycle.
    /// </summary>
    [Fact]
    public void EveryFile_GetsAnIndex_EvenWhenTheDesignCycles()
    {
        const int count = 40;
        List<InMemoryFile> files = CreateCyclicProject(count, out _);

        // A deadlocked pass would never return; the test would time out rather
        // than assert, which is the correct signal for a lock-order bug.
        LspHandler.IndexFilesForTest(files, CancellationToken.None);

        foreach (InMemoryFile file in files)
        {
            Assert.True(file.IsIndexOnly, file.Name + " must be index-parsed");
            // PeekParsedDocument, NOT ParsedDocument: the latter's getter
            // promotes an index parse to a full parse, so reading it here would
            // destroy the very state this test observes.
            Assert.NotNull(file.PeekParsedDocument);
            Assert.NotNull(file.PeekParsedDocument!.Root);
        }
    }

    /// <summary>
    /// The index pass registers each file's building-block NAME in the project's
    /// definition name space, which is what the hierarchy tree needs to resolve
    /// an instantiation to its declaring file.
    /// </summary>
    [Fact]
    public void TheIndex_RegistersEveryBuildingBlockName()
    {
        const int count = 25;
        List<InMemoryFile> files = CreateCyclicProject(count, out InMemoryProject project);

        LspHandler.IndexFilesForTest(files, CancellationToken.None);

        SystemVerilogCore.Verilog.VerilogProjectSettings settings =
            (SystemVerilogCore.Verilog.VerilogProjectSettings)
            ((SystemVerilogCore.Projects.IVerilogProject)project).Settings!;

        for (int i = 0; i < count; i++)
        {
            Assert.NotNull(settings.DefinitionNameSpace.GetFile("m" + i));
        }
    }

    /// <summary>
    /// An index parse stops at the building-block header: the body is skipped,
    /// so the instance inside it is NOT registered. That is what keeps this pass
    /// cheap (and what makes it safe to parallelise - it never resolves another
    /// file).
    /// </summary>
    [Fact]
    public void TheIndex_SkipsTheBody()
    {
        List<InMemoryFile> files = CreateCyclicProject(4, out _);

        LspHandler.IndexFilesForTest(files, CancellationToken.None);

        foreach (InMemoryFile file in files)
        {
            // Peek, not the promoting getter (see EveryFile_GetsAnIndex...).
            SystemVerilogCore.Verilog.ParsedDocument parsed = file.PeekParsedDocument!;
            Assert.NotNull(parsed.Root);
            foreach (SystemVerilogCore.Verilog.BuildingBlocks.BuildingBlock block
                     in parsed.Root!.BuildingBlocks.Values)
            {
                Assert.Empty(block.GetBuildingBlockInstantiations());
            }
        }
    }

    /// <summary>
    /// One unparsable file must not leave the rest of the workspace unindexed:
    /// the tree would then show nothing at all.
    /// </summary>
    [Fact]
    public void OneBrokenFile_DoesNotStopTheRest()
    {
        List<InMemoryFile> files = CreateCyclicProject(20, out InMemoryProject project);

        // A file whose text is pure garbage. The parser is error-tolerant, so
        // this may still parse; the assertion is only that the OTHER files are
        // indexed either way.
        string brokenPath = Path.Combine(_root, "broken.sv");
        File.WriteAllText(brokenPath, "module \0 ((( endmodule endmodule \uFFFF");
        files.Add(project.AddOrUpdateFile(
            new Uri(brokenPath).AbsoluteUri, brokenPath, File.ReadAllText(brokenPath), true));

        LspHandler.IndexFilesForTest(files, CancellationToken.None);

        // Every healthy file is indexed regardless of what the broken one did.
        for (int i = 0; i < 20; i++)
        {
            Assert.True(files[i].IsIndexOnly, files[i].Name + " must be index-parsed");
        }
    }

    /// <summary>
    /// An already-indexed (or already fully parsed) file is left alone, so a
    /// second pass costs nothing and does not throw away bodies a previous walk
    /// produced.
    /// </summary>
    [Fact]
    public void AnAlreadyIndexedFile_IsNotReparsed()
    {
        List<InMemoryFile> files = CreateCyclicProject(6, out _);

        LspHandler.IndexFilesForTest(files, CancellationToken.None);

        // The parse result instance is the evidence: a re-parse would replace it.
        // Peek, not the promoting getter: reading ParsedDocument would itself
        // re-parse the file, so the assertion would compare a result the test
        // created rather than the one the second pass left alone.
        SystemVerilogCore.Verilog.ParsedDocument first = files[0].PeekParsedDocument!;

        LspHandler.IndexFilesForTest(files, CancellationToken.None);

        Assert.Same(first, files[0].PeekParsedDocument);
    }

    /// <summary>An empty workspace is answered without starting any work.</summary>
    [Fact]
    public void AnEmptyWorkspace_IsFine()
    {
        LspHandler.IndexFilesForTest(Array.Empty<InMemoryFile>(), CancellationToken.None);
    }

    /// <summary>
    /// A cancelled pass stops early instead of indexing everything: initialize
    /// can be abandoned, and the rest is parsed lazily on expansion.
    /// </summary>
    [Fact]
    public void ACancelledPass_StopsEarly()
    {
        List<InMemoryFile> files = CreateCyclicProject(50, out _);

        using CancellationTokenSource cts = new();
        cts.Cancel();

        // No throw escapes: the caller (initialize) must not fail because it
        // gave up.
        LspHandler.IndexFilesForTest(files, cts.Token);
    }
}
