using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using SystemVerilogCore;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The parse log's line: <b>time, key, elapsed</b> - and nothing else.
/// </summary>
/// <remarks>
/// <para>
/// <b>The reported problem.</b> The log named the FILE, so a file declaring
/// several modules produced several identical-looking lines: "which module was
/// this?" could not be answered from the log. The error / warning counts were
/// also there, and they are already in the Messages pane - they made the timing,
/// which nothing else shows, the hardest part of the line to read.
/// </para>
/// <para>
/// <b>The key.</b> <see cref="SystemVerilogCore.Verilog.ParsedDocument.KeyGenerator"/>
/// is the identity the parse cache itself uses:
/// <c>project/path[:module[:PARAM=value,...]]</c>. A plain file parse has no
/// module part; an instance parse has one, so the two are distinguishable and
/// two instances of the same module with different overrides are too.
/// </para>
/// <para>
/// <b>Why the menu-catalog collection.</b> <see cref="Global"/> is one static
/// sink for the process, and other tests call <c>Global.Reset()</c>. Run in
/// parallel with them, this class' lines were cleared between the write and the
/// read - the tests passed alone and failed in the full suite. Same reason, and
/// same collection, as <c>GlobalLogTests</c>.
/// </para>
/// <para>
/// <b>The three paths that must log.</b> An edit (<c>Rebuild</c>), a node click
/// (an instance parse), and the Simulation Setup walk (which is the same
/// instance parse, driven in bulk). The last two both go through
/// <c>ParseEngine.ParseInstanceAsync</c>, so they are covered by one call site -
/// which these tests verify rather than assume.
/// </para>
/// </remarks>
[Collection(MenuCatalogCollection.Name)]
public class ParseLogLineTests : IDisposable
{
    private readonly string _root;

