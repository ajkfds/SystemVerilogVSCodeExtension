using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using SystemVerilogCore;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// Background hierarchy walks are keyed, so only the walks a new one actually
/// makes stale are cancelled.
/// </summary>
/// <remarks>
/// <para>
/// <b>What went wrong.</b> There was one global cancellation source, so starting
/// ANY walk cancelled the previous one. Two unrelated subtrees then killed each
/// other: measured, a walk of <c>a0 -&gt; ... -&gt; a149</c> stopped part-way when
/// a walk of <c>b0 -&gt; ... -&gt; b149</c> started, and the deep half of the first
/// tree stayed unparsed.
/// </para>
/// <para>
/// <b>Both directions are pinned.</b> Cancelling on a shared key is not a
/// regression to remove - it is what makes clicking along one deep tree cheap
/// (each click abandons the walk it superseded). So the tests cover the
/// unrelated case AND the shared-key case.
/// </para>
/// </remarks>
public class HierarchyWalkKeyTests : IDisposable
{
    private readonly string _root;
    private const int ChainLength = 150;

    public HierarchyWalkKeyTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_key_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
    }

    /// <summary>
    /// Two INDEPENDENT chains: a0 -&gt; ... -&gt; aN and b0 -&gt; ... -&gt; bN.
    /// </summary>
    /// <remarks>
    /// Independent on purpose: if the two shared a file, a cancellation of one
    /// would be indistinguishable from the other finishing it.
    /// </remarks>
    private (InMemorySystemVerilogCore Core, InMemoryFile ARoot, InMemoryFile ALast,
        InMemoryFile BRoot, InMemoryFile BLast) CreateTwoChains()
    {
        InMemorySystemVerilogCore core = new();
        InMemoryProject project = (InMemoryProject)core.GetOrCreateProjectPublic("probe");
        project.SetPluginRootPath(_root);

        for (int i = 0; i < ChainLength; i++)
        {
            foreach (string prefix in new[] { "a", "b" })
            {
                string text = i == ChainLength - 1
                    ? $"module {prefix}{i}(); endmodule\n"
                    : $"module {prefix}{i}(); {prefix}{i + 1} u(); endmodule\n";
                string path = Path.Combine(_root, prefix + i + ".sv");
                File.WriteAllText(path, text);
                project.AddOrUpdateFile(new Uri(path).AbsoluteUri, path, text, true);
            }
        }

        List<InMemoryFile> files = new(project.FilesInternal);
        LspHandler.IndexFilesForTest(files, CancellationToken.None);

        InMemoryFile Find(string name) =>
            (InMemoryFile)project.FindFile(
                new Uri(Path.Combine(_root, name)).AbsoluteUri)!;

        core.BackgroundHierarchyWalkEnabled = true;
        return (core, Find("a0.sv"), Find($"a{ChainLength - 1}.sv"),
            Find("b0.sv"), Find($"b{ChainLength - 1}.sv"));
    }

    /// <summary>
    /// A CLICK (no cancel key) supersedes the walk it replaced, even when the
    /// new node lives in a different file.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A click means "look at this node now".</b> The walk started for the
    /// node clicked before is work nobody is waiting for any more, and letting
    /// it run makes the two compete for the parse semaphore - which is what made
    /// clicking along a tree feel like it never finishes. So the default (no
    /// key) cancels everything still running.
    /// </para>
    /// <para>
    /// This replaces an earlier rule that keyed the default on the root URI, so
    /// a click in ANOTHER file left the previous walk running. That was the
    /// wrong unit: the user has one selection, not one per file.
    /// </para>
    /// </remarks>
    [Fact]
    public void AClick_CancelsTheWalkItReplaced_EvenInAnotherFile()
    {
        var chains = CreateTwoChains();

        chains.Core.StartHierarchyWalk(
            new InMemorySystemVerilogCore.HierarchyWalkRoot { Uri = chains.ARoot.Id });

        // Let A get going, then click into the unrelated subtree.
        Thread.Sleep(3);
        chains.Core.StartHierarchyWalk(
            new InMemorySystemVerilogCore.HierarchyWalkRoot { Uri = chains.BRoot.Id });

        // The newer click finishes; the one it replaced stopped.
        bool bDone = WaitUntil(() => !chains.BLast.IsIndexOnly, TimeSpan.FromSeconds(30));
        Assert.True(bDone, "the newest click's walk must finish");
        Assert.True(chains.ALast.IsIndexOnly,
            "the walk the click replaced must be cancelled, not left to finish");
    }

    /// <summary>
    /// Walks started under DIFFERENT keys do not cancel each other: that is what
    /// a caller that genuinely wants several walks running says.
    /// </summary>
    /// <remarks>
    /// The reported failure this pins: with one global cancellation source and
    /// no way out, a walk of <c>a0 -&gt; ... -&gt; a149</c> was killed part-way
    /// when an unrelated <c>b0 -&gt; ... -&gt; b149</c> started, and the deep
    /// half of the first tree never parsed. Measured before the key existed:
    /// <c>A finished = False</c>; with distinct keys: <c>True</c>.
    /// </remarks>
    [Fact]
    public void WalksOnDifferentKeys_DoNotCancelEachOther()
    {
        var chains = CreateTwoChains();

        chains.Core.StartHierarchyWalk(
            new InMemorySystemVerilogCore.HierarchyWalkRoot { Uri = chains.ARoot.Id },
            cancelKey: "a");

        Thread.Sleep(3);
        chains.Core.StartHierarchyWalk(
            new InMemorySystemVerilogCore.HierarchyWalkRoot { Uri = chains.BRoot.Id },
            cancelKey: "b");

        // Both walks run to completion.
        bool aDone = WaitUntil(() => !chains.ALast.IsIndexOnly, TimeSpan.FromSeconds(30));
        bool bDone = WaitUntil(() => !chains.BLast.IsIndexOnly, TimeSpan.FromSeconds(30));

        Assert.True(aDone, "a walk under another key must not be cancelled");
        Assert.True(bDone, "the second walk did not finish");
    }

    /// <summary>
    /// Walks sharing a key still supersede each other: that is what makes
    /// clicking along one deep tree cheap.
    /// </summary>
    /// <remarks>
    /// The opposite direction of the test above. If the key were ignored (one
    /// walk at a time) the first assertion would still hold, so this one pins
    /// that the cancellation on a shared key was not dropped.
    /// </remarks>
    [Fact]
    public void WalksOnTheSameKey_SupersedeEachOther()
    {
        var chains = CreateTwoChains();

        chains.Core.StartHierarchyWalk(
            new InMemorySystemVerilogCore.HierarchyWalkRoot { Uri = chains.ARoot.Id },
            cancelKey: "shared");

        Thread.Sleep(3);
        chains.Core.StartHierarchyWalk(
            new InMemorySystemVerilogCore.HierarchyWalkRoot { Uri = chains.BRoot.Id },
            cancelKey: "shared");

        bool bDone = WaitUntil(() => !chains.BLast.IsIndexOnly, TimeSpan.FromSeconds(30));
        Assert.True(bDone, "the newer walk on the shared key must finish");

        // The superseded walk stopped: its deep half is still index-only.
        Assert.True(chains.ALast.IsIndexOnly,
            "the superseded walk must have been cancelled, not left to finish");
    }

    /// <summary>
    /// Only one walk is registered per key, so the bookkeeping cannot grow.
    /// </summary>
    [Fact]
    public void RepeatedWalksOnOneKey_LeaveOneRegistration()
    {
        var chains = CreateTwoChains();

        for (int i = 0; i < 5; i++)
        {
            chains.Core.StartHierarchyWalk(
                new InMemorySystemVerilogCore.HierarchyWalkRoot { Uri = chains.ARoot.Id },
                cancelKey: "shared");
        }

        Assert.Equal(1, chains.Core.RunningHierarchyWalkCount);
    }

    /// <summary>
    /// An edit cancels EVERY walk, whatever key it was started under: the edit
    /// invalidates all of them.
    /// </summary>
    /// <remarks>
    /// <c>CancelHierarchyWalk</c> is the "the text changed" path, so it must not
    /// be keyed - a walk started for another file is just as stale, because the
    /// edit may have changed a module it is about to resolve.
    /// </remarks>
    [Fact]
    public void AnEditCancelsEveryWalk()
    {
        var chains = CreateTwoChains();

        chains.Core.StartHierarchyWalk(
            new InMemorySystemVerilogCore.HierarchyWalkRoot { Uri = chains.ARoot.Id },
            cancelKey: "a");
        chains.Core.StartHierarchyWalk(
            new InMemorySystemVerilogCore.HierarchyWalkRoot { Uri = chains.BRoot.Id },
            cancelKey: "b");

        chains.Core.CancelHierarchyWalk();

        Assert.Equal(0, chains.Core.RunningHierarchyWalkCount);
    }

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            Thread.Sleep(25);
        }
        return condition();
    }
}
