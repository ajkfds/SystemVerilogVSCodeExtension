using System.Text;
using System.Text.Json;
using SystemVerilogCore;
using SystemVerilogCore.Documents;
using SystemVerilogLanguageServer.Server;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// End-to-end tests that drive <see cref="LspHandler"/> through the same
/// JSON message shapes the language client uses. The tests use the
/// in-memory core; the parser-backed adapter is covered separately by
/// the editor's own test suite.
/// </summary>
public class LspHandlerEndToEndTests
{
    [Fact]
    public void DidOpen_RegistersFile()
    {
        InMemorySystemVerilogCore core = new InMemorySystemVerilogCore();
        LspHandler handler = new LspHandler(core);
        string didOpen = SerializeParams(new
        {
            textDocument = new
            {
                uri = "file:///test.sv",
                languageId = "systemverilog",
                version = 1,
                text = "module foo; endmodule"
            }
        });
        using JsonDocument doc = JsonDocument.Parse(didOpen);
        bool handled = handler.TryHandleNotification("textDocument/didOpen", doc.RootElement, default);

        Assert.True(handled);
        ISystemVerilogProject project = core.GetOrCreateProjectPublic("default");
        ISystemVerilogFile? file = project.FindFile("file:///test.sv");
        Assert.NotNull(file);
        Assert.Equal("module foo; endmodule", file!.CodeDocument.GetText());
    }