    public ParseLogLineTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_log_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        Global.Reset();
        // The sink is off by default (a headless host pays nothing). Every test
        // here is about what gets WRITTEN, so it has to be on.
        Global.Enabled = true;
    }

    public void Dispose()
    {
        Global.Reset();
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
    }

    // ------------------------------------------------------------------
    // helpers
    // ------------------------------------------------------------------

    private static JsonElement Request(LspHandler handler, string method, object parameters)
    {
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(parameters));
        Assert.True(handler.TryHandleRequest(method, doc.RootElement, default, out object? result),
            method + " was not handled");
        return JsonDocument.Parse(JsonSerializer.Serialize(result)).RootElement.Clone();
    }

    private static void Notify(LspHandler handler, string method, object parameters)
    {
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(parameters));
        handler.TryHandleNotification(method, doc.RootElement, default);
    }

    private LspHandler CreateHandler()
    {
        InMemorySystemVerilogCore core = new();
        LspHandler handler = new(core);
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            processId = 1,
            rootUri = new Uri(_root).AbsoluteUri,
            capabilities = new { },
        }));
        handler.TryHandleRequest("initialize", doc.RootElement, default, out _);
        // The index pass runs on the background preparation thread now, so the
        // log lines it writes are not there yet when initialize returns.
        WorkspacePreparationTestWait.WaitForPrepared(handler);
        return handler;
    }

    /// <summary>abc.sv declares modA/modB/modC; top.sv instantiates all three.</summary>
    private (string AbcUri, string TopUri) WriteDesign()
    {
        string abcPath = Path.Combine(_root, "abc.sv");
        File.WriteAllText(abcPath,
            "module modA(input logic a);\n  assign x = a;\nendmodule\n" +
            "module modB(input logic b);\n  assign y = b;\nendmodule\n" +
            "module modC(input logic c);\n  assign z = c;\nendmodule\n");

        string topPath = Path.Combine(_root, "top.sv");
        File.WriteAllText(topPath,
            "module top;\n" +
            "  modA u_a(.a(1'b0));\n" +
            "  modB u_b(.b(1'b0));\n" +
            "  modC u_c(.c(1'b0));\n" +
            "endmodule\n");

        return (new Uri(abcPath).AbsoluteUri, new Uri(topPath).AbsoluteUri);
    }

    private void OpenAll(LspHandler handler, string abcUri, string topUri)
    {
        Notify(handler, "textDocument/didOpen", new
        {
            textDocument = new
            {
                uri = abcUri, languageId = "systemverilog", version = 1,
                text = File.ReadAllText(Path.Combine(_root, "abc.sv")),
            },
        });
        Notify(handler, "textDocument/didOpen", new
        {
            textDocument = new
            {
                uri = topUri, languageId = "systemverilog", version = 1,
                text = File.ReadAllText(Path.Combine(_root, "top.sv")),
            },
        });
    }

    /// <summary>Everything written to the sink since the last drain.</summary>
    private static List<string> DrainLines()
    {
        List<string> lines = new();
        while (Global.TryDequeue(out LogEntry entry)) lines.Add(entry.Message);
        return lines;
    }

    // ------------------------------------------------------------------
    // the line
    // ------------------------------------------------------------------

    /// <summary>
    /// A parse line is <c>&lt;mode&gt; &lt;key&gt; &lt;n&gt; ms</c> - no counts.
    /// </summary>
    /// <remarks>
    /// Pinned on the ABSENCE of "error" / "warning" as well as the presence of
    /// the key: the counts were the part that made the line unreadable, and
    /// re-adding them would silently undo the request.
    /// </remarks>
    [Fact]
    public void AParseLine_NamesTheKeyAndTheElapsedTime_ButNoCounts()
    {
        (string abcUri, string topUri) = WriteDesign();
        LspHandler handler = CreateHandler();
        Global.Reset();
        Global.Enabled = true;

        OpenAll(handler, abcUri, topUri);

        List<string> lines = DrainLines();
        Assert.NotEmpty(lines);

        // The file parse of abc.sv is keyed by project + relative path, with no
        // module part: that is the "this is the whole file" form.
        string abcLine = Assert.Single(lines.Where(l => l.Contains("abc.sv")));
        Assert.EndsWith(" ms", abcLine);

        // No counts anywhere: they belong to the Messages pane.
        foreach (string line in lines)
        {
            Assert.DoesNotContain("error(s)", line);
            Assert.DoesNotContain("warning(s)", line);
            Assert.DoesNotContain("0 error", line);
        }

        // The shape is "<mode> <key> <n> ms": the last two words are the number
        // and "ms".
        string[] parts = abcLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.True(parts.Length >= 4, "expected '<mode> <key> <n> ms', got: " + abcLine);
        Assert.Equal("ms", parts[^1]);
        Assert.True(double.TryParse(parts[^2], out _), "the elapsed time must be a number: " + abcLine);
    }

    /// <summary>
    /// An instance parse names the MODULE, so two modules of one file cannot
    /// produce the same line.
    /// </summary>
    /// <remarks>
    /// This is the reported symptom: three parses of <c>abc.sv</c> read as three
    /// identical lines. The key carries <c>:modB</c>, which is what makes them
    /// distinguishable.
    /// </remarks>
    [Fact]
    public void AnInstanceParse_NamesTheModule_SoOneFileIsNotOneLine()
    {
        (string abcUri, string topUri) = WriteDesign();
        LspHandler handler = CreateHandler();
        OpenAll(handler, abcUri, topUri);

        Global.Reset();
        Global.Enabled = true;

        Request(handler, "rtl/reparse", new
        {
            uri = abcUri,
            parentUri = topUri,
            instancePathSegments = new[] { "u_b" },
        });

        List<string> lines = DrainLines();
        string instanceLine = Assert.Single(lines.Where(l => l.StartsWith("instance ", StringComparison.Ordinal)));

        // ":modB" is the module part of ParsedDocument.KeyGenerator.
        Assert.Contains(":modB", instanceLine);
        Assert.Contains("abc.sv", instanceLine);
        Assert.EndsWith(" ms", instanceLine);
    }

    /// <summary>
    /// Two instances of DIFFERENT modules log two DIFFERENT lines.
    /// </summary>
    /// <remarks>
    /// The negative of the test above: if the key were the file only, both lines
    /// would be identical and the log would be useless for the reported question.
    /// </remarks>
    [Fact]
    public void DifferentInstances_LogDifferentKeys()
    {
        (string abcUri, string topUri) = WriteDesign();
        LspHandler handler = CreateHandler();
        OpenAll(handler, abcUri, topUri);

        Global.Reset();
        Global.Enabled = true;

        Request(handler, "rtl/reparse", new
        {
            uri = abcUri, parentUri = topUri, instancePathSegments = new[] { "u_a" },
        });
        Request(handler, "rtl/reparse", new
        {
            uri = abcUri, parentUri = topUri, instancePathSegments = new[] { "u_c" },
        });

        List<string> instanceLines = DrainLines()
            .Where(l => l.StartsWith("instance ", StringComparison.Ordinal))
            .ToList();

        Assert.Equal(2, instanceLines.Count);
        Assert.Contains(":modA", instanceLines[0]);
        Assert.Contains(":modC", instanceLines[1]);
        Assert.NotEqual(instanceLines[0], instanceLines[1]);
    }

    // ------------------------------------------------------------------
    // the three paths that must log
    // ------------------------------------------------------------------

    /// <summary>An EDIT logs a parse line (Rebuild -> EnsureBuilt -> BuildSymbols).</summary>
    [Fact]
    public void AnEdit_LogsAParseLine()
    {
        (string abcUri, string topUri) = WriteDesign();
        LspHandler handler = CreateHandler();
        OpenAll(handler, abcUri, topUri);

        Global.Reset();
        Global.Enabled = true;

        Notify(handler, "textDocument/didChange", new
        {
            textDocument = new { uri = abcUri, version = 2 },
            contentChanges = new[]
            {
                new { text = File.ReadAllText(Path.Combine(_root, "abc.sv")) + "\n// edited\n" },
            },
        });

        List<string> lines = DrainLines();
        Assert.Contains(lines, l => l.Contains("abc.sv") && l.EndsWith(" ms"));
    }

    /// <summary>
    /// The Simulation Setup walk logs an instance line per parsed instance.
    /// </summary>
    /// <remarks>
    /// The walk parses each instance through the same
    /// <c>ParseInstanceAsync</c> as a click, so the lines are the same shape. What
    /// this pins is that the walk really goes through it - a future "bulk parse"
    /// shortcut that skipped the engine would lose the log.
    /// </remarks>
    [Fact]
    public void TheSimulationSetupWalk_LogsInstanceLines()
    {
        (string abcUri, string topUri) = WriteDesign();
        LspHandler handler = CreateHandler();
        OpenAll(handler, abcUri, topUri);

        Global.Reset();
        Global.Enabled = true;

        // The menu row that builds the setup text is what walks the hierarchy.
        JsonElement result = Request(handler, "rtl/hierarchyMenuInvoke", new
        {
            id = "simulationSetup",
            nodeKind = "file",
            uri = topUri,
            fsPath = Path.Combine(_root, "top.sv"),
            relativePath = "top.sv",
            label = "top.sv",
        });

        List<string> lines = DrainLines();
        Assert.True(lines.Count > 0,
            "the walk wrote nothing; menu result = " + result.GetRawText());

        // Three instances are reachable from top.sv, so three instance parses.
        List<string> instanceLines = lines
            .Where(l => l.StartsWith("instance ", StringComparison.Ordinal))
            .ToList();

        Assert.NotEmpty(instanceLines);
        Assert.Contains(instanceLines, l => l.Contains(":modA"));
        Assert.Contains(instanceLines, l => l.Contains(":modB"));
        Assert.Contains(instanceLines, l => l.Contains(":modC"));
    }

    /// <summary>
    /// The index pass is labelled "index", so it cannot be mistaken for a full
    /// parse of the same key.
    /// </summary>
    /// <remarks>
    /// An index parse and a full parse share a key (both are "the whole file"),
    /// so the MODE is the only thing that tells them apart. Dropping it would
    /// make the log claim the file was fully parsed when only its headers were
    /// read. The pass runs during <c>initialize</c>, so the files have to exist
    /// before the handler is created.
    /// </remarks>
    [Fact]
    public void TheIndexPass_IsLabelledIndex()
    {
        WriteDesign();
        Global.Reset();
        Global.Enabled = true;

        CreateHandler();

        List<string> lines = DrainLines();
        Assert.NotEmpty(lines);
        Assert.Contains(lines, l => l.StartsWith("index ", StringComparison.Ordinal));
        // ... and the key, not a bare file name, is what it names.
        Assert.Contains(lines, l => l.StartsWith("index ", StringComparison.Ordinal)
            && l.Contains("abc.sv"));
    }
}
