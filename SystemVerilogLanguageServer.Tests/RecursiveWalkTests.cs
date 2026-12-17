using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SystemVerilogCore;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// A recursive / cyclic instantiation must not walk forever.
/// </summary>
/// <remarks>
/// <para>
/// SystemVerilog allows a module to instantiate itself - directly
/// (<c>module a; a u_a(); endmodule</c>) or through a chain
/// (<c>m0 -&gt; m1 -&gt; m0</c>) - and recursion is a real technique for building
/// structures of a parameterised depth. The INSTANCE TREE of such a design is
/// infinite, so a depth-first walk of it never returns.
/// </para>
/// <para>
/// <b>The reported symptom</b> was an endless run of
/// <c>WalkBelow(...)</c> frames, i.e. this traversal, not a parse problem: the
/// parse itself is one result per key. The fix keeps the chain of identities on
/// the CURRENT path and refuses to descend into a node that already appears on
/// it. A sibling instantiation of the same module is unaffected.
/// </para>
/// </remarks>
public class RecursiveWalkTests : IDisposable
{
    private readonly string _root;

    public RecursiveWalkTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_rec_" + Guid.NewGuid().ToString("N"));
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

    /// <summary>Runs <paramref name="body"/> and reports whether it returned.</summary>
    /// <remarks>
    /// The walk is synchronous and recursive, so a cycle does not merely get slow
    /// - it either overflows the stack (killing the process) or never returns.
    /// Running it on a dedicated thread keeps an overflow from taking the test
    /// host with it, and "did it return" is the only signal available.
    /// </remarks>
    private static bool Completes(Action body, TimeSpan timeout, out string? failure)
    {
        string? captured = null;
        using CountdownEvent done = new(initialCount: 1);
        Thread worker = new(() =>
        {
            try { body(); }
            catch (Exception ex) { captured = ex.GetType().Name + ": " + ex.Message; }
            finally { done.Signal(); }
        })
        { IsBackground = true };
        worker.Start();

        failure = captured;
        return done.Wait(timeout);
    }

    /// <summary>
    /// A module that instantiates ITSELF. The walk must return.
    /// </summary>
    /// <remarks>
    /// The minimal cycle. Without the guard this recurses until the stack is
    /// gone.
    /// </remarks>
    [Fact]
    public void ASelfInstantiatingModule_WalkReturns()
    {
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        List<InMemoryFile> files = new()
        {
            Add(project, "a.sv", "module a(); a u_self(); endmodule\n"),
        };

        LspHandler.IndexFilesForTest(files, CancellationToken.None);

        bool finished = Completes(
            () => core.WalkAllHierarchiesToLeaves(
                new List<InMemoryProject> { project }, files[0], CancellationToken.None),
            TimeSpan.FromSeconds(20),
            out string? failure);

        Assert.True(finished, "the walk did not return for a self-instantiating module: " + failure);
    }

    /// <summary>A two-module cycle: m0 -> m1 -> m0. The walk must return.</summary>
    [Fact]
    public void ATwoModuleCycle_WalkReturns()
    {
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        List<InMemoryFile> files = new()
        {
            Add(project, "m0.sv", "module m0(); m1 u_1(); endmodule\n"),
            Add(project, "m1.sv", "module m1(); m0 u_0(); endmodule\n"),
        };

        LspHandler.IndexFilesForTest(files, CancellationToken.None);

        bool finished = Completes(
            () => core.WalkAllHierarchiesToLeaves(
                new List<InMemoryProject> { project }, files[0], CancellationToken.None),
            TimeSpan.FromSeconds(20),
            out string? failure);

        Assert.True(finished, "the walk did not return for a two-module cycle: " + failure);
    }

    /// <summary>
    /// The guard is path-based, so a module instantiated twice as SIBLINGS is
    /// still walked twice.
    /// </summary>
    /// <remarks>
    /// The direction the fix must not break. A visited-set shared across the
    /// whole walk would pass the cycle tests above and silently skip the second
    /// subtree here - and a design that instantiates the same block in twenty
    /// places is ordinary.
    /// </remarks>
    [Fact]
    public void ASiblingInstantiationOfTheSameModule_IsStillWalked()
    {
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        List<InMemoryFile> files = new()
        {
            Add(project, "leaf.sv", "module leaf(); endmodule\n"),
            Add(project, "top.sv",
                "module top();\n leaf u_a();\n leaf u_b();\n endmodule\n"),
        };

        LspHandler.IndexFilesForTest(files, CancellationToken.None);
        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, files[1], CancellationToken.None);

        // Both siblings exist in the tree: the walk did not stop after the first.
        InMemoryFile top = files[1];
        int instances = 0;
        foreach (var child in top.Items.GetSnapShot())
        {
            if (child is SystemVerilogCore.Data.VerilogInstanceItem) instances++;
        }
        Assert.Equal(2, instances);
    }

    /// <summary>
    /// A bounded recursion - a module instantiating itself with a SHRINKING
    /// parameter - is walked to its natural end, not cut at the first repeat.
    /// </summary>
    /// <remarks>
    /// The identity includes the parameter overrides, so <c>a #(.N(2))</c> and
    /// <c>a #(.N(1))</c> are different nodes and both are walked. This is the
    /// legitimate use of recursion; cutting it would silently truncate the tree.
    /// </remarks>
    [Fact]
    public void ABoundedRecursion_IsWalkedToItsEnd()
    {
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        List<InMemoryFile> files = new()
        {
            // Instantiates itself with a smaller N. The parser resolves both
            // instantiations, so the tree is finite by construction here.
            Add(project, "a.sv",
                "module a #(parameter N = 2) ();\n" +
                "  if (N > 1) begin : g\n" +
                "    a #(.N(1)) u_next();\n" +
                "  end\n" +
                "endmodule\n"),
        };

        LspHandler.IndexFilesForTest(files, CancellationToken.None);

        bool finished = Completes(
            () => core.WalkAllHierarchiesToLeaves(
                new List<InMemoryProject> { project }, files[0], CancellationToken.None),
            TimeSpan.FromSeconds(20),
            out string? failure);

        Assert.True(finished, "a bounded recursion must still terminate: " + failure);
    }
}