    [Fact]
    public void DidOpen_ThenDidChange_UpdatesText()
    {
        InMemorySystemVerilogCore core = new InMemorySystemVerilogCore();
        LspHandler handler = new LspHandler(core);
        SendNotification(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = "file:///test.sv", text = "old" }
        });

        SendNotification(handler, "textDocument/didChange", new
        {
            textDocument = new { uri = "file:///test.sv", version = 2 },
            contentChanges = new[] { new { text = "new content" } }
        });

        ISystemVerilogProject project = core.GetOrCreateProjectPublic("default");
        ISystemVerilogFile file = project.FindFile("file:///test.sv")!;
        Assert.Equal("new content", file.CodeDocument.GetText());
    }

    [Fact]
    public void DidClose_RemovesFile()
    {
        InMemorySystemVerilogCore core = new InMemorySystemVerilogCore();
        LspHandler handler = new LspHandler(core);
        SendNotification(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = "file:///test.sv", text = "module m; endmodule" }
        });
        Assert.NotNull(core.GetOrCreateProjectPublic("default").FindFile("file:///test.sv"));

        SendNotification(handler, "textDocument/didClose", new
        {
            textDocument = new { uri = "file:///test.sv" }
        });
        Assert.Null(core.GetOrCreateProjectPublic("default").FindFile("file:///test.sv"));
    }

    [Fact]
    public void Definition_AfterDidOpen_ReturnsRegisteredSymbol()
    {
        InMemorySystemVerilogCore core = new InMemorySystemVerilogCore();
        LspHandler handler = new LspHandler(core);
        // Pre-register a symbol at offset 7 (the 'm' in 'module bar').
        SendNotification(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = "file:///foo.sv", text = "module bar; endmodule" }
        });
        ISystemVerilogProject project = core.GetOrCreateProjectPublic("default");
        InMemoryFile file = (InMemoryFile)project.FindFile("file:///foo.sv")!;
        file.AddSymbol(new DefinitionTestSymbol("bar", SystemVerilogNamedElementKind.Module, new SystemVerilogRange(7, 3)));

        // Build a textDocument/definition request.
        object? result = SendRequest(handler, "textDocument/definition", new
        {
            textDocument = new { uri = "file:///foo.sv" },
            position = new { line = 0, character = 7 }
        });

        Assert.NotNull(result);
        Location[]? locations = result as Location[];
        Assert.NotNull(locations);
        Assert.Single(locations!);
        Assert.Equal("file:///foo.sv", locations![0].Uri);
        Assert.Equal(0, locations[0].Range.Start.Line);
        Assert.Equal(7, locations[0].Range.Start.Character);
        Assert.Equal(0, locations[0].Range.End.Line);
        Assert.Equal(10, locations[0].Range.End.Character);
    }

    [Fact]
    public void DocumentSymbol_ReturnsRootNamespace()
    {
        InMemorySystemVerilogCore core = new InMemorySystemVerilogCore();
        LspHandler handler = new LspHandler(core);
        SendNotification(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = "file:///foo.sv", text = "module bar; endmodule" }
        });

        object? result = SendRequest(handler, "textDocument/documentSymbol", new
        {
            textDocument = new { uri = "file:///foo.sv" }
        });

        Assert.NotNull(result);
        System.Collections.IList? list = result as System.Collections.IList;
        Assert.NotNull(list);
        Assert.Single(list!);
    }

    [Fact]
    public void DocumentSymbol_WithBuildingBlock_ListsModuleAsChild()
    {
        InMemorySystemVerilogCore core = new InMemorySystemVerilogCore();
        LspHandler handler = new LspHandler(core);
        SendNotification(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = "file:///foo.sv", text = "module bar; endmodule" }
        });
        ISystemVerilogProject project = core.GetOrCreateProjectPublic("default");
        InMemoryFile file = (InMemoryFile)project.FindFile("file:///foo.sv")!;
        file.AddBuildingBlock(new InMemoryBuildingBlock(
            "bar", SystemVerilogBuildingBlockKind.Module, new SystemVerilogRange(7, 3), file));

        object? result = SendRequest(handler, "textDocument/documentSymbol", new
        {
            textDocument = new { uri = "file:///foo.sv" }
        });

        DocumentSymbol? root = SingleRoot(result);
        Assert.Equal("$root", root.Name);
        Assert.NotNull(root.Children);
        Assert.Single(root.Children!);
        Assert.Equal("bar", root.Children![0].Name);
        Assert.Equal(SymbolKind.Module, root.Children[0].Kind);
    }

    [Fact]
    public void DocumentSymbol_WithMember_ListsMemberAsChild()
    {
        InMemorySystemVerilogCore core = new InMemorySystemVerilogCore();
        LspHandler handler = new LspHandler(core);
        SendNotification(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = "file:///pkg.sv", text = "package pkg; endpackage" }
        });
        ISystemVerilogProject project = core.GetOrCreateProjectPublic("default");
        InMemoryFile file = (InMemoryFile)project.FindFile("file:///pkg.sv")!;
        InMemoryBuildingBlock pkgBlock = new InMemoryBuildingBlock(
            "pkg", SystemVerilogBuildingBlockKind.Package, new SystemVerilogRange(8, 3), file);
        file.AddBuildingBlock(pkgBlock);
        pkgBlock.AddMember(new DefinitionTestSymbol(
            "MY_CONST", SystemVerilogNamedElementKind.Parameter, new SystemVerilogRange(20, 8)));

        object? result = SendRequest(handler, "textDocument/documentSymbol", new
        {
            textDocument = new { uri = "file:///pkg.sv" }
        });

        DocumentSymbol? root = SingleRoot(result);
        Assert.NotNull(root.Children);
        DocumentSymbol? pkg = Assert.Single(root.Children!);
        Assert.Equal("pkg", pkg.Name);
        Assert.Equal(SymbolKind.Package, pkg.Kind);
        Assert.NotNull(pkg.Children);
        DocumentSymbol? constant = Assert.Single(pkg.Children!);
        Assert.Equal("MY_CONST", constant.Name);
        Assert.Equal(SymbolKind.Constant, constant.Kind);
    }

    [Fact]
    public void DocumentSymbol_WithoutBlocks_OmitsChildren()
    {
        InMemorySystemVerilogCore core = new InMemorySystemVerilogCore();
        LspHandler handler = new LspHandler(core);
        SendNotification(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = "file:///empty.sv", text = "// nothing here" }
        });

        object? result = SendRequest(handler, "textDocument/documentSymbol", new
        {
            textDocument = new { uri = "file:///empty.sv" }
        });

        DocumentSymbol? root = SingleRoot(result);
        Assert.Null(root.Children);
    }

    private static DocumentSymbol SingleRoot(object? result)
    {
        System.Collections.IList? list = result as System.Collections.IList;
        Assert.NotNull(list);
        DocumentSymbol? root = list![0] as DocumentSymbol;
        Assert.NotNull(root);
        return root!;
    }

    /// <summary>
    /// In-memory building block used by the documentSymbol tests. Carries
    /// its own member list so the documentSymbol provider can flatten it
    /// into the LSP hierarchy.
    /// </summary>
    private sealed class InMemoryBuildingBlock : ISystemVerilogBuildingBlock
    {
        private readonly List<ISystemVerilogNamedElement> _members = new();

        public InMemoryBuildingBlock(
            string name,
            SystemVerilogBuildingBlockKind kind,
            SystemVerilogRange range,
            ISystemVerilogFile file)
        {
            Name = name;
            Kind = kind;
            DefinitionRange = range;
            File = file;
        }

        public string Name { get; }
        public SystemVerilogBuildingBlockKind Kind { get; }
        public SystemVerilogRange? DefinitionRange { get; }
        public ISystemVerilogFile? File { get; }
        public ISystemVerilogBuildingBlock? Owner => null;
        public IReadOnlyDictionary<string, ISystemVerilogBuildingBlock> BuildingBlocks =>
            new Dictionary<string, ISystemVerilogBuildingBlock>();
        public IReadOnlyList<ISystemVerilogNamedElement> Members => _members;
        public IReadOnlyList<SystemVerilogAutocompleteItem> AutocompleteItems { get; }
            = System.Array.Empty<SystemVerilogAutocompleteItem>();
        public void AddMember(ISystemVerilogNamedElement member) => _members.Add(member);
        SystemVerilogNamedElementKind ISystemVerilogNamedElement.Kind => SystemVerilogNamedElementKind.Unknown;
    }

    [Fact]
    public void Hover_ReturnsMarkdownWithDefinition()
    {
        InMemorySystemVerilogCore core = new InMemorySystemVerilogCore();
        LspHandler handler = new LspHandler(core);
        SendNotification(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = "file:///foo.sv", text = "module bar; endmodule" }
        });
        ISystemVerilogProject project = core.GetOrCreateProjectPublic("default");
        InMemoryFile file = (InMemoryFile)project.FindFile("file:///foo.sv")!;
        file.AddSymbol(new DefinitionTestSymbol("bar", SystemVerilogNamedElementKind.Module, new SystemVerilogRange(7, 3)));

        object? result = SendRequest(handler, "textDocument/hover", new
        {
            textDocument = new { uri = "file:///foo.sv" },
            position = new { line = 0, character = 7 }
        });

        Hover? hover = result as Hover;
        Assert.NotNull(hover);
        Assert.Equal("markdown", hover!.Contents.Kind);
        Assert.Contains("module bar", hover.Contents.Value);
    }

    /// <summary>
    /// The hover response must include the parser-side detail the label cannot
    /// show (value, port list), not just the name and the definition path.
    ///
    /// <para>
    /// The editor's mouse-over hint renders the element's label, which shows
    /// this information; the language server has to state it as text. Before
    /// this, the response was only "```systemverilog\n&lt;name&gt;\n```" plus
    /// "_Defined in: ..._", i.e. the user saw the identifier and the file but
    /// no value or port list.
    /// </para>
    /// <para>
    /// A data object's type and width are deliberately absent: the declaration
    /// label shown above the detail block already carries both ("logic [7:0]
    /// aaaa"), and markdown collapses a single newline to a space, so the
    /// repetition read as one long line "type: logic [7:0] bit width: 8".
    /// </para>
    /// </summary>
    [Fact]
    public void Hover_IncludesParserDetail()
    {
        InMemorySystemVerilogCore core = new InMemorySystemVerilogCore();
        LspHandler handler = new LspHandler(core);
        string text =
            "module leaf #(parameter int W = 8) (input logic [W-1:0] DATA_I, output logic [W-1:0] DATA_O);\n"
            + "endmodule\n"
            + "module top;\n"
            + "  logic [7:0] aaaa;\n"
            + "  leaf #(.W(8)) u_leaf (.DATA_I(aaaa), .DATA_O());\n"
            + "endmodule\n";
        SendNotification(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = "file:///detail.sv", text }
        });

        // the local variable: the label alone, no redundant type / width trailer
        int variableIndex = text.IndexOf("aaaa", StringComparison.Ordinal);
        Hover? variableHover = SendRequest(handler, "textDocument/hover", new
        {
            textDocument = new { uri = "file:///detail.sv" },
            position = PositionAt(text, variableIndex),
        }) as Hover;
        Assert.NotNull(variableHover);
        string variableValue = variableHover!.Contents.Value;
        // The label carries the type and the packed range...
        Assert.Contains("logic", PlainText(variableValue));
        Assert.Contains("[7:0]", PlainText(variableValue));
        // ...so the detail trailer must not repeat them.
        Assert.DoesNotContain("type: ", variableValue);
        Assert.DoesNotContain("bit width: ", variableValue);

        // the parameter: type + value
        int parameterIndex = text.IndexOf("W = 8", StringComparison.Ordinal);
        Hover? parameterHover = SendRequest(handler, "textDocument/hover", new
        {
            textDocument = new { uri = "file:///detail.sv" },
            position = PositionAt(text, parameterIndex),
        }) as Hover;
        Assert.NotNull(parameterHover);
        Assert.Contains("value: 8", parameterHover!.Contents.Value);

        // the module: its port list
        int moduleIndex = text.IndexOf("leaf #(", StringComparison.Ordinal);
        Hover? moduleHover = SendRequest(handler, "textDocument/hover", new
        {
            textDocument = new { uri = "file:///detail.sv" },
            position = PositionAt(text, moduleIndex),
        }) as Hover;
        Assert.NotNull(moduleHover);
        Assert.Contains("ports: ", moduleHover!.Contents.Value);
        Assert.Contains("DATA_I", moduleHover.Contents.Value);
    }

    /// <summary>
    /// The hover signature must carry the parser's own label, coloured with
    /// the palette the parser recorded.
    ///
    /// <para>
    /// The label is rendered as inline HTML spans: VS Code's markdown
    /// sanitizer keeps <c>color</c> / <c>background-color</c> (6-digit hex) and
    /// drops every other CSS property, so a <c>style</c> attribute holding
    /// only <c>color</c> survives while <c>class</c> does not. Rendering the
    /// parser label (not a re-worded description) is what makes the VS Code
    /// hover match the editor's mouse-over hint - before this the block was
    /// the bare name, so nothing in it could be coloured.
    /// </para>
    /// </summary>
    [Fact]
    public void Hover_SignatureIsTheParserLabelInColour()
    {
        InMemorySystemVerilogCore core = new InMemorySystemVerilogCore();
        LspHandler handler = new LspHandler(core);
        string text =
            "module top;\n"
            + "  logic [7:0] data_bus;   // bus\n"
            + "endmodule\n";
        SendNotification(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = "file:///fence.sv", text }
        });

        int index = text.IndexOf("data_bus", StringComparison.Ordinal);
        Hover? hover = SendRequest(handler, "textDocument/hover", new
        {
            textDocument = new { uri = "file:///fence.sv" },
            position = PositionAt(text, index),
        }) as Hover;

        Assert.NotNull(hover);
        string value = hover!.Contents.Value;
        // The label is inline HTML: a coloured span carrying the palette hex
        // the parser recorded. A fenced block would need a TextMate grammar to
        // re-derive the colours from the text, and it cannot tell a net from a
        // register - it is gone.
        Assert.Contains("<span style=\"color:", value);
        // The label itself: type keyword, packed range, name.
        string plain = PlainText(value);
        Assert.Contains("logic", plain);
        Assert.Contains("[7:0]", plain);
        Assert.Contains("data_bus", plain);
    }

    /// <summary>
    /// The argument hint ("input [7:0] DATA_I") must come back from the HOVER,
    /// in colour, instead of from the monochrome signature help popup.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Reported symptom: moving the caret onto <c>aa</c> in
    /// <c>.DATA_I ( aa )</c> first showed <c>input [7:0] DATA_I</c> with no
    /// colours, then the error popup replaced it. The port hint was served by
    /// <c>textDocument/signatureHelp</c>, whose
    /// <c>SignatureInformation.label</c> is plain text - the LSP has no way to
    /// carry the palette runs - so it could never be coloured.
    /// </para>
    /// <para>
    /// The hint now travels with the hover, which is rendered from inline HTML
    /// and keeps the colours, so one popup shows both.
    /// </para>
    /// </remarks>
    [Fact]
    public void Hover_CarriesTheArgumentHintInColour()
    {
        InMemorySystemVerilogCore core = new InMemorySystemVerilogCore();
        LspHandler handler = new LspHandler(core);
        string text =
            "module MOD(input logic [7:0] DATA_I);\n"
            + "endmodule\n"
            + "module top;\n"
            + "  logic [2:0] aa;\n"
            + "  logic clk;\n"
            + "  MOD u_mod(.DATA_I ( aa ), .CLK_I ( clk ));\n"
            + "endmodule\n";
        SendNotification(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = "file:///hint.sv", text }
        });

        // The caret is on the CONNECTED EXPRESSION, inside the connection list.
        int index = text.LastIndexOf("aa", StringComparison.Ordinal) + 1;
        Hover? hover = SendRequest(handler, "textDocument/hover", new
        {
            textDocument = new { uri = "file:///hint.sv" },
            position = PositionAt(text, index),
        }) as Hover;

        Assert.NotNull(hover);
        string value = hover!.Contents.Value;

        // The hint's text is there...
        string plain = PlainText(value);
        Assert.Contains("DATA_I", plain);
        Assert.Contains("[7:0]", plain);

        // ...and it is COLOURED, which is the whole point of moving it here.
        Assert.Contains("<span style=\"color:", value);
    }

    /// <summary>
    /// A building block has no parser label, but its hover must still be
    /// coloured like every other hover (the signature becomes one keyword run).
    /// </summary>
    [Fact]
    public void Hover_BuildingBlock_UsesTheSameRendering()
    {
        InMemorySystemVerilogCore core = new InMemorySystemVerilogCore();
        LspHandler handler = new LspHandler(core);
        string text = "module leaf;\nendmodule\n";
        SendNotification(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = "file:///block.sv", text }
        });

        int index = text.IndexOf("leaf", StringComparison.Ordinal);
        Hover? hover = SendRequest(handler, "textDocument/hover", new
        {
            textDocument = new { uri = "file:///block.sv" },
            position = PositionAt(text, index),
        }) as Hover;

        Assert.NotNull(hover);
        Assert.Contains("<span style=\"color:", hover!.Contents.Value);
        Assert.Contains("module leaf", PlainText(hover.Contents.Value));
    }

    /// <summary>
    /// The label's comment annotation lines (`@sync clk`) must reach the hover:
    /// the editor paints them with a distinct colour, so dropping them would
    /// lose information the desktop hint shows.
    /// </summary>
    /// <remarks>
    /// The clock has to be declared: the parser only records the domain when
    /// the annotated signal resolves, so an undeclared clock yields no
    /// annotation line at all (verified - the editor's hint behaves the same).
    /// </remarks>
    [Fact]
    public void Hover_KeepsTheLabelAnnotationLines()
    {
        InMemorySystemVerilogCore core = new InMemorySystemVerilogCore();
        LspHandler handler = new LspHandler(core);
        string text =
            "module top;\n"
            + "  logic clk;\n"
            + "  logic [7:0] sync_var; // @sync:clk\n"
            + "endmodule\n";
        SendNotification(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = "file:///sync.sv", text }
        });

        int index = text.IndexOf("sync_var", StringComparison.Ordinal);
        Hover? hover = SendRequest(handler, "textDocument/hover", new
        {
            textDocument = new { uri = "file:///sync.sv" },
            position = PositionAt(text, index),
        }) as Hover;

        Assert.NotNull(hover);
        Assert.Contains("@sync", hover!.Contents.Value);
    }

    /// <summary>
    /// The hover's visible text with the colour spans removed.
    /// </summary>
    /// <remarks>
    /// The label is a run of <c>&lt;span style="color:...;"&gt;</c> elements, one
    /// per parser run, so a phrase can be split across spans (the digits of a
    /// packed range each carry their own colour). Asserting on the raw markup
    /// would then depend on where the parser happened to break the runs;
    /// stripping the tags asserts what the reader actually sees.
    /// </remarks>
    private static string PlainText(string html) =>
        System.Text.RegularExpressions.Regex.Replace(html, "<[^>]*>", string.Empty);

    /// <summary>Converts a document offset into an LSP position.</summary>
    private static object PositionAt(string text, int index)
    {
        int line = 0;
        int lineStart = 0;
        for (int i = 0; i < index && i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                line++;
                lineStart = i + 1;
            }
        }
        return new { line, character = index - lineStart };
    }

    /// <summary>
    /// The popup must <b>not</b> repeat the messages that the published
    /// diagnostics already carry.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The hover used to append the parser's messages at the position, because
    /// VS Code only asks for a hover on mouse-over and a reader who moved the
    /// caret onto an error saw nothing. The messages are now published as
    /// diagnostics, and <b>VS Code draws a diagnostic inside the hover widget
    /// itself</b> (severity icon, text and the rule id). Appending them from the
    /// hint as well put two copies of every error in one popup:
    /// </para>
    /// <code>
    /// ● bitwidth mismatch 8 &lt;- 7 (verilog/bit-width-mismatch-8-7)   &lt;- diagnostic
    /// ▲ bit width mismatch 8 &lt;- 7                                    &lt;- hint
    /// </code>
    /// <para>
    /// So the hint's messages stay on <c>VerilogHintContent.Messages</c> for
    /// hosts that draw the popup themselves (the desktop editor, where no
    /// diagnostic widget exists), and the LSP hover renders the label only.
    /// </para>
    /// </remarks>
    [Fact]
    public void Hover_DoesNotRepeatTheDiagnosticMessages()
    {
        InMemorySystemVerilogCore core = new InMemorySystemVerilogCore();
        LspHandler handler = new LspHandler(core);
        string text =
            "module top;\n"
            + "  assign undeclared_signal = 1'b0;\n"
            + "endmodule\n";
        SendNotification(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = "file:///msg.sv", text }
        });

        // Step INSIDE the word: the parser's hint path declines a position whose
        // preceding character is a space (the caret "before" a token is not a
        // hover over it), so offset 0 of the word yields no hint at all.
        int index = text.IndexOf("undeclared_signal", StringComparison.Ordinal) + 1;
        Hover? hover = SendRequest(handler, "textDocument/hover", new
        {
            textDocument = new { uri = "file:///msg.sv" },
            position = PositionAt(text, index),
        }) as Hover;

        Assert.NotNull(hover);
        string value = hover!.Contents.Value;

        // No message copy and no severity glyph: the diagnostic owns those.
        Assert.DoesNotContain("\u25b2", value);
        Assert.DoesNotContain("Implicit net declaration", value);
        Assert.DoesNotContain("unused", value);

        // The declaration label is still there, in colour.
        Assert.Contains("<span style=\"color:", value);
    }

    /// <summary>
    /// Hovering a NAMED PORT identifier (<c>.AAA (BBB)</c>) must describe the
    /// connected port declaration of the instantiated module.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The named-port identifier is not a symbol: it is a label on the
    /// connection, so the element table has nothing to resolve there and the
    /// hover came back empty. Only the connected EXPRESSION (<c>BBB</c>)
    /// resolved, because that side is a real data-object reference.
    /// </para>
    /// <para>
    /// The rule lives on the instantiation
    /// (<c>ModuleInstantiation.GetPopupElementAt(IndexReference)</c>): it knows
    /// both the written port name and the module it instantiates, so the popup
    /// describes the PORT (direction, type, width) rather than the instance.
    /// </para>
    /// </remarks>
    [Fact]
    public void Hover_NamedPortConnection_DescribesThePort()
    {
        InMemorySystemVerilogCore core = new InMemorySystemVerilogCore();
        LspHandler handler = new LspHandler(core);
        string text =
            "module MOD\n"
            + "(\n"
            + "  input logic [7:0] AAA,\n"
            + "  output logic [3:0] CCC\n"
            + ");\n"
            + "endmodule\n"
            + "module top;\n"
            + "  logic [7:0] BBB;\n"
            + "  MOD u_mod\n"
            + "  (\n"
            + "    .AAA (BBB)\n"
            + "  );\n"
            + "endmodule\n";
        SendNotification(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = "file:///namedport.sv", text }
        });

        // Step inside AAA (the port identifier), not onto the '.'.
        int index = text.IndexOf(".AAA", StringComparison.Ordinal) + 2;
        Hover? hover = SendRequest(handler, "textDocument/hover", new
        {
            textDocument = new { uri = "file:///namedport.sv" },
            position = PositionAt(text, index),
        }) as Hover;

        Assert.NotNull(hover);
        string value = PlainText(hover!.Contents.Value);
        // The port's declaration, not the instance's: direction + width + name.
        Assert.Contains("AAA", value);
        Assert.Contains("input", value);
        Assert.Contains("[7:0]", value);
    }

    /// <summary>
    /// The connected expression still resolves to its own declaration: the
    /// named-port rule must not capture the other side of the connection.
    /// </summary>
    [Fact]
    public void Hover_NamedPortConnection_ExpressionStillResolvesToItsOwnSignal()
    {
        InMemorySystemVerilogCore core = new InMemorySystemVerilogCore();
        LspHandler handler = new LspHandler(core);
        string text =
            "module MOD(input logic [7:0] AAA);\n"
            + "endmodule\n"
            + "module top;\n"
            + "  logic [3:0] BBB;\n"
            + "  MOD u_mod(.AAA (BBB));\n"
            + "endmodule\n";
        SendNotification(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = "file:///namedexpr.sv", text }
        });

        int index = text.LastIndexOf("BBB", StringComparison.Ordinal) + 1;
        Hover? hover = SendRequest(handler, "textDocument/hover", new
        {
            textDocument = new { uri = "file:///namedexpr.sv" },
            position = PositionAt(text, index),
        }) as Hover;

        Assert.NotNull(hover);
        // BBB is 4 bits wide here; the port AAA is 8. Describing the port would
        // report [7:0], so the packed range in the label tells the two apart.
        //
        // The popup has more than one paragraph now: the FIRST one is the
        // element's own declaration, and the argument hint ("input [7:0] AAA",
        // the port being connected) follows it. That hint is expected - the
        // caret is inside the instantiation's connection list - so the
        // assertion is on the first paragraph rather than on the whole popup.
        string[] paragraphs = PlainText(hover!.Contents.Value)
            .Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.NotEmpty(paragraphs);
        Assert.Contains("BBB", paragraphs[0]);
        Assert.Contains("[3:0]", paragraphs[0]);
        Assert.DoesNotContain("[7:0]", paragraphs[0]);
    }

    /// <summary>
    /// The hover label is always inline HTML carrying the parser's palette.
    /// </summary>
    /// <remarks>
    /// There used to be a second form - a fenced code block whose colours a
    /// generated TextMate grammar re-derived from the text - selectable with a
    /// setting. It is gone: the grammar could not tell a net from a register
    /// (the same word is either, depending on what the parser resolved), so it
    /// guessed some port names, and the HTML form is exact for every run.
    /// </remarks>
    [Fact]
    public void Hover_LabelIsInlineHtml()
    {
        InMemorySystemVerilogCore core = new InMemorySystemVerilogCore();
        LspHandler handler = new LspHandler(core);
        string text =
            "module MOD(input logic [7:0] AAA);\n"
            + "endmodule\n"
            + "module top;\n"
            + "  logic [7:0] x;\n"
            + "  MOD u_mod(.AAA(x));\n"
            + "endmodule\n";
        SendNotification(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = "file:///form.sv", text }
        });

        int index = text.IndexOf(".AAA", StringComparison.Ordinal) + 2;
        Hover? hover = SendRequest(handler, "textDocument/hover", new
        {
            textDocument = new { uri = "file:///form.sv" },
            position = PositionAt(text, index),
        }) as Hover;

        Assert.NotNull(hover);
        Assert.Contains("<span style=\"color:", hover!.Contents.Value);
        Assert.Contains("AAA", hover.Contents.Value);
    }

    /// <summary>
    /// The inline HTML form must colour the port name with the palette colour
    /// the parser recorded, which the fenced form cannot express.
    /// </summary>
    [Fact]
    public void Hover_HtmlForm_ColoursThePortNameFromThePalette()
    {
        InMemorySystemVerilogCore core = new InMemorySystemVerilogCore();
        LspHandler handler = new LspHandler(core);
        string text =
            "module MOD(input logic [7:0] AAA);\n"
            + "endmodule\n"
            + "module top;\n"
            + "  logic [7:0] x;\n"
            + "  MOD u_mod(.AAA(x));\n"
            + "endmodule\n";
        SendNotification(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = "file:///html.sv", text }
        });

        int index = text.IndexOf(".AAA", StringComparison.Ordinal) + 2;
        Hover? hover = SendRequest(handler, "textDocument/hover", new
        {
            textDocument = new { uri = "file:///html.sv" },
            position = PositionAt(text, index),
        }) as Hover;

        Assert.NotNull(hover);
        string value = hover!.Contents.Value;
        // Keyword for the direction, Net for the port name - straight from
        // VerilogColorPalette, not re-derived from the text.
        Assert.Contains("color:#569CD6", value);
        Assert.Contains("color:#FFC8C8", value);
        Assert.Contains(">AAA<", value);
    }

    /// <summary>
    /// The inline HTML form must HTML-encode every text run.
    /// </summary>
    /// <remarks>
    /// A hover label contains file content (signal names, comments). Inline
    /// colours need the host to mark the markdown trusted, so a raw <c>&lt;</c>
    /// would let a crafted source file inject markup. The <c>style</c> value is
    /// palette-derived and never user text.
    /// </remarks>
    [Fact]
    public void Hover_HtmlForm_EncodesFileContent()
    {
        SystemVerilogCore.Documents.VerilogLabel label = new();
        label.AppendText("input ", SystemVerilogCore.Documents.VerilogColorType.Keyword);
        label.AppendText("<img src=x onerror=alert(1)>",
            SystemVerilogCore.Documents.VerilogColorType.Net);
        label.AppendText(" & \"q\" 's'",
            SystemVerilogCore.Documents.VerilogColorType.Comment);

        string? html = SystemVerilogCore.Documents.VerilogLabelHtml.ToHtml(label);

        Assert.NotNull(html);
        // No raw markup survives: the tag is text inside its span.
        Assert.DoesNotContain("<img", html);
        Assert.Contains("&lt;img src=x onerror=alert(1)&gt;", html);
        Assert.Contains("&amp;", html);
        Assert.Contains("&quot;", html);
        Assert.Contains("&#39;", html);
        // The colours still wrap it, so nothing was dropped.
        Assert.Contains("color:#FFC8C8", html);
    }

    /// <summary>
    /// The inline HTML must carry no carriage return.
    /// </summary>
    /// <remarks>
    /// A label run can end with CRLF (Net.AppendLabel appends one). A raw CR in
    /// the markdown makes VS Code treat the block as literal text, so the spans
    /// render without colour - which looked like the sanitizer rejecting them.
    /// The parser emits CRLF and the markdown parser wants LF.
    /// </remarks>
    [Fact]
    public void Hover_HtmlForm_HasNoCarriageReturns()
    {
        SystemVerilogCore.Documents.VerilogLabel label = new();
        label.AppendText("wire", SystemVerilogCore.Documents.VerilogColorType.Keyword);
        label.AppendText(" ");
        label.AppendText("DATA_I", SystemVerilogCore.Documents.VerilogColorType.Net);
        label.AppendText("\r\n", SystemVerilogCore.Documents.VerilogColorType.Normal);

        string? html = SystemVerilogCore.Documents.VerilogLabelHtml.ToHtml(label);

        Assert.NotNull(html);
        Assert.DoesNotContain("\r", html);
        // The style value is terminated with a semicolon, exactly as the
        // working example in microsoft/vscode#121497 writes it.
        Assert.Contains("color:#FFC8C8;", html);
        // No wrapper element: a bare run of spans is what renders coloured.
        Assert.StartsWith("<span style=", html);
    }

    /// <summary>
    /// Only the HTML form is detected as markup; a fenced block is not, so it
    /// never gets supportHtml. (The host also leaves isTrusted false: supportHtml
    /// alone keeps the colours.)
    /// </summary>
    [Fact]
    public void HoverHtml_IsDetectedFromTheMarkupOnly()
    {
        // The detection keys on a coloured span, which is the only styling the
        // sanitizer keeps (microsoft/vscode#121497). A wrapper style attribute
        // is not emitted at all: unsupported properties made it suspect.
        Assert.True(SystemVerilogCore.Documents.VerilogLabelHtml.ContainsMarkup(
            "<span style=\"color:#FF0000;\">x</span>"));
        Assert.False(SystemVerilogCore.Documents.VerilogLabelHtml.ContainsMarkup(
            "```systemverilog-hover\ninput AAA\n```"));
        Assert.False(SystemVerilogCore.Documents.VerilogLabelHtml.ContainsMarkup(null));
    }

    [Fact]
    public void Hover_OffSymbol_ReturnsNull()
    {
        InMemorySystemVerilogCore core = new InMemorySystemVerilogCore();
        LspHandler handler = new LspHandler(core);
        SendNotification(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = "file:///foo.sv", text = "module bar; endmodule" }
        });

        object? result = SendRequest(handler, "textDocument/hover", new
        {
            textDocument = new { uri = "file:///foo.sv" },
            position = new { line = 0, character = 0 }
        });

        Assert.Null(result);
    }

    [Fact]
    public void MultipleFiles_ProjectEnumerateAll()
    {
        InMemorySystemVerilogCore core = new InMemorySystemVerilogCore();
        LspHandler handler = new LspHandler(core);
        SendNotification(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = "file:///a.sv", text = "// a" }
        });
        SendNotification(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = "file:///b.sv", text = "// b" }
        });
        SendNotification(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = "file:///c.sv", text = "// c" }
        });

        ISystemVerilogProject project = core.GetOrCreateProjectPublic("default");
        Assert.Equal(3, project.Files.Count);
    }

    [Fact]
    public void Reopen_OverwritesText()
    {
        InMemorySystemVerilogCore core = new InMemorySystemVerilogCore();
        LspHandler handler = new LspHandler(core);
        SendNotification(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = "file:///a.sv", text = "old" }
        });
        SendNotification(handler, "textDocument/didOpen", new
        {
            textDocument = new { uri = "file:///a.sv", text = "new" }
        });

        ISystemVerilogProject project = core.GetOrCreateProjectPublic("default");
        ISystemVerilogFile file = project.FindFile("file:///a.sv")!;
        Assert.Equal("new", file.CodeDocument.GetText());
    }

    [Fact]
    public void SymbolKind_SerializesCorrectly()
    {
        // Cross-check that the JSON shape we expect from the LSP client
        // matches what the server emits. The numbers are defined by the
        // LSP spec.
        Assert.Equal(2, (int)SymbolKind.Module);
        Assert.Equal(3, (int)SymbolKind.Namespace);
        Assert.Equal(7, (int)SymbolKind.Property);
    }

    /// <summary>
    /// Sends an LSP notification (no response) by JSON-round-tripping
    /// the parameter shape the client would send.
    /// </summary>
    private static void SendNotification(LspHandler handler, string method, object parameters)
    {
        string json = SerializeParams(parameters);
        using JsonDocument doc = JsonDocument.Parse(json);
        bool handled = handler.TryHandleNotification(method, doc.RootElement, default);
        Assert.True(handled, $"notification {method} was not handled");
    }

    /// <summary>
    /// Sends an LSP request and returns the result the handler produced.
    /// </summary>
    private static object? SendRequest(LspHandler handler, string method, object parameters)
    {
        string json = SerializeParams(parameters);
        using JsonDocument doc = JsonDocument.Parse(json);
        bool handled = handler.TryHandleRequest(method, doc.RootElement, default, out object? result);
        Assert.True(handled, $"request {method} was not handled");
        return result;
    }

    private static string SerializeParams(object value)
    {
        return JsonSerializer.Serialize(value, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
    }

    private sealed class DefinitionTestSymbol : ISystemVerilogNamedElement
    {
        public DefinitionTestSymbol(string name, SystemVerilogNamedElementKind kind, SystemVerilogRange range)
        {
            Name = name;
            Kind = kind;
            DefinitionRange = range;
        }

        public string Name { get; }
        public SystemVerilogNamedElementKind Kind { get; }
        public SystemVerilogRange? DefinitionRange { get; }
        public ISystemVerilogBuildingBlock? Owner => null;
        public ISystemVerilogFile? File => null;
    }
}
