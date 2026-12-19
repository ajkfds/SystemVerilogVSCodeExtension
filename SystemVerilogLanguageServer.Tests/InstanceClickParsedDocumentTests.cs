using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// Clicking an instance node must show the document parsed AS that instance, and
/// every OTHER building block in the same file must be greyed out.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why the grey-out matters.</b> A file may declare several modules. When the
/// user clicks an instance, the buffer is parsed as the instantiated block (with
/// its parameter overrides), so the other blocks are <b>not</b> the code being
/// shown. The editor paints them with <c>ColorType.Inactivated</c>. Without that
/// a multi-block file looked identical before and after the click, and there was
/// no way to tell which block had been parsed as.
/// </para>
/// <para>
/// <b>The whole path is exercised:</b> the click (<c>rtl/reparse</c>), the
/// per-key parse (<c>ParseAndApplyInstance</c>), the inactive spans, and the
/// semantic-token stream the client actually receives. The last step is what
/// caught two real bugs: the token was dropped as an overlap, and the legend
/// array had drifted out of order against the <c>TokenTypes</c> enum, so the
/// token was decoded as the wrong type.
/// </para>
/// </remarks>
public class InstanceClickParsedDocumentTests : IDisposable
{
    private readonly string _root;

    public InstanceClickParsedDocumentTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_inact_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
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

