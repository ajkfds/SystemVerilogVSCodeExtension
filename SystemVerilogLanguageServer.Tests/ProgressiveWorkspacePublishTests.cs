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
/// The RTL Hierarchy must fill in WHILE the workspace is being read and indexed,
/// not appear all at once at the end.
/// </summary>
/// <remarks>
/// <para>
/// <b>The reported symptom.</b> After startup the tree stayed empty for a long
/// time. The scan registered every file and only then pushed
/// <c>rtl/hierarchyInvalidated</c>, so on a large checkout the view showed
/// nothing until the whole workspace had been read - and the index pass that
/// followed was invisible for the same reason.
/// </para>
/// <para>
/// <b>What is pinned here.</b> The scan and the index pass each publish while
/// they are still running, so the client has something to ask about early. The
/// pushes are BATCHED: one per file would flood the client with re-requests
/// during the scan.
/// </para>
/// </remarks>
public class ProgressiveWorkspacePublishTests : IDisposable
{
    private readonly string _root;

    public ProgressiveWorkspacePublishTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_progressive_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
    }

    /// <summary>
    /// A workspace big enough that the batch boundary is crossed more than once.
    /// </summary>
    private void WriteManyFiles(int count)
    {
        for (int i = 0; i < count; i++)
        {
            string directory = Path.Combine(_root, "d" + (i % 5));
            Directory.CreateDirectory(directory);
            File.WriteAllText(
                Path.Combine(directory, "m" + i + ".sv"),
                "module m" + i + "; endmodule\n");
        }
    }

    private LspHandler CreateHandler(List<string> pushed)
    {
        InMemorySystemVerilogCore core = new();
        LspHandler handler = new(core);
        handler.NotificationSender = message => pushed.Add(message.Method ?? string.Empty);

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

    /// <summary>
    /// The scan and the index pass push <c>rtl/hierarchyInvalidated</c> MORE THAN
    /// ONCE while a large workspace is being prepared.
    /// </summary>
    /// <remarks>
    /// A single push means the client learned about the workspace only after all
    /// of it had been read - which is the delay this fixes. The count is the
    /// observable: with batching, a 200-file workspace produces several.
    /// </remarks>
    [Fact]
    public void ALargeWorkspace_PublishesMoreThanOnceWhilePreparing()
    {
        WriteManyFiles(200);
        List<string> pushed = new();
        LspHandler handler = CreateHandler(pushed);

        WorkspacePreparationTestWait.WaitForPrepared(handler);

        int hierarchyPushes = pushed.Count(m => m == "rtl/hierarchyInvalidated");
        Assert.True(hierarchyPushes > 2,
            "the tree must be told about the workspace while it is being read, not only at the end"
            + " (got " + hierarchyPushes + " push(es))");
    }

    /// <summary>
    /// The tree answers WHILE preparation is still running, and its answer grows.
    /// </summary>
    /// <remarks>
    /// The property that matters to the user: an early <c>rtl/hierarchy</c> call
    /// does not have to wait for the whole workspace, and a later one sees more.
    /// </remarks>
    [Fact]
    public void TheTreeCanBeListed_WhilePreparationIsStillRunning()
    {
        WriteManyFiles(200);
        List<string> pushed = new();
        LspHandler handler = CreateHandler(pushed);

        // No wait: ask immediately, which is what the client does when the first
        // push arrives.
        int early = ListTopLevel(handler);

        WorkspacePreparationTestWait.WaitForPrepared(handler);
        int late = ListTopLevel(handler);

        Assert.True(early > 0, "the tree must show the folders / files registered so far");
        Assert.True(late >= early, "the tree must not shrink as preparation finishes");
    }

    private static int ListTopLevel(LspHandler handler)
    {
        using JsonDocument doc = JsonDocument.Parse("{}");
        Assert.True(handler.TryHandleRequest("rtl/hierarchy", doc.RootElement, default, out object? result));
        string json = JsonSerializer.Serialize(result);
        using JsonDocument parsed = JsonDocument.Parse(json);
        return parsed.RootElement.GetProperty("nodes").GetArrayLength();
    }
}
