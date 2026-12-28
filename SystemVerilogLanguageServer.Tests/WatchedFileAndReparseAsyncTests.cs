using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// A watched-file notification re-reads only the files it names, and a
/// re-parse does not block the message loop.
/// </summary>
/// <remarks>
/// <para>
/// <b>The reported symptom.</b> Saving a file made the server re-scan every
/// workspace root synchronously, on the message loop, so every other LSP request
/// waited for a full directory walk.
/// </para>
/// <para>
/// <b>Both halves are pinned here:</b> the notification must not touch a file it
/// does not name, and a large re-parse must let another request be answered while
/// it runs.
/// </para>
/// </remarks>
public class WatchedFileAndReparseAsyncTests : IDisposable
{
    private readonly string _root;

    public WatchedFileAndReparseAsyncTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_watched_" + Guid.NewGuid().ToString("N"));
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
        using (JsonDocument doc = JsonDocument.Parse(initialize))
        {
            handler.TryHandleRequest("initialize", doc.RootElement, default, out _);
        }
        WorkspacePreparationTestWait.WaitForPrepared(handler);
        return handler;
    }

    private string Write(string name, string text)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, text);
        return new Uri(path).AbsoluteUri;
    }

    private static void WatchedFiles(LspHandler handler, params string[] uris)
    {
        List<object> changes = new();
        foreach (string uri in uris) changes.Add(new { uri, type = 2 });

        string json = JsonSerializer.Serialize(new { changes });
        using JsonDocument doc = JsonDocument.Parse(json);
        handler.TryHandleNotification("workspace/didChangeWatchedFiles", doc.RootElement, default);
    }

    private static InMemoryFile FindFile(LspHandler handler, string uri)
    {
        InMemoryProject project = (InMemoryProject)typeof(LspHandler)
            .GetMethod("GetOrCreateProjectForUri",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(handler, new object[] { uri })!;
        return (InMemoryFile)project.FindFile(uri)!;
    }

    /// <summary>
    /// A notification about one file leaves every other file's PARSE RESULT
    /// untouched.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The observable is the other file's parse object, not its version.</b>
    /// The whole-workspace rescan re-read every file and rebuilt each entry, so a
    /// file the notification never mentioned lost its parse result and had to be
    /// parsed again - the walk the requirement forbids. Comparing the version
    /// alone is too weak: a rescan that found identical text kept the entry, so
    /// the test passed even with the rescan in place.
    /// </para>
    /// <para>
    /// The reported file must still be re-read, so the test also checks that -
    /// otherwise "do nothing at all" would pass.
    /// </para>
    /// </remarks>
    [Fact]
    public void AWatchedFileChange_DoesNotReparseOtherFiles()
    {
        string touchedUri = Write("touched.sv", "module touched; endmodule\n");
        string otherUri = Write("other.sv", "module other; endmodule\n");

        LspHandler handler = CreateHandler(out _);

        InMemoryFile other = FindFile(handler, otherUri);
        // Force a full parse so there is a result to preserve.
        _ = other.ParsedDocument;
        SystemVerilogCore.Verilog.ParsedDocument? otherParsed = other.ParsedDocument;
        Assert.NotNull(otherParsed);

        // Change ONLY the first file on disk.
        File.WriteAllText(Path.Combine(_root, "touched.sv"),
            "module touched;\n  logic changed;\nendmodule\n");
        WatchedFiles(handler, touchedUri);

        // The reported file was re-read ...
        Assert.Contains("changed", FindFile(handler, touchedUri).CodeDocumentText, StringComparison.Ordinal);

        // ... and the other file's parse result is the SAME object: it was never
        // rebuilt.
        Assert.Same(other, FindFile(handler, otherUri));
        Assert.Same(otherParsed, FindFile(handler, otherUri).ParsedDocument);
    }

    /// <summary>
    /// The watched-file handler does not scan the workspace.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why this is structural.</b> The difference is COST, not state: the
    /// rescan re-read every file but kept the entry when the text matched, so no
    /// observable value changed - which is exactly why the old behaviour survived
    /// so long. A test that asserts on state passes either way; the requirement
    /// is "do not walk the workspace", and that is a property of the code.
    /// </para>
    /// <para>
    /// The walk is still correct for an event that cannot be attributed to a file
    /// (a settings change), so the pin is that the UNCONDITIONAL call is gone:
    /// every path to it is behind the settings-change / no-uris branch.
    /// </para>
    /// </remarks>
    [Fact]
    public void TheWatchedFileHandler_DoesNotRescanTheWorkspaceUnconditionally()
    {
        string source = ReadHandlerSource("LspHandler.Unimplemented.cs");
        Assert.False(string.IsNullOrEmpty(source), "the handler source must be findable");

        int handler = source.IndexOf(
            "private void HandleDidChangeWatchedFiles", StringComparison.Ordinal);
        Assert.True(handler >= 0, "HandleDidChangeWatchedFiles must exist");

        string body = source.Substring(handler, Math.Min(6000, source.Length - handler));

        // The per-file path exists ...
        Assert.Contains("ApplyWatchedFileChange(", body, StringComparison.Ordinal);
        Assert.Contains("ReadChangedUris(", body, StringComparison.Ordinal);

        // ... and the walk is behind the "cannot be attributed" condition.
        Assert.Contains(
            "if (setupChanged || changedUris.Count == 0)", body, StringComparison.Ordinal);
    }

    /// <summary>
    /// A deleted file is dropped from the project, so a stale entry stops
    /// resolving.
    /// </summary>
    [Fact]
    public void ADeletedFile_IsRemovedFromTheProject()
    {
        string uri = Write("gone.sv", "module gone; endmodule\n");
        LspHandler handler = CreateHandler(out InMemorySystemVerilogCore core);

        Assert.NotNull(core.FindFileByUri(uri));

        File.Delete(Path.Combine(_root, "gone.sv"));
        WatchedFiles(handler, uri);

        Assert.Null(core.FindFileByUri(uri));
    }

    /// <summary>
    /// A re-parse of a large file does not block another request.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>What used to happen.</b> <c>rtl/reparse</c> ran
    /// <c>Rebuild</c> / <c>ForceRebuildAsInstance</c> on the request thread, so
    /// parsing one large module stopped the message loop for its whole duration -
    /// every other request waited.
    /// </para>
    /// <para>
    /// <b>How this measures it.</b> The re-parse is started and then a cheap
    /// request is timed. It must answer in a fraction of the parse, whatever the
    /// machine's speed: the assertion is a RATIO against the measured parse time,
    /// not a fixed millisecond budget.
    /// </para>
    /// </remarks>
    [Fact]
    public void AReparseOfALargeFile_DoesNotBlockOtherRequests()
    {
        // Big enough that the parse takes a measurable time.
        System.Text.StringBuilder text = new("module big;\n");
        for (int i = 0; i < 20000; i++) text.Append("  logic [7:0] w").Append(i).Append(";\n");
        text.Append("endmodule\n");
        string bigUri = Write("big.sv", text.ToString());

        LspHandler handler = CreateHandler(out _);
        handler.NotificationSender = _ => { };

        // Measure what the parse costs, so the assertion below is relative.
        System.Diagnostics.Stopwatch parse = System.Diagnostics.Stopwatch.StartNew();
        Request(handler, "rtl/reparse", new { uri = bigUri });
        handler.WaitForPendingReparses(TimeSpan.FromSeconds(120));
        parse.Stop();

        // Now start another one and time a cheap request made while it runs.
        Request(handler, "rtl/reparse", new { uri = bigUri });

        System.Diagnostics.Stopwatch cheap = System.Diagnostics.Stopwatch.StartNew();
        Request(handler, "rtl/theme", new { });
        cheap.Stop();

        handler.WaitForPendingReparses(TimeSpan.FromSeconds(120));

        // A cheap request must not wait for the parse. The bound is a fraction of
        // the measured parse time, so a slow machine does not fail this.
        long budget = Math.Max(50, parse.ElapsedMilliseconds / 4);
        Assert.True(cheap.ElapsedMilliseconds <= budget,
            "a cheap request took " + cheap.ElapsedMilliseconds + " ms while a "
            + parse.ElapsedMilliseconds + " ms parse was running (budget " + budget + " ms)");
    }

    /// <summary>
    /// Reads a server source file, found by walking up from the test assembly.
    /// </summary>
    private static string ReadHandlerSource(string fileName)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory != null)
        {
            string candidate = Path.Combine(
                directory.FullName, "SystemVerilogLanguageServer", "Server", fileName);
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
            directory = directory.Parent;
        }
        return string.Empty;
    }

    private static JsonElement Request(LspHandler handler, string method, object parameters)
    {
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(parameters));
        Assert.True(handler.TryHandleRequest(method, doc.RootElement, default, out object? result),
            method + " was not handled");
        return JsonDocument.Parse(JsonSerializer.Serialize(result)).RootElement.Clone();
    }
}