    private LspHandler CreateHandler(out InMemorySystemVerilogCore core)
    {
        core = new InMemorySystemVerilogCore();
        LspHandler handler = new(core);
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            processId = 1,
            rootUri = new Uri(_root).AbsoluteUri,
            capabilities = new { },
        }));
        handler.TryHandleRequest("initialize", doc.RootElement, default, out _);
        return handler;
    }

    private static InMemoryFile FindFile(LspHandler handler, string uri)
    {
        InMemoryProject project = (InMemoryProject)typeof(LspHandler)
            .GetMethod("GetOrCreateProjectForUri",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(handler, new object[] { uri })!;
        return (InMemoryFile)project.FindFile(uri)!;
    }

    /// <summary>One file, two modules; `top` instantiates the first.</summary>
    private (string MultiUri, string TopUri, string MultiText) WriteDesign()
    {
        string multiText =
            "module chosen(input logic a, output logic y);\n" +
            "  assign y = ~a;\n" +
            "endmodule\n" +
            "module other(input logic a, output logic y);\n" +
            "  assign y = a;\n" +
            "endmodule\n";
        string multiPath = Path.Combine(_root, "multi.sv");
        File.WriteAllText(multiPath, multiText);

        string topPath = Path.Combine(_root, "top.sv");
        File.WriteAllText(topPath, "module top; chosen u_c(.a(1'b0), .y()); endmodule\n");

        return (new Uri(multiPath).AbsoluteUri, new Uri(topPath).AbsoluteUri, multiText);
    }

    private void OpenAll(LspHandler handler, string multiUri, string topUri, string multiText)
    {
        Notify(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = multiUri, languageId = "systemverilog", version = 1, text = multiText },
        });
        Notify(handler, "textDocument/didOpen", new
        {
            textDocument = new
            {
                uri = topUri,
                languageId = "systemverilog",
                version = 1,
                text = "module top; chosen u_c(.a(1'b0), .y()); endmodule\n",
            },
        });
    }

    /// <summary>The semantic-token stream, decoded into (line, type name).</summary>
    private static List<(int Line, string Type)> DecodeTokens(LspHandler handler, string uri)
    {
        JsonElement tokens = Request(handler, "textDocument/semanticTokens/full",
            new { textDocument = new { uri } });
        int[] data = tokens.GetProperty("data").EnumerateArray().Select(e => e.GetInt32()).ToArray();

        string[] legend = Request(handler, "rtl/theme", new { })
            .GetProperty("tokenTypes").EnumerateArray()
            .Select(e => e.GetString() ?? "").ToArray();

        List<(int Line, string Type)> decoded = new();
        int line = 0;
        for (int i = 0; i + 4 < data.Length; i += 5)
        {
            line += data[i];
            int type = data[i + 3];
            decoded.Add((line, legend.ElementAtOrDefault(type) ?? "?"));
        }
        return decoded;
    }

    /// <summary>
    /// After clicking the instance, the OTHER module of the file is greyed out
    /// and the selected one is not.
    /// </summary>
    [Fact]
    public void ClickingAnInstance_GreysOutTheOtherBlocks()
    {
        (string multiUri, string topUri, string multiText) = WriteDesign();
        LspHandler handler = CreateHandler(out _);
        OpenAll(handler, multiUri, topUri, multiText);

        // The click: parse multi.sv AS `chosen`.
        Request(handler, "rtl/reparse", new
        {
            uri = multiUri,
            parentUri = topUri,
            instancePathSegments = new[] { "u_c" },
        });

        InMemoryFile file = FindFile(handler, multiUri);
        Assert.NotNull(file.SelectedInstance);
        Assert.Equal("chosen", file.SelectedInstance!.ModuleName);

        List<(int Line, string Type)> tokens = DecodeTokens(handler, multiUri);

        const int chosenLine = 0;   // module chosen
        const int otherLine = 3;    // module other

        // The other block is greyed out ...
        Assert.Contains(tokens, t => t.Line == otherLine && t.Type == "inactive");

        // ... INCLUDING its `module` and `endmodule` keywords.
        //
        // Those two were the bug: `Root.skipBlock` started colouring AFTER the
        // `module` keyword and stopped BEFORE `endmodule`, so a greyed block still
        // began and ended with a blue keyword. The grey-out then looked broken
        // rather than "this block is not the one being shown". Pinned on the
        // keyword's own offset, because "some inactive token exists on the line"
        // was already true while the keywords stayed blue.
        InMemoryFile bufferFile = FindFile(handler, multiUri);
        var buffer = (SystemVerilogCore.Documents.IVerilogTextDocument)bufferFile.CodeDocument;
        List<(int Start, int Len)> inactiveSpans = buffer.GetColorSpans()
            .Where(s => (SystemVerilogCore.Documents.VerilogColorType)s.ColorIndex
                == SystemVerilogCore.Documents.VerilogColorType.Inactivated)
            .Select(s => (s.Index, s.Length))
            .ToList();

        int moduleAt = multiText.IndexOf("module other", StringComparison.Ordinal);
        int endmoduleAt = multiText.LastIndexOf("endmodule", StringComparison.Ordinal);
        Assert.Contains(inactiveSpans, s => s.Start == moduleAt);
        Assert.Contains(inactiveSpans, s => s.Start == endmoduleAt);

        // ... and the selected block is NOT: it is the code being shown, so it
        // keeps its real colours.
        Assert.DoesNotContain(tokens, t => t.Line == chosenLine && t.Type == "inactive");
    }

    /// <summary>
    /// The selected block keeps its normal colouring - the grey-out must not
    /// cover the whole file.
    /// </summary>
    /// <remarks>
    /// A naive "paint everything inactive" would pass the first test. This pins
    /// that the click still produces a properly coloured block to read.
    /// </remarks>
    [Fact]
    public void TheSelectedBlock_KeepsItsColours()
    {
        (string multiUri, string topUri, string multiText) = WriteDesign();
        LspHandler handler = CreateHandler(out _);
        OpenAll(handler, multiUri, topUri, multiText);

        Request(handler, "rtl/reparse", new
        {
            uri = multiUri,
            parentUri = topUri,
            instancePathSegments = new[] { "u_c" },
        });

        List<(int Line, string Type)> tokens = DecodeTokens(handler, multiUri);

        // `module` on the chosen line is a keyword, not a grey blob.
        Assert.Contains(tokens, t => t.Line == 0 && t.Type == "keyword");
    }

    /// <summary>
    /// The parse really is the instance's KEY: the parameter override from the
    /// instantiation is applied.
    /// </summary>
    /// <remarks>
    /// The requirement is "call the parsedDocument for that key", not "re-parse
    /// the file". With an override the parsed block's parameter value differs
    /// from the declared default, which is the observable difference.
    /// </remarks>
    [Fact]
    public void TheClick_ParsesTheInstanceKey_NotThePlainFile()
    {
        string leafPath = Path.Combine(_root, "leaf.sv");
        string leafText =
            "module leaf #(parameter int W = 8) (output logic [W-1:0] q);\n" +
            "  assign q = '0;\n" +
            "endmodule\n" +
            "module unused_block(input logic a);\n" +
            "endmodule\n";
        File.WriteAllText(leafPath, leafText);

        string topPath = Path.Combine(_root, "top.sv");
        File.WriteAllText(topPath,
            "module top; leaf #(.W(4)) u_leaf(.q()); endmodule\n");

        string leafUri = new Uri(leafPath).AbsoluteUri;
        string topUri = new Uri(topPath).AbsoluteUri;

        LspHandler handler = CreateHandler(out _);
        Notify(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = leafUri, languageId = "systemverilog", version = 1, text = leafText },
        });
        Notify(handler, "textDocument/didOpen", new
        {
            textDocument = new
            {
                uri = topUri,
                languageId = "systemverilog",
                version = 1,
                text = "module top; leaf #(.W(4)) u_leaf(.q()); endmodule\n",
            },
        });

        Request(handler, "rtl/reparse", new
        {
            uri = leafUri,
            parentUri = topUri,
            instancePathSegments = new[] { "u_leaf" },
        });

        InMemoryFile file = FindFile(handler, leafUri);
        Assert.NotNull(file.SelectedInstance);
        Assert.Equal("leaf", file.SelectedInstance!.ModuleName);
        // the override is what makes it "that key" rather than the plain file
        Assert.True(file.SelectedInstance.ParameterOverrides.ContainsKey("W"));

        // and the file's parse result is the instance's, not the default one
        Assert.NotNull(file.ParsedDocument);
        List<(int Line, string Type)> tokens = DecodeTokens(handler, leafUri);
        Assert.Contains(tokens, t => t.Line >= 3 && t.Type == "inactive");
    }

    /// <summary>
    /// The legend and the <c>TokenTypes</c> enum must agree, because the wire
    /// stream is an INDEX into the legend.
    /// </summary>
    /// <remarks>
    /// This is the bug the end-to-end test above caught: "inactive" was inserted
    /// before "annotation" in the array, so every later index shifted by one and
    /// the emitted tokens were decoded as the wrong type - the grey-out vanished
    /// and annotation colours moved.
    /// </remarks>
    [Fact]
    public void TheLegend_MatchesTheTokenTypesEnum()
    {
        string[] legend = SystemVerilogLanguageServer.Server.LspHandler.SemanticTokenTypes;

        foreach (SystemVerilogLanguageServer.Server.TokenTypes value
                 in Enum.GetValues<SystemVerilogLanguageServer.Server.TokenTypes>())
        {
            string expected = value.ToString().ToLowerInvariant();
            Assert.True((int)value < legend.Length,
                "the legend has no entry for " + value + " (index " + (int)value + ")");
            Assert.Equal(expected, legend[(int)value]);
        }
    }
}
