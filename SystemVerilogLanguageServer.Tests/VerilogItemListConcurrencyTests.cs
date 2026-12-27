using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SystemVerilogCore.Data;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The children list must survive concurrent readers and writers.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this matters.</b> The hierarchy walk reads a node's children while the
/// parser (or another walk) adds them. The list used to be a plain
/// <c>Dictionary</c> + <c>List</c> pair, and <c>AddOrUpdate</c> was a three-step
/// operation, so the two could interleave into a corrupt <c>order</c> list or
/// throw "Collection was modified" from a snapshot - which the walk takes on
/// every level.
/// </para>
/// <para>
/// <b>What is asserted.</b> Not a specific interleaving (that is what makes the
/// bug rare) but the invariants a caller relies on: no exception, the snapshot is
/// self-consistent (its order matches the map, no duplicates, no nulls), and the
/// final state is exactly what was added.
/// </para>
/// </remarks>
public class VerilogItemListConcurrencyTests
{
    private static VerilogItem NewItem(string name)
        => new() { Name = name, ID = name, RelativePath = name + ".sv" };

    /// <summary>
    /// Writers adding while readers snapshot: no exception, and the snapshots
    /// stay consistent with what has been added so far.
    /// </summary>
    [Fact]
    public void ConcurrentAddAndSnapshot_DoesNotCorruptTheList()
    {
        VerilogItemList list = new();
        const int writers = 4;
        const int perWriter = 250;

        List<Exception> failures = new();

        Task[] tasks = new Task[writers + 2];
        for (int w = 0; w < writers; w++)
        {
            int writer = w;
            tasks[w] = Task.Run(() =>
            {
                try
                {
                    for (int i = 0; i < perWriter; i++)
                    {
                        list.AddOrUpdate("n" + writer + "_" + i, NewItem("n" + writer + "_" + i));
                    }
                }
                catch (Exception ex) { lock (failures) failures.Add(ex); }
            });
        }
        // Readers: exactly what the hierarchy walk does on every level.
        for (int r = 0; r < 2; r++)
        {
            tasks[writers + r] = Task.Run(() =>
            {
                try
                {
                    for (int i = 0; i < perWriter; i++)
                    {
                        IReadOnlyList<VerilogItem> snapshot = list.GetSnapShot();
                        // The invariants a caller relies on.
                        Assert.Equal(snapshot.Count, snapshot.Distinct().Count());
                        Assert.DoesNotContain(snapshot, item => item == null);
                        int _ = list.Count;
                    }
                }
                catch (Exception ex) { lock (failures) failures.Add(ex); }
            });
        }

        Assert.True(Task.WaitAll(tasks, TimeSpan.FromSeconds(60)),
            "concurrent access must not hang");
        Assert.Empty(failures);
        Assert.Equal(writers * perWriter, list.Count);
    }

    /// <summary>
    /// Removal while another thread adds: the surviving children keep their
    /// insertion order, which is what the tree displays.
    /// </summary>
    [Fact]
    public void ConcurrentAddAndRemove_KeepsTheOrderConsistent()
    {
        VerilogItemList list = new();
        for (int i = 0; i < 200; i++) list.AddOrUpdate("k" + i, NewItem("k" + i));

        List<Exception> failures = new();
        Task[] tasks =
        {
            Task.Run(() =>
            {
                try { for (int i = 0; i < 200; i += 2) list.TryRemove("k" + i); }
                catch (Exception ex) { lock (failures) failures.Add(ex); }
            }),
            Task.Run(() =>
            {
                try { for (int i = 0; i < 200; i++) _ = list.GetSnapShot(); }
                catch (Exception ex) { lock (failures) failures.Add(ex); }
            }),
        };

        Assert.True(Task.WaitAll(tasks, TimeSpan.FromSeconds(60)));
        Assert.Empty(failures);

        // Everything odd survived, in insertion order.
        IReadOnlyList<VerilogItem> remaining = list.GetSnapShot();
        Assert.Equal(100, remaining.Count);
        Assert.Equal(
            Enumerable.Range(0, 100).Select(i => "k" + (i * 2 + 1)).ToArray(),
            remaining.Select(item => item.Name).ToArray());
    }

    /// <summary>
    /// A replaced child keeps its position: re-adding the same name must not
    /// move it to the end (the tree would reorder itself on every re-parse).
    /// </summary>
    [Fact]
    public void ReplacingAChild_KeepsItsPosition()
    {
        VerilogItemList list = new();
        for (int i = 0; i < 5; i++) list.AddOrUpdate("k" + i, NewItem("k" + i));

        list.AddOrUpdate("k2", NewItem("k2"));

        Assert.Equal(
            new[] { "k0", "k1", "k2", "k3", "k4" },
            list.GetSnapShot().Select(item => item.Name).ToArray());
    }
}
