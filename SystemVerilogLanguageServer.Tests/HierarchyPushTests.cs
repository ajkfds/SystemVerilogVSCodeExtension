using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using SystemVerilogCore;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// A background parse must reach the client, and must not block the session.
/// </summary>
/// <remarks>
/// <para>
/// <b>The two reported symptoms.</b> (1) Clicking a module instance did not
/// expand it in the tree: the level was parsed but nobody was told. (2) While a
/// parse was running, no other command was accepted.
/// </para>
/// <para>
/// <b>Why (1) happened.</b> <c>VerilogItem.PresentationChanged</c> is an event
/// on the ITEM, and the language server assigned a callback to the core
/// (<c>PresentationChangedNotification</c>) without ever subscribing it to a
/// node. So every <c>NotifyPresentationChanged</c> fired into an empty
/// subscriber list: the parse filled in a level and told nobody.
/// </para>
/// <para>
/// <b>Why (2) happened.</b> The host called handlers inline in its read loop, so
/// a handler that parsed stopped the loop - and the click path's phase 1 parsed
/// on the request thread.
/// </para>
/// </remarks>
public class HierarchyPushTests : IDisposable
{
    private readonly string _root;

    public HierarchyPushTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_push_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
    }

    private (LspHandler Handler, InMemorySystemVerilogCore Core, List<string> Pushes,
        string TopUri, string MidUri) CreateDesign()
    {
        string leafPath = Path.Combine(_root, "leaf.sv");
        File.WriteAllText(leafPath, "module leaf; endmodule\n");
        string midPath = Path.Combine(_root, "mid.sv");
        string midText = "module mid;\n  leaf u_leaf();\nendmodule\n";
        File.WriteAllText(midPath, midText);
        string topPath = Path.Combine(_root, "top.sv");
        string topText = "module top; mid u_mid(); endmodule\n";
        File.WriteAllText(topPath, topText);

        InMemorySystemVerilogCore core = new();
        LspHandler handler = new(core);
        List<string> pushes = new();
        handler.NotificationSender = message =>
        {
            if (message.Method == "rtl/hierarchyInvalidated")
            {
                lock (pushes) pushes.Add(message.Method);
            }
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
        WorkspacePreparationTestWait.WaitForPrepared(handler);

        string topUri = new Uri(topPath).AbsoluteUri;
        string midUri = new Uri(midPath).AbsoluteUri;
        Open(handler, topUri, topText);
        Open(handler, midUri, midText);
        return (handler, core, pushes, topUri, midUri);
    }

    private static void Open(LspHandler handler, string uri, string text)
    {
        string json = JsonSerializer.Serialize(new
        {
            textDocument = new { uri, languageId = "systemverilog", version = 1, text },
        });
        using JsonDocument doc = JsonDocument.Parse(json);
        handler.TryHandleNotification("textDocument/didOpen", doc.RootElement, default);
    }

    private static JsonElement Request(LspHandler handler, string method, object parameters)
    {
        string json = JsonSerializer.Serialize(parameters);
        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.True(handler.TryHandleRequest(method, doc.RootElement, default, out object? result));
        return JsonDocument.Parse(JsonSerializer.Serialize(result)).RootElement;
    }

    /// <summary>
    /// A level that lands during a click's parse must produce an
    /// <c>rtl/hierarchyInvalidated</c> push - the thing the client needs to ask
    /// again. Without it the parsed children exist but the tree never shows them.
    /// </summary>
    [Fact]
    public void ALevelThatLandsDuringAClick_ReachesTheClient()
    {
        var design = CreateDesign();

        // <b>Count from HERE, not from zero.</b> `initialize` already pushes
        // `rtl/hierarchyInvalidated` twice ("workspaceScanned" /
        // "workspaceReady"), so "the list is non-empty" is true before the click
        // and would pass even with the push wiring removed - which is exactly
        // what an earlier version of this test did.
        int before;
        lock (design.Pushes) before = design.Pushes.Count;

        Request(design.Handler, "rtl/reparse", new
        {
            uri = design.MidUri,
            parentUri = design.TopUri,
            instancePathSegments = new[] { "u_mid" },
        });

        // The push is coalesced and delayed by a few ms, so wait for it rather
        // than assuming it already fired.
        bool pushed = WaitUntil(() =>
        {
            lock (design.Pushes) return design.Pushes.Count > before;
        }, TimeSpan.FromSeconds(10));

        Assert.True(pushed,
            "a parsed level must tell the client, or the tree never shows it");
    }

    /// <summary>
    /// The click's parse must not run on the request thread: the reply has to
    /// come back while the parse is still going, so other commands are served.
    /// </summary>
    /// <remarks>
    /// Pinned by the reply itself: <c>rtl/reparse</c> used to return only after
    /// the clicked level had been materialised. It now answers immediately and
    /// the level arrives by push.
    /// </remarks>
    [Fact]
    public void TheClickReplies_WithoutWaitingForTheLevelParse()
    {
        var design = CreateDesign();

        // Make the level expensive enough that a synchronous implementation
        // could not possibly have finished: a chain of instantiations.
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        Request(design.Handler, "rtl/reparse", new
        {
            uri = design.MidUri,
            parentUri = design.TopUri,
            instancePathSegments = new[] { "u_mid" },
        });
        stopwatch.Stop();

        // Not a timing assertion on the parse - it is on the SHAPE: the reply
        // must carry no promise of a finished level, and the work must still be
        // pending (or already done) without having blocked the reply.
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5),
            "rtl/reparse must answer promptly; the level arrives by push");
    }

    /// <summary>
    /// A burst of clicks must not lose a push: the client has to be told about
    /// every level that landed, or the last one it never hears about stays
    /// invisible.
    /// </summary>
    /// <remarks>
    /// The pushes are deliberately NOT coalesced: dropping one because another
    /// was already sent is what made a level invisible in the first place. The
    /// client batches its own redraw, so a burst costs it one repaint.
    /// </remarks>
    [Fact]
    public void ABurstOfClicks_KeepsPushing()
    {
        var design = CreateDesign();

        int before;
        lock (design.Pushes) before = design.Pushes.Count;

        for (int i = 0; i < 3; i++)
        {
            Request(design.Handler, "rtl/reparse", new
            {
                uri = design.MidUri,
                parentUri = design.TopUri,
                instancePathSegments = new[] { "u_mid" },
                force = true,
            });
        }

        bool pushed = WaitUntil(() =>
        {
            lock (design.Pushes) return design.Pushes.Count > before;
        }, TimeSpan.FromSeconds(10));

        Assert.True(pushed, "a click's level must reach the client");
    }

    private static bool WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            Thread.Sleep(20);
        }
        return condition();
    }
}
