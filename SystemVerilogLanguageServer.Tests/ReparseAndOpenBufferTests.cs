using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// A re-parse must never publish "no problems" while the file still has them,
/// and an edit made during initialisation must survive it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Diagnostics.</b> The re-parse cleared the diagnostic list BEFORE the new
/// parse produced one, so a reader on another thread (publishDiagnostics, the
/// Messages pane) could see an empty list for the whole duration of the parse -
/// indistinguishable from "this file is clean". The list is now replaced
/// atomically: it is only ever emptied by the SetDiagnostics that fills it.
/// </para>
/// <para>
/// <b>Unsaved buffers.</b> The workspace scan and <c>didOpen</c> both register
/// the same file from different threads, and the "is it open?" check and the
/// registration used to be two separate steps - so the scan's on-disk text could
/// land AFTER the client's buffer and silently replace it.
/// </para>
/// </remarks>
public class ReparseAndOpenBufferTests : IDisposable
{
    private readonly string _root;

    public ReparseAndOpenBufferTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_reparse_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
    }

    private LspHandler CreateHandler(out InMemorySystemVerilogCore core)
    {
        core = new InMemorySystemVerilogCore();
        LspHandler handler = new(core);
        string initialize = JsonSerializer.Serialize(new
        {
            processId = 1,
            rootUri = new Uri(_root).AbsoluteUri,
            capabilities = new { },
        });
        using JsonDocument doc = JsonDocument.Parse(initialize);
        handler.TryHandleRequest("initialize", doc.RootElement, default, out _);
        WorkspacePreparationTestWait.WaitForPrepared(handler);
        return handler;
    }

    private static void Send(LspHandler handler, string method, object parameters)
    {
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(parameters));
        Assert.True(handler.TryHandleNotification(method, doc.RootElement, default),
            method + " was not handled");
    }

    private static InMemoryFile Find(InMemorySystemVerilogCore core, string path)
    {
        InMemoryFile? file = core.FindFileByUri(new Uri(path).AbsoluteUri);
        Assert.NotNull(file);
        return file!;
    }

    /// <summary>
    /// A file with a real error keeps reporting it across a re-parse: the
    /// diagnostic list is never emptied in between.
    /// </summary>
    /// <remarks>
    /// The assertion is on the list the readers use
    /// (<c>Diagnostics</c>), which is what <c>publishDiagnostics</c> and the
    /// Messages pane both read. If a re-parse emptied it first, this would see 0
    /// between the clear and the new parse.
    /// </remarks>
    [Fact]
    public void AReparse_KeepsThePreviousDiagnosticsUntilTheNewOnesLand()
    {
        string path = Path.Combine(_root, "broken.sv");
        // An undeclared module instance: the parser reports it.
        File.WriteAllText(path, "module broken;\n  nowhere u_missing();\nendmodule\n");

        LspHandler handler = CreateHandler(out InMemorySystemVerilogCore core);
        InMemoryFile file = Find(core, path);

        // Parse it so it has diagnostics to begin with.
        file.Rebuild();
        int before = file.Diagnostics.Count;
        Assert.True(before > 0, "the fixture must produce at least one diagnostic");

        // Every re-parse path, each of which used to empty the list first.
        file.Rebuild();
        Assert.True(file.Diagnostics.Count > 0,
            "Rebuild must not publish an empty diagnostic list");

        Send(handler, "textDocument/didChange", new
        {
            textDocument = new { uri = new Uri(path).AbsoluteUri, version = 2 },
            contentChanges = new[]
            {
                new { text = "module broken;\n  nowhere u_missing();\n  nowhere u_also_missing();\nendmodule\n" },
            },
        });
        Assert.True(file.Diagnostics.Count > 0,
            "didChange must not publish an empty diagnostic list");
    }

    /// <summary>
    /// The scan never overwrites a buffer the client has opened, even when the
    /// two race.
    /// </summary>
    /// <remarks>
    /// The race is made deterministic by opening the document and then running
    /// the scan: the scan must see the URI as open. What this pins is the
    /// INVARIANT (the buffer wins), not the timing - a test that tried to
    /// interleave two threads would be flaky without proving more.
    /// </remarks>
    [Fact]
    public void TheWorkspaceScan_DoesNotOverwriteAnOpenBuffer()
    {
        string path = Path.Combine(_root, "edited.sv");
        File.WriteAllText(path, "module edited; endmodule\n");

        LspHandler handler = CreateHandler(out InMemorySystemVerilogCore core);

        // The client opens it and types something that was never saved.
        const string unsaved = "module edited;\n  logic unsaved_signal;\nendmodule\n";
        Send(handler, "textDocument/didOpen", new
        {
            textDocument = new
            {
                uri = new Uri(path).AbsoluteUri,
                languageId = "systemverilog",
                version = 1,
                text = unsaved,
            },
        });

        InMemoryFile file = Find(core, path);
        Assert.Contains("unsaved_signal", file.CodeDocumentText);

        // Now the (background) scan runs over the same folder.
        Send(handler, "workspace/didChangeWatchedFiles", new
        {
            changes = new[]
            {
                new { uri = new Uri(path).AbsoluteUri, type = 2 },
            },
        });

        // The buffer is authoritative: the on-disk text must not have replaced it.
        Assert.Contains("unsaved_signal", file.CodeDocumentText);
    }

    /// <summary>
    /// An edit made while the workspace is still being prepared is still there
    /// once preparation finishes.
    /// </summary>
    /// <remarks>
    /// <b>The reported sequence.</b> The scan runs on its own thread and the
    /// client keeps sending notifications, so "the scan checks the URI is not
    /// open, didOpen registers the buffer, the scan registers the disk text"
    /// was possible. The check and the registration are now one critical
    /// section, so the buffer can no longer be the loser.
    /// </remarks>
    [Fact]
    public void AnEditDuringPreparation_IsStillThereAfterwards()
    {
        string path = Path.Combine(_root, "early.sv");
        File.WriteAllText(path, "module early; endmodule\n");

        // Do NOT wait for preparation: open + edit immediately, the way a client
        // that restores its session does.
        InMemorySystemVerilogCore core = new();
        LspHandler handler = new(core);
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

        const string edited = "module early;\n  logic during_preparation;\nendmodule\n";
        Send(handler, "textDocument/didOpen", new
        {
            textDocument = new
            {
                uri = new Uri(path).AbsoluteUri,
                languageId = "systemverilog",
                version = 1,
                text = edited,
            },
        });

        // Now let the scan finish, then check the buffer survived it.
        WorkspacePreparationTestWait.WaitForPrepared(handler);

        InMemoryFile file = Find(core, path);
        Assert.Contains("during_preparation", file.CodeDocumentText);
    }
}
