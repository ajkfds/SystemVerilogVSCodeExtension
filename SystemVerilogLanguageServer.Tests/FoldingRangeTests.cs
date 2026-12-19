using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// <c>textDocument/foldingRange</c> must fold <b>per building block</b>, so a
/// file with several modules can be collapsed one module at a time.
/// </summary>
/// <remarks>
/// <para>
/// <b>The reported gap.</b> The ranges came only from the parser's syntactic
/// blocks (<c>begin/end</c>, <c>case/endcase</c>, ...), which live INSIDE a
/// body. A multi-module file therefore had no fold at the module level - the one
/// fold a reader of such a file actually wants.
/// </para>
/// <para>
/// The range comes from the parse result itself: a building block's name token
/// through its last token (<c>NameReference</c> .. <c>LastIndexReference</c>).
/// That is the "block 指定" the parsed document already carries, so no second
/// scan of the text is needed.
/// </para>
/// </remarks>
public class FoldingRangeTests : IDisposable
{
    private readonly string _root;

    public FoldingRangeTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_fold_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
    }

    private LspHandler CreateHandler()
    {
        LspHandler handler = new(new InMemorySystemVerilogCore());
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            processId = 1,
            rootUri = new Uri(_root).AbsoluteUri,
            capabilities = new { },
        }));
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

    private static void Notify(LspHandler handler, string method, object parameters)
    {
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(parameters));
        handler.TryHandleNotification(method, doc.RootElement, default);
    }

    private string WriteFile(string name, string text)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, text);
        return new Uri(path).AbsoluteUri;
    }

    /// <summary>The (start, end) line pairs the server reports.</summary>
    private static List<(int Start, int End)> Ranges(LspHandler handler, string uri)
    {
        JsonElement result = Request(handler, "textDocument/foldingRange",
            new { textDocument = new { uri } });
        return result.EnumerateArray()
            .Select(r => (
                r.GetProperty("startLine").GetInt32(),
                r.GetProperty("endLine").GetInt32()))
            .ToList();
    }

    /// <summary>
    /// A file with two modules folds once per module.
    /// </summary>
    /// <remarks>
    /// This is the reported gap: before the block ranges were added, a file whose
    /// modules contain no <c>begin/end</c> reported no folds at all.
    /// </remarks>
    [Fact]
    public void ATwoModuleFile_FoldsOncePerModule()
    {
        string uri = WriteFile("two.sv",
            "module a(input logic x, output logic y);\n" +   // 0
            "  assign y = x;\n" +                            // 1
            "endmodule\n" +                                  // 2
            "module b(input logic x, output logic y);\n" +   // 3
            "  assign y = ~x;\n" +                           // 4
            "endmodule\n");                                  // 5

        LspHandler handler = CreateHandler();
        Notify(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri, languageId = "systemverilog", version = 1,
                text = File.ReadAllText(Path.Combine(_root, "two.sv")) },
        });

        List<(int Start, int End)> ranges = Ranges(handler, uri);

        Assert.Contains((0, 2), ranges);   // module a .. endmodule
        Assert.Contains((3, 5), ranges);   // module b .. endmodule
    }

    /// <summary>
    /// A body region (a function body) keeps its own fold alongside the module's.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>What this pins, and why it is not "a nested begin/end folds".</b>
    /// The parser records an <c>AppendBlock</c> region for a building block, a
    /// generate block, an instantiation and a function / task - but <b>not</b> for
    /// a statement-level <c>begin/end</c>, named or not (verified: an
    /// <c>always_ff ... begin : g_body ... end</c> produces no region). So a
    /// nested statement block has nothing to fold from, and asserting otherwise
    /// would pin a parser feature that does not exist.
    /// </para>
    /// <para>
    /// What the folding layer must still get right is that adding the BLOCK
    /// ranges did not swallow the parser's own ones: a function body inside a
    /// module folds separately from the module.
    /// </para>
    /// </remarks>
    [Fact]
    public void ABodyRegion_IsKeptAlongsideTheBlockFold()
    {
        string uri = WriteFile("nested.sv",
            "module a(input logic clk, output logic q);\n" +   // 0
            "  function automatic logic f(input logic x);\n" + // 1
            "    f = x;\n" +                                    // 2
            "  endfunction\n" +                                 // 3
            "  assign q = f(clk);\n" +                          // 4
            "endmodule\n");                                     // 5

        LspHandler handler = CreateHandler();
        Notify(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri, languageId = "systemverilog", version = 1,
                text = File.ReadAllText(Path.Combine(_root, "nested.sv")) },
        });

        List<(int Start, int End)> ranges = Ranges(handler, uri);

        // the module fold ...
        Assert.Contains((0, 5), ranges);
        // ... and the function body's own fold, inside it
        Assert.Contains(ranges, r => r.Start > 0 && r.Start < 5 && r.End < 5);
    }

    /// <summary>No duplicate ranges: two fold arrows on one line is a bug.</summary>
    [Fact]
    public void Ranges_AreNotDuplicated()
    {
        string uri = WriteFile("dup.sv",
            "module a(input logic clk);\n" +
            "  always_ff @(posedge clk) begin\n" +
            "    ;\n" +
            "  end\n" +
            "endmodule\n");

        LspHandler handler = CreateHandler();
        Notify(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri, languageId = "systemverilog", version = 1,
                text = File.ReadAllText(Path.Combine(_root, "dup.sv")) },
        });

        List<(int Start, int End)> ranges = Ranges(handler, uri);
        Assert.Equal(ranges.Count, ranges.Distinct().Count());
    }

    /// <summary>
    /// Every range is a real multi-line range inside the document.
    /// </summary>
    /// <remarks>
    /// A single-line range renders as a fold arrow that does nothing when
    /// clicked, and an end past the last line makes VS Code clamp it to the
    /// wrong place.
    /// </remarks>
    [Fact]
    public void EveryRange_SpansMoreThanOneLine()
    {
        string uri = WriteFile("one.sv",
            "module a;\n" +
            "endmodule\n");

        LspHandler handler = CreateHandler();
        Notify(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri, languageId = "systemverilog", version = 1,
                text = File.ReadAllText(Path.Combine(_root, "one.sv")) },
        });

        List<(int Start, int End)> ranges = Ranges(handler, uri);
        Assert.All(ranges, r => Assert.True(r.End > r.Start, "single-line range " + r));
        Assert.All(ranges, r => Assert.True(r.Start >= 0 && r.End <= 1,
            "range outside the document: " + r));
    }

    /// <summary>
    /// An interface / package / class folds too, not only a module.
    /// </summary>
    /// <remarks>
    /// The ranges come from the building-block list of the parse result, so every
    /// kind is covered by construction - this pins that a non-module kind really
    /// is in that list.
    /// </remarks>
    [Fact]
    public void ANonModuleBlock_FoldsToo()
    {
        string uri = WriteFile("pkg.sv",
            "package p;\n" +
            "  parameter int W = 8;\n" +
            "endpackage\n");

        LspHandler handler = CreateHandler();
        Notify(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri, languageId = "systemverilog", version = 1,
                text = File.ReadAllText(Path.Combine(_root, "pkg.sv")) },
        });

        Assert.Contains((0, 2), Ranges(handler, uri));
    }
}
