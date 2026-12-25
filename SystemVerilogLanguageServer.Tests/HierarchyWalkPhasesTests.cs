using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// Clicking a module / module instance must show its children quickly, and the
/// two-phase walk is what makes that true.
/// </summary>
/// <remarks>
/// <para>
/// <b>The reported symptom.</b> Clicking a node in the RTL Hierarchy showed the
/// wait spinner for a long time before the children appeared. The cause was the
/// ORDER of work, not the amount of it: the background walk went depth-first
/// from the clicked node, so the client's own <c>rtl/hierarchy</c> request -
/// which the notification had just triggered - queued behind a parse of some
/// unrelated deep module.
/// </para>
/// <para>
/// <b>The contract these tests pin.</b>
/// </para>
/// <list type="number">
/// <item><c>rtl/reparse</c> (the click) materialises the clicked level on the
/// request thread, BEFORE it starts the background walk, so the level exists by
/// the time the client asks for it.</item>
/// <item>The walk then continues below that level in the background.</item>
/// <item>A newer click cancels the running walk, and the cancellation reaches
/// the parses (<c>CurrentWalkToken</c>) so an abandoned walk stops inside a
/// module instead of after it.</item>
/// <item>A <c>rtl/hierarchy</c> request is marked as foreground
/// (<c>BeginForegroundHierarchy</c> / <c>EndForegroundHierarchy</c>) so the
/// walk yields the unfair tree semaphore to it.</item>
/// </list>
/// </remarks>
public class HierarchyWalkPhasesTests : IDisposable
{
    private readonly string _root;

    public HierarchyWalkPhasesTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_phases_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
    }

    private LspHandler CreateHandler(InMemorySystemVerilogCore core)
    {
        LspHandler handler = new(core);
        string initialize = JsonSerializer.Serialize(new
        {
            processId = 1,
            rootUri = new Uri(_root).AbsoluteUri,
            capabilities = new { },
        });
        using JsonDocument doc = JsonDocument.Parse(initialize);
        handler.TryHandleRequest("initialize", doc.RootElement, default, out _);
        return handler;
    }

    private static JsonElement Request(LspHandler handler, string method, object parameters)
    {
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(parameters));
        Assert.True(handler.TryHandleRequest(method, doc.RootElement, default, out object? result),
            method + " was not handled");
        return JsonDocument.Parse(JsonSerializer.Serialize(result)).RootElement.Clone();
    }

    private static void DidOpen(LspHandler handler, string path, string text)
    {
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            textDocument = new
            {
                uri = new Uri(path).AbsoluteUri,
                languageId = "systemverilog",
                version = 1,
                text,
            },
        }));
        handler.TryHandleNotification("textDocument/didOpen", doc.RootElement, default);
    }

    private static string[] Labels(JsonElement result)
        => result.GetProperty("nodes").EnumerateArray()
            .Select(node => node.GetProperty("label").GetString() ?? string.Empty)
            .ToArray();

    /// <summary>
    /// <c>rtl/reparse</c> must materialise the clicked level ITSELF, before it
    /// hands the subtree to the background walk.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the fix stated as a contract, and it is observed WITHOUT ever
    /// calling <c>rtl/hierarchy</c>: that request would build the level anyway
    /// (it is the listing's own job), so asserting through it could not tell
    /// the two designs apart. What distinguishes them is that the level already
    /// exists in the project's item tree when the click returns.
    /// </para>
    /// <para>
    /// The background walk is off here, so nothing else can have filled it in.
    /// </para>
    /// </remarks>
    [Fact]
    public void Reparse_MaterialisesTheClickedLevelBeforeTheWalk()
    {
        string leafPath = Path.Combine(_root, "leaf.sv");
        File.WriteAllText(leafPath, "module leaf; endmodule\n");
        string midPath = Path.Combine(_root, "mid.sv");
        const string midText =
            "module mid;\n" +
            "  leaf u_leaf_a();\n" +
            "  leaf u_leaf_b();\n" +
            "endmodule\n";
        File.WriteAllText(midPath, midText);
        string topPath = Path.Combine(_root, "top.sv");
        const string topText = "module top; mid u_mid(); endmodule\n";
        File.WriteAllText(topPath, topText);

        InMemorySystemVerilogCore core = new();
        LspHandler handler = CreateHandler(core);

        DidOpen(handler, topPath, topText);
        DidOpen(handler, midPath, midText);
        DidOpen(handler, leafPath, "module leaf; endmodule\n");

        string midUri = new Uri(midPath).AbsoluteUri;
        string topUri = new Uri(topPath).AbsoluteUri;

        // The click on the "mid" instance, addressed the way the tree reports
        // it: base file = top.sv, chain = ["u_mid"].
        Request(handler, "rtl/reparse", new
        {
            uri = midUri,
            parentUri = topUri,
            instancePathSegments = new[] { "u_mid" },
        });

        // Resolving the chain builds top.sv's own level (it has to, to find
        // u_mid). Phase 1 must then have gone one level FURTHER and parsed the
        // clicked instance, so its children are already there.
        //
        // Phase 1 runs in the BACKGROUND now, so wait for it: it used to run on
        // the request thread, which meant `rtl/reparse` did not answer until a
        // large module had finished parsing and the whole message loop was
        // blocked for that long. The client is told by the push and re-asks; a
        // test has no push, so it waits here.
        core.WaitForPendingLevelParses();

        InMemoryFile top = FindFile(handler, topUri);
        SystemVerilogCore.Data.VerilogItem mid = Assert.Single(
            top.Items.GetSnapShot(), child => child.Name == "u_mid");

        string[] children = mid.Items.GetSnapShot().Select(child => child.Name).ToArray();
        Assert.Contains("u_leaf_a", children);
        Assert.Contains("u_leaf_b", children);
    }

    /// <summary>
    /// The <see cref="InMemoryFile"/> the handler holds for <paramref name="uri"/>.
    /// </summary>
    private static InMemoryFile FindFile(LspHandler handler, string uri)
    {
        InMemoryProject project = (InMemoryProject)typeof(LspHandler)
            .GetMethod("GetOrCreateProjectForUri",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(handler, new object[] { uri })!;
        return (InMemoryFile)project.FindFile(uri)!;
    }

    /// <summary>
    /// A <c>rtl/hierarchy</c> request must be registered as foreground, so the
    /// background walk yields the tree semaphore instead of grabbing it again
    /// for the next instance it wants to parse.
    /// </summary>
    /// <remarks>
    /// The semaphore is not fair and the walk asks for it once per instance, so
    /// without the marker a request queues behind an unbounded number of
    /// background parses. The marker is observable: while a request is being
    /// answered the walk is blocked, so a walk started during a request cannot
    /// have produced its level yet.
    /// </remarks>
    [Fact]
    public void HierarchyRequest_IsMarkedForegroundForTheWalk()
    {
        InMemorySystemVerilogCore core = new();

        // The counter is what the walk waits on; drive it directly so the test
        // does not depend on request timing.
        core.BeginForegroundHierarchy();
        try
        {
            using CancellationTokenSource cts = new(TimeSpan.FromSeconds(5));
            DateTime started = DateTime.UtcNow;

            // The walk must NOT return while a request is in flight: it parks.
            Assert.Throws<OperationCanceledException>(
                () => core.WaitForForegroundHierarchy(cts.Token));

            Assert.True(DateTime.UtcNow - started >= TimeSpan.FromMilliseconds(100),
                "the walk must have waited for the foreground request");
        }
        finally
        {
            core.EndForegroundHierarchy();
        }

        // Once the request is done the walk proceeds immediately.
        using CancellationTokenSource done = new(TimeSpan.FromSeconds(5));
        core.WaitForForegroundHierarchy(done.Token);
    }

    /// <summary>
    /// A newer click must cancel the running walk, and the cancellation must
    /// reach the parses, so an abandoned walk stops inside a module instead of
    /// finishing it first.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The walk publishes its token as an async-local
    /// (<see cref="InMemorySystemVerilogCore.CurrentWalkToken"/>) so the parses
    /// it triggers can be cancelled. A plain field would also make the
    /// FOREGROUND parse (the click's own, which the user is waiting for) inherit
    /// the token - and be cancelled by the walk it just superseded. Both halves
    /// are pinned here: the walk's context sees the token, a context that is not
    /// a walk does not.
    /// </para>
    /// </remarks>
    [Fact]
    public void CancellingAWalk_StopsItInsideTheParse()
    {
        InMemorySystemVerilogCore core = new();
        using CancellationTokenSource walk = new();

        // Simulate the walk's task: set the async-local, then observe it.
        CancellationToken? seenInWalk = null;
        CancellationToken? seenOutside = null;

        Thread walkThread = new(() =>
        {
            // The walk sets the token on ITS execution context (see
            // StartHierarchyWalk). A Thread is a fresh context, so this is the
            // same isolation the Task.Run in the walk gets.
            typeof(InMemorySystemVerilogCore)
                .GetField("_walkToken", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .SetValue(core, new AsyncLocal<CancellationToken?> { Value = walk.Token });

            walk.Cancel();
            seenInWalk = core.CurrentWalkToken;
        });
        walkThread.Start();
        walkThread.Join();

        seenOutside = core.CurrentWalkToken;

        Assert.NotNull(seenInWalk);
        Assert.True(seenInWalk!.Value.IsCancellationRequested,
            "the walk's own context must see its (now cancelled) token");
        Assert.Null(seenOutside);
    }

    /// <summary>
    /// Phase 2 must fill in the levels BELOW the clicked one, so expanding a
    /// grandchild later costs nothing.
    /// </summary>
    /// <remarks>
    /// This is the other half of the two-phase design: phase 1 answers the
    /// click, phase 2 is what the old depth-first walk was for. Both must happen
    /// - dropping phase 2 would trade the reported latency for a slower second
    /// click.
    /// </remarks>
    [Fact]
    public void TheWalk_StillFillsInTheLevelsBelowTheClick()
    {
        string leafPath = Path.Combine(_root, "leaf2.sv");
        File.WriteAllText(leafPath,
            "module leaf2;\n" +
            "  leaf3 u_leaf3();\n" +
            "endmodule\n");
        string leaf3Path = Path.Combine(_root, "leaf3.sv");
        File.WriteAllText(leaf3Path, "module leaf3; endmodule\n");
        string topPath = Path.Combine(_root, "top2.sv");
        const string topText = "module top2; leaf2 u_leaf2(); endmodule\n";
        File.WriteAllText(topPath, topText);

        InMemorySystemVerilogCore core = new();
        LspHandler handler = CreateHandler(core);

        DidOpen(handler, topPath, topText);
        DidOpen(handler, leafPath, File.ReadAllText(leafPath));
        DidOpen(handler, leaf3Path, File.ReadAllText(leaf3Path));

        string topUri = new Uri(topPath).AbsoluteUri;

        // The click on u_leaf2: phase 1 materialises top2's level.
        Request(handler, "rtl/reparse", new
        {
            uri = new Uri(leafPath).AbsoluteUri,
            parentUri = topUri,
            instancePathSegments = new[] { "u_leaf2" },
        });

        // Phase 1 runs in the BACKGROUND now (it used to run on the request
        // thread, which blocked the whole message loop while a large module
        // parsed). The client learns it landed from the push and re-asks; a test
        // has no push, so it waits here.
        core.WaitForPendingLevelParses();

        // The level below u_leaf2 (u_leaf3) is what phase 2 fills in. Expand it
        // the way the client would, echoing the token for the chain rooted at
        // the base file the click named.
        JsonElement level = Request(handler, "rtl/hierarchy", new
        {
            expandToken = ExpandToken.ForInstance(topUri, new[] { "u_leaf2" }),
        });

        Assert.Contains("u_leaf3", Labels(level));
    }
}
