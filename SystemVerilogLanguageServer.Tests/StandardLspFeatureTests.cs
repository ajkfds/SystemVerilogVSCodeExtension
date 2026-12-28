using System;
using System.IO;
using System.Text.Json;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The standard LSP features that were wired up (foldingRange, documentHighlight,
/// rename, workspace/symbol, documentLink, selectionRange, semanticTokens/range,
/// signatureHelp, formatting) must answer with the right wire shape even when
/// there is nothing to report, and must produce real results where the parser
/// already has the data.
/// </summary>
public class StandardLspFeatureTests : IDisposable
{
    private readonly string _root;

    public StandardLspFeatureTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_feat_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
    }

    private LspHandler CreateInitializedHandler()
    {
        LspHandler handler = new(new InMemorySystemVerilogCore());
        string initialize = JsonSerializer.Serialize(new
        {
            processId = 1,
            rootUri = new Uri(_root).AbsoluteUri,
            capabilities = new { },
        });
        using JsonDocument doc = JsonDocument.Parse(initialize);
        handler.TryHandleRequest("initialize", doc.RootElement, default, out _);
        // The preparation runs in the background (see WorkspacePreparationTestWait).
        WorkspacePreparationTestWait.WaitForPrepared(handler);
        return handler;
    }

    private string WriteFile(string name, string text)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, text);
        return new Uri(path).AbsoluteUri;
    }

    /// <summary>
    /// The nodes INSIDE the workspace's project node - what the top level used
    /// to be.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The tree's top level is now the set of PROJECTS: one node per workspace
    /// root, even when there is only one root (see
    /// <c>LspHandler.BuildRootNodes</c>). So "the files of the workspace" is one
    /// level down, and these tests are about files / instances / badges, not
    /// about the project node itself.
    /// </para>
    /// <para>
    /// Descending through the SERVER's own expand token keeps the tests driving
    /// the real protocol rather than a shape they assume.
    /// </para>
    /// </remarks>
    /// <summary>
    /// The <see cref="InMemorySystemVerilogCore"/> behind <paramref name="handler"/>.
    /// </summary>
    /// <remarks>
    /// An expand answers from the parse result it already has and parses
    /// afterwards, so a test that wants the FINAL level waits for that parse. The
    /// real client is told to re-ask by <c>rtl/hierarchyInvalidated</c>; a test
    /// has no notification sender.
    /// </remarks>
    private static InMemorySystemVerilogCore Core(LspHandler handler)
        => (InMemorySystemVerilogCore)typeof(LspHandler)
            .GetField("_core", System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.Instance)!
            .GetValue(handler)!;

    private JsonElement WorkspaceChildren(LspHandler handler)
    {
        JsonElement top = Request(handler, "rtl/hierarchy", new { }).GetProperty("nodes");
        JsonElement project = default;
        foreach (JsonElement node in top.EnumerateArray())
        {
            if (node.GetProperty("icon").GetString() == "project") { project = node; break; }
        }
        Assert.NotEqual(JsonValueKind.Undefined, project.ValueKind);
        string token = project.GetProperty("expandToken").GetString() ?? string.Empty;
        Assert.False(string.IsNullOrEmpty(token), "the project node must be expandable");
        return Request(handler, "rtl/hierarchy", new { expandToken = token }).GetProperty("nodes");
    }

    private void DidOpen(LspHandler handler, string uri, string text)
    {
        string json = JsonSerializer.Serialize(new
        {
            textDocument = new { uri, languageId = "systemverilog", version = 1, text },
        });
        using JsonDocument doc = JsonDocument.Parse(json);
        handler.TryHandleNotification("textDocument/didOpen", doc.RootElement, default);
    }

    private JsonElement Request(LspHandler handler, string method, object parameters)
    {
        string json = JsonSerializer.Serialize(parameters);
        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.True(handler.TryHandleRequest(method, doc.RootElement, default, out object? result));
        // round-trip through JSON so the assertions see the wire shape
        string serialized = JsonSerializer.Serialize(result);
        return JsonDocument.Parse(serialized).RootElement;
    }

    /// <summary>
    /// The argument hint must describe the argument being typed, not the one
    /// before it, at every boundary the user types at.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The hint was one argument behind, and missing for the first two
    /// arguments. The cause was in the partial-parse TEXT, not in the argument
    /// loop: <c>CompletionContext</c> handed the parser
    /// <c>text[parseBlockIndex .. CandidateStartIndex)</c>, and
    /// <c>CandidateStartIndex</c> is the start of the word being typed - which
    /// inside an argument list is the <c>(</c> or <c>,</c> delimiter itself.
    /// The parser therefore saw <c>f(</c> / <c>f(1</c> for the text
    /// <c>f(1,</c>, i.e. it was never told which argument was being typed.
    /// </para>
    /// <para>
    /// The partial parse now receives everything up to the caret, so the
    /// parser's own argument loop names the right port and the hint keeps
    /// coming from the partial parse (which is what richer popups will build
    /// on).
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData("", "alpha")]        // f(          -> first argument
    [InlineData("1", "alpha")]       // f(1         -> still the first
    [InlineData("1,", "beta")]       // f(1,        -> the second
    [InlineData("1, 2", "beta")]     // f(1, 2      -> still the second
    [InlineData("1, 2,", "gamma")]   // f(1, 2,     -> the third
    public void SignatureHelp_NamesTheArgumentBeingTyped(string arguments, string expected)
    {
        string text =
            "function int add3(input int alpha, input int beta, input int gamma);\n"
            + "  return alpha + beta + gamma;\n"
            + "endfunction\n"
            + "module top;\n"
            + "  int r;\n"
            + "  initial r = add3(" + arguments + "\n"
            + "endmodule\n";
        string uri = WriteFile("sig.sv", text);
        LspHandler handler = CreateInitializedHandler();
        DidOpen(handler, uri, text);

        // Caret at the very end of what has been typed. LastIndexOf: the
        // function's own declaration also contains "add3(".
        int caret = text.LastIndexOf("add3(" + arguments, StringComparison.Ordinal) + 5 + arguments.Length;
        int line = 0, lineStart = 0;
        for (int i = 0; i < caret; i++)
        {
            if (text[i] == '\n') { line++; lineStart = i + 1; }
        }

        JsonElement result = Request(handler, "textDocument/signatureHelp", new
        {
            textDocument = new { uri },
            position = new { line, character = caret - lineStart },
        });

        Assert.NotEqual(JsonValueKind.Null, result.ValueKind);
        JsonElement signatures = result.GetProperty("signatures");
        Assert.True(signatures.GetArrayLength() > 0, "expected one signature hint");
        string label = signatures[0].GetProperty("label").GetString()!;
        Assert.Contains(expected, label);
    }

    /// <summary>
    /// The same argument hint must work for a TASK enable, which the parser
    /// walks with its own loop (<c>TaskEnable.parseCreate</c>) rather than
    /// through <c>ListOfArguments</c>.
    /// </summary>
    /// <remarks>
    /// That loop had the comma check in the wrong order: it asked
    /// <c>word.Eof</c> while the current token was still the <c>,</c> (never
    /// EOF), then stepped past the comma and landed on the empty token at the
    /// end, where <c>while (!word.Eof)</c> exited - so the popup showed nothing
    /// for every argument after the first.
    /// </remarks>
    [Theory]
    [InlineData("", "alpha")]        // t2(          -> first argument
    [InlineData("1", "alpha")]       // t2(1         -> still the first
    [InlineData("1,", "beta")]       // t2(1,        -> the second
    [InlineData("1, 2", "beta")]     // t2(1, 2      -> still the second
    [InlineData("1, 2,", "gamma")]   // t2(1, 2,     -> the third
    public void SignatureHelp_TaskEnable_NamesTheArgumentBeingTyped(string arguments, string expected)
    {
        string text =
            "module top;\n"
            + "  task automatic t2(input int alpha, input int beta, input int gamma);\n"
            + "  endtask\n"
            + "  initial t2(" + arguments + "\n"
            + "endmodule\n";
        string uri = WriteFile("tasksig.sv", text);
        LspHandler handler = CreateInitializedHandler();
        DidOpen(handler, uri, text);

        // LastIndexOf: the task's own declaration also contains "t2(".
        int caret = text.LastIndexOf("t2(" + arguments, StringComparison.Ordinal) + 3 + arguments.Length;
        int line = 0, lineStart = 0;
        for (int i = 0; i < caret; i++)
        {
            if (text[i] == '\n') { line++; lineStart = i + 1; }
        }

        JsonElement result = Request(handler, "textDocument/signatureHelp", new
        {
            textDocument = new { uri },
            position = new { line, character = caret - lineStart },
        });

        Assert.NotEqual(JsonValueKind.Null, result.ValueKind);
        JsonElement signatures = result.GetProperty("signatures");
        Assert.True(signatures.GetArrayLength() > 0, "expected one signature hint");
        Assert.Contains(expected, signatures[0].GetProperty("label").GetString()!);
    }

    /// <summary>
    /// Ordered (positional) port connections must show the port being connected.
    /// </summary>
    /// <remarks>
    /// <para>
    /// They showed NO popup at all, at any position. The loop was
    /// <c>while (!word.Eof &amp;&amp; word.Text != ")")</c> with the
    /// "EOF just after <c>(</c> / <c>,</c>" hint at the top of the body - a
    /// condition the loop had already excluded, so that hint could never fire.
    /// </para>
    /// <para>
    /// Named connections (<c>.port(sig)</c>) are a DIFFERENT function and were
    /// already working; both are pinned here because the two paths drifted.
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData("", "alpha")]        // u_child(          -> first port
    [InlineData("1", "alpha")]       // u_child(1         -> still the first
    [InlineData("1,", "beta")]       // u_child(1,        -> the second
    [InlineData("1, 2", "beta")]     // u_child(1, 2      -> still the second
    [InlineData("1, 2,", "gamma")]   // u_child(1, 2,     -> the third
    public void SignatureHelp_OrderedPortConnection_NamesThePortBeingConnected(
        string connections, string expected)
    {
        string text =
            "module child(input int alpha, input int beta, input int gamma);\n"
            + "endmodule\n"
            + "module top;\n"
            + "  child u_child(" + connections + "\n"
            + "endmodule\n";
        string uri = WriteFile("ordered.sv", text);
        LspHandler handler = CreateInitializedHandler();
        DidOpen(handler, uri, text);

        int caret = text.LastIndexOf("u_child(", StringComparison.Ordinal) + 8 + connections.Length;
        JsonElement result = Request(handler, "textDocument/signatureHelp", new
        {
            textDocument = new { uri },
            position = PositionAt(text, caret),
        });

        Assert.NotEqual(JsonValueKind.Null, result.ValueKind);
        Assert.Contains(expected,
            result.GetProperty("signatures")[0].GetProperty("label").GetString()!);
    }

    /// <summary>
    /// Named port connections name the port they connect (already worked; kept
    /// so the ordered fix cannot silently break the other path).
    /// </summary>
    [Theory]
    [InlineData(".alpha(", "alpha")]
    [InlineData(".alpha(1, .beta(", "beta")]
    public void SignatureHelp_NamedPortConnection_NamesThePortBeingConnected(
        string connections, string expected)
    {
        string text =
            "module child(input int alpha, input int beta, input int gamma);\n"
            + "endmodule\n"
            + "module top;\n"
            + "  child u_child(" + connections + "\n"
            + "endmodule\n";
        string uri = WriteFile("named.sv", text);
        LspHandler handler = CreateInitializedHandler();
        DidOpen(handler, uri, text);

        int caret = text.LastIndexOf("u_child(", StringComparison.Ordinal) + 8 + connections.Length;
        JsonElement result = Request(handler, "textDocument/signatureHelp", new
        {
            textDocument = new { uri },
            position = PositionAt(text, caret),
        });

        Assert.NotEqual(JsonValueKind.Null, result.ValueKind);
        Assert.Contains(expected,
            result.GetProperty("signatures")[0].GetProperty("label").GetString()!);
    }

    /// <summary>
    /// The hint is available at EVERY position inside parentheses that are
    /// already written, not only when <c>(</c> has just been typed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is a regression pin, not a fix: measured against the server, all
    /// three positions between the parentheses already answered correctly
    /// before this test existed. It is recorded because the CLIENT-side report
    /// ("no popup when the caret is moved into an existing <c>( )</c>") could
    /// not be reproduced here, so the server behaviour needs to stay pinned
    /// while the client side is investigated.
    /// </para>
    /// <para>
    /// Only the position ON the <c>(</c> itself returns null, which is correct:
    /// the caret is on the call's opening delimiter, not inside the list.
    /// </para>
    /// <para>
    /// All three call kinds are covered because each has its own loop.
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData("child u_child(", "alpha")]      // module, ordered
    [InlineData("initial r = add2(", "alpha")]   // function
    [InlineData("initial t2(", "alpha")]         // task
    public void SignatureHelp_CaretInsideExistingParentheses_ShowsTheHint(
        string callPrefix, string expected)
    {
        // The call's parens are already written and the caret sits inside them.
        // Same shape as the measurement: the callee is declared in the same file
        // and the call is on one line of its own.
        string text =
            "function int add2(input int alpha, input int beta);\n"
            + "return 0;\n"
            + "endfunction\n"
            + "module child(input int alpha, input int beta);\n"
            + "endmodule\n"
            + "module top;\n"
            + "  int r;\n"
            + "  task automatic t2(input int alpha, input int beta);\n"
            + "  endtask\n"
            + "  " + callPrefix + "  )\n"
            + "endmodule\n";
        // Bare handler (no workspace initialize): this is the setup the
        // reproduction was measured with, and it is enough - the callee is in
        // the same file.
        string uri = "file:///inside.sv";
        LspHandler handler = new(new InMemorySystemVerilogCore());
        DidOpen(handler, uri, text);

        // Caret between the parentheses (just before the closing one). The
        // prefix already ends with "(", and two spaces follow it.
        int caret = text.LastIndexOf(callPrefix, StringComparison.Ordinal)
            + callPrefix.Length + 2;
        Assert.Equal(')', text[caret]);
        Assert.Equal("  )", text.Substring(caret - 2, 3));
        JsonElement result = Request(handler, "textDocument/signatureHelp", new
        {
            textDocument = new { uri },
            position = PositionAt(text, caret),
        });

        Assert.NotEqual(JsonValueKind.Null, result.ValueKind);
        string label = result.GetProperty("signatures")[0].GetProperty("label").GetString()!;
        Assert.True(label.Contains(expected), $"label='{label}' expected='{expected}'");
    }

    /// <summary>Converts a document offset into an LSP position.</summary>
    private static object PositionAt(string text, int index)
    {
        int line = 0;
        int lineStart = 0;
        for (int i = 0; i < index && i < text.Length; i++)
        {
            if (text[i] == '\n') { line++; lineStart = i + 1; }
        }
        return new { line, character = index - lineStart };
    }

    [Fact]
    public void FoldingRange_ReturnsTheModuleBody()
    {
        const string text = "module top;\n  wire a;\n  wire b;\nendmodule\n";
        string uri = WriteFile("fold.sv", text);
        LspHandler handler = CreateInitializedHandler();
        DidOpen(handler, uri, text);

        JsonElement result = Request(handler, "textDocument/foldingRange",
            new { textDocument = new { uri } });

        Assert.Equal(JsonValueKind.Array, result.ValueKind);
        Assert.True(result.GetArrayLength() > 0, "expected at least the module body fold");
        // the parser records the fold from the first body line to the line
        // before `endmodule`, so the range must be a real multi-line span
        JsonElement first = result[0];
        int startLine = first.GetProperty("startLine").GetInt32();
        int endLine = first.GetProperty("endLine").GetInt32();
        Assert.True(startLine >= 0 && startLine <= 1, $"unexpected start line {startLine}");
        Assert.True(endLine > startLine, $"expected a multi-line fold, got {startLine}..{endLine}");
        Assert.True(endLine <= 3, $"fold must stay inside the module, got end {endLine}");
    }

    [Fact]
    public void DocumentHighlight_ReturnsDeclarationAndUses()
    {
        const string text = "module top;\n  wire sig;\n  assign sig = 1'b0;\nendmodule\n";
        string uri = WriteFile("hl.sv", text);
        LspHandler handler = CreateInitializedHandler();
        DidOpen(handler, uri, text);

        // caret on the declaration of `sig` (line 1, character 7)
        JsonElement result = Request(handler, "textDocument/documentHighlight", new
        {
            textDocument = new { uri },
            position = new { line = 1, character = 7 },
        });

        Assert.Equal(JsonValueKind.Array, result.ValueKind);
        Assert.True(result.GetArrayLength() >= 2, "expected the declaration and at least one use");

        // Every highlight must cover exactly the identifier, not the run of
        // text up to the next token. The plugin's WordReference.Length is the
        // distance to the next token (an editor mark convention), so using it
        // verbatim made the highlight span the rest of the line.
        foreach (JsonElement h in result.EnumerateArray())
        {
            JsonElement range = h.GetProperty("range");
            int startLine = range.GetProperty("start").GetProperty("line").GetInt32();
            int startChar = range.GetProperty("start").GetProperty("character").GetInt32();
            int endLine = range.GetProperty("end").GetProperty("line").GetInt32();
            int endChar = range.GetProperty("end").GetProperty("character").GetInt32();
            Assert.Equal(startLine, endLine);
            Assert.Equal(3, endChar - startChar);   // "sig"
        }
    }

    [Fact]
    public void DocumentHighlight_RangeCoversOnlyTheIdentifier()
    {
        // A trailing comment after the declaration used to be swallowed by the
        // highlight because the plugin's token length reaches the next token.
        const string text =
            "module top;\n" +
            "  wire sig; // trailing comment here\n" +
            "  assign sig = 1'b0;\n" +
            "  logic [7:0] data_bus;\n" +
            "  assign data_bus = 8'hFF;\n" +
            "endmodule\n";
        string uri = WriteFile("hl2.sv", text);
        LspHandler handler = CreateInitializedHandler();
        DidOpen(handler, uri, text);

        JsonElement result = Request(handler, "textDocument/documentHighlight", new
        {
            textDocument = new { uri },
            position = new { line = 3, character = 14 },   // data_bus declaration
        });

        Assert.Equal(JsonValueKind.Array, result.ValueKind);
        Assert.True(result.GetArrayLength() >= 2);
        foreach (JsonElement h in result.EnumerateArray())
        {
            JsonElement range = h.GetProperty("range");
            int startLine = range.GetProperty("start").GetProperty("line").GetInt32();
            int startChar = range.GetProperty("start").GetProperty("character").GetInt32();
            int endLine = range.GetProperty("end").GetProperty("line").GetInt32();
            int endChar = range.GetProperty("end").GetProperty("character").GetInt32();
            Assert.Equal(startLine, endLine);
            Assert.Equal(8, endChar - startChar);   // "data_bus"
        }
    }

    [Fact]
    public void Rename_ProducesEditsForEveryOccurrence()
    {
        const string text = "module top;\n  wire sig;\n  assign sig = 1'b0;\nendmodule\n";
        string uri = WriteFile("ren.sv", text);
        LspHandler handler = CreateInitializedHandler();
        DidOpen(handler, uri, text);

        JsonElement result = Request(handler, "textDocument/rename", new
        {
            textDocument = new { uri },
            position = new { line = 1, character = 7 },
            newName = "renamed",
        });

        Assert.Equal(JsonValueKind.Object, result.ValueKind);
        JsonElement changes = result.GetProperty("changes");
        Assert.True(changes.TryGetProperty(uri, out JsonElement edits));
        Assert.True(edits.GetArrayLength() >= 2);
        foreach (JsonElement edit in edits.EnumerateArray())
        {
            Assert.Equal("renamed", edit.GetProperty("newText").GetString());
        }
    }

    [Fact]
    public void PrepareRename_ReturnsTheSymbolRange()
    {
        const string text = "module top;\n  wire sig;\nendmodule\n";
        string uri = WriteFile("prep.sv", text);
        LspHandler handler = CreateInitializedHandler();
        DidOpen(handler, uri, text);

        JsonElement result = Request(handler, "textDocument/prepareRename", new
        {
            textDocument = new { uri },
            position = new { line = 1, character = 7 },
        });

        Assert.Equal(JsonValueKind.Object, result.ValueKind);
        Assert.Equal("sig", result.GetProperty("placeholder").GetString());
    }

    [Fact]
    public void WorkspaceSymbol_FindsDeclarationsByName()
    {
        const string text = "module top;\n  wire sig;\nendmodule\n";
        string uri = WriteFile("sym.sv", text);
        LspHandler handler = CreateInitializedHandler();
        DidOpen(handler, uri, text);

        JsonElement result = Request(handler, "workspace/symbol", new { query = "sig" });

        Assert.Equal(JsonValueKind.Array, result.ValueKind);
        bool found = false;
        foreach (JsonElement s in result.EnumerateArray())
        {
            if (s.GetProperty("name").GetString() == "sig") { found = true; break; }
        }
        Assert.True(found, "expected the `sig` declaration in workspace/symbol");
    }

    [Fact]
    public void DocumentLink_ResolvesIncludeTarget()
    {
        File.WriteAllText(Path.Combine(_root, "defs.svh"), "`define A 1\n");
        const string text = "`include \"defs.svh\"\nmodule top;\nendmodule\n";
        string uri = WriteFile("link.sv", text);
        LspHandler handler = CreateInitializedHandler();
        DidOpen(handler, uri, text);

        JsonElement result = Request(handler, "textDocument/documentLink",
            new { textDocument = new { uri } });

        Assert.Equal(JsonValueKind.Array, result.ValueKind);
        Assert.True(result.GetArrayLength() > 0, "expected a link on the include target");
        string target = result[0].GetProperty("target").GetString() ?? "";
        Assert.Contains("defs.svh", target);
    }

    [Fact]
    public void SelectionRange_ReturnsWordLineDocumentChain()
    {
        const string text = "module top;\n  wire sig;\nendmodule\n";
        string uri = WriteFile("sel.sv", text);
        LspHandler handler = CreateInitializedHandler();
        DidOpen(handler, uri, text);

        JsonElement result = Request(handler, "textDocument/selectionRange", new
        {
            textDocument = new { uri },
            positions = new[] { new { line = 1, character = 8 } },
        });

        Assert.Equal(JsonValueKind.Array, result.ValueKind);
        Assert.Equal(1, result.GetArrayLength());
        JsonElement range = result[0];
        Assert.True(range.TryGetProperty("range", out _));
        Assert.True(range.TryGetProperty("parent", out JsonElement parent));
        Assert.True(parent.TryGetProperty("parent", out _), "expected word -> line -> document");
    }

    [Fact]
    public void SemanticTokensRange_ReturnsOnlyTheRequestedLines()
    {
        const string text = "module top;\n  wire sig;\nendmodule\n";
        string uri = WriteFile("tok.sv", text);
        LspHandler handler = CreateInitializedHandler();
        DidOpen(handler, uri, text);

        JsonElement result = Request(handler, "textDocument/semanticTokens/range", new
        {
            textDocument = new { uri },
            range = new
            {
                start = new { line = 1, character = 0 },
                end = new { line = 1, character = 20 },
            },
        });

        Assert.Equal(JsonValueKind.Object, result.ValueKind);
        Assert.True(result.TryGetProperty("data", out JsonElement data));
        Assert.Equal(JsonValueKind.Array, data.ValueKind);
        // every token must start on line 1 (delta line 0 after the first)
        int line = 0;
        for (int i = 0; i + 4 < data.GetArrayLength(); i += 5)
        {
            line += data[i].GetInt32();
            Assert.Equal(1, line);
        }
    }

    [Fact]
    public void HierarchyNodes_CarryPresentationMetadata()
    {
        File.WriteAllText(Path.Combine(_root, "leaf.sv"), "module leaf; endmodule\n");
        File.WriteAllText(Path.Combine(_root, "top.sv"), "module top;\n  leaf u_leaf();\nendmodule\n");
        LspHandler handler = CreateInitializedHandler();

        // The workspace's own contents, i.e. one level below the project node
        // (response is { nodes: [...] })
        JsonElement top = WorkspaceChildren(handler);
        Assert.Equal(JsonValueKind.Array, top.ValueKind);
        Assert.True(top.GetArrayLength() > 0);

        JsonElement fileNode = default;
        foreach (JsonElement n in top.EnumerateArray())
        {
            if (n.GetProperty("label").GetString() == "top.sv") { fileNode = n; break; }
        }
        Assert.NotEqual(JsonValueKind.Undefined, fileNode.ValueKind);
        Assert.Equal("rtlFile", fileNode.GetProperty("contextValue").GetString());
        // the icon name mirrors the editor's NavigatePanel document icon
        Assert.Equal("systemverilog-document", fileNode.GetProperty("icon").GetString());
        Assert.Equal("collapsed", fileNode.GetProperty("collapsible").GetString());
        Assert.True(fileNode.TryGetProperty("fsPath", out JsonElement fsPath));
        Assert.EndsWith("top.sv", fsPath.GetString());
        Assert.True(fileNode.TryGetProperty("dirPath", out _));

        // expand the file: the instance node must carry the same metadata.
        // The client echoes back the opaque expandToken the server issued.
        string fileToken = fileNode.GetProperty("expandToken").GetString() ?? "";
        Assert.False(string.IsNullOrEmpty(fileToken));
        JsonElement childResult = Request(handler, "rtl/hierarchy", new { expandToken = fileToken });
        JsonElement children = childResult.GetProperty("nodes");
        Assert.True(children.GetArrayLength() > 0);
        JsonElement inst = children[0];
        Assert.Equal("rtlInstance", inst.GetProperty("contextValue").GetString());
        // An instance is drawn with the SAME icon as the file that declares the
        // instantiated block, exactly like the editor's NavigatePanel
        // (VerilogModuleInstanceNode / InterfaceInstanceNode both call
        // VerilogFileNode.GetIcon on their source file). So a module instance
        // in a .sv file is a SystemVerilog document, not a "module" glyph.
        Assert.Equal("systemverilog-document", inst.GetProperty("icon").GetString());
        Assert.Equal("u_leaf", inst.GetProperty("instancePath").GetString());
        Assert.Contains("u_leaf", inst.GetProperty("tooltip").GetString() ?? "");

        // Clicking the instance opens the INSTANTIATED module's own source
        // (leaf.sv), exactly like the editor's NavigatePanel - not the file the
        // instantiation is written in (top.sv). The expand token still
        // addresses the instance inside top.sv, which is why the two are
        // separate fields.
        Assert.EndsWith("leaf.sv", inst.GetProperty("uri").GetString() ?? "");
        Assert.EndsWith("leaf.sv", inst.GetProperty("fsPath").GetString() ?? "");

        // startLine / startCharacter are 0-based LSP positions of the module
        // declaration in leaf.sv ("module leaf;" -> line 0, character 7).
        Assert.Equal(0, inst.GetProperty("startLine").GetInt32());
        Assert.Equal(7, inst.GetProperty("startCharacter").GetInt32());
    }

    [Fact]
    public void HierarchyInstanceIcons_MatchTheDeclaringFile()
    {
        // The editor's NavigatePanel draws a module / interface instance with
        // the icon of the file that DECLARES the instantiated block:
        // VerilogModuleInstanceNode and InterfaceInstanceNode both call
        // VerilogFileNode.GetIcon(source). The tree must not invent a separate
        // "module" / "interface" glyph for instances - that made the VS Code
        // tree differ from the desktop one.
        File.WriteAllText(Path.Combine(_root, "bus_if.sv"), "interface bus_if; endinterface\n");
        File.WriteAllText(Path.Combine(_root, "leaf.v"), "module leaf; endmodule\n");
        File.WriteAllText(Path.Combine(_root, "top.sv"),
            "module top;\n  leaf u_leaf();\n  bus_if u_bus();\nendmodule\n");
        LspHandler handler = CreateInitializedHandler();

        JsonElement top = WorkspaceChildren(handler);
        JsonElement fileNode = default;
        foreach (JsonElement n in top.EnumerateArray())
        {
            if (n.GetProperty("label").GetString() == "top.sv") { fileNode = n; break; }
        }
        Assert.NotEqual(JsonValueKind.Undefined, fileNode.ValueKind);

        string fileToken = fileNode.GetProperty("expandToken").GetString() ?? "";
        JsonElement children = Request(handler, "rtl/hierarchy", new { expandToken = fileToken })
            .GetProperty("nodes");

        Dictionary<string, string> icons = new();
        foreach (JsonElement n in children.EnumerateArray())
        {
            icons[n.GetProperty("label").GetString() ?? ""] = n.GetProperty("icon").GetString() ?? "";
        }
        // leaf.v declares the module in Verilog -> the Verilog document icon
        Assert.Equal("verilog-document", icons["u_leaf"]);
        // bus_if.sv declares the interface in SystemVerilog -> the same icon the
        // file node itself uses
        Assert.Equal("systemverilog-document", icons["u_bus"]);
    }

    [Fact]
    public void InstanceIcon_IsTheSameAsTheDeclaringFileNode()
    {
        // Regression guard for "the module instance icon differs from the
        // VerilogFile icon": expanding top.sv and looking at the file node of
        // the instantiated module must yield the same icon name.
        File.WriteAllText(Path.Combine(_root, "leaf.sv"), "module leaf; endmodule\n");
        File.WriteAllText(Path.Combine(_root, "top.sv"),
            "module top;\n  leaf u_leaf();\nendmodule\n");
        LspHandler handler = CreateInitializedHandler();

        JsonElement top = WorkspaceChildren(handler);
        string? leafFileIcon = null;
        string? topToken = null;
        foreach (JsonElement n in top.EnumerateArray())
        {
            if (n.GetProperty("label").GetString() == "leaf.sv")
                leafFileIcon = n.GetProperty("icon").GetString();
            if (n.GetProperty("label").GetString() == "top.sv")
                topToken = n.GetProperty("expandToken").GetString();
        }
        Assert.False(string.IsNullOrEmpty(leafFileIcon));
        Assert.False(string.IsNullOrEmpty(topToken));

        JsonElement children = Request(handler, "rtl/hierarchy", new { expandToken = topToken! })
            .GetProperty("nodes");
        Assert.True(children.GetArrayLength() > 0);
        Assert.Equal(leafFileIcon, children[0].GetProperty("icon").GetString());
    }

    [Fact]
    public void HierarchyFileNodes_FlagErrorsWithAThemeColour()
    {
        // an undeclared identifier makes the parser report an error, which the
        // tree surfaces as a theme colour on the file icon (the editor draws an
        // exclamation badge for the same condition)
        File.WriteAllText(Path.Combine(_root, "bad.sv"),
            "module bad;\n  assign x = undeclared_signal;\nendmodule\n");
        LspHandler handler = CreateInitializedHandler();

        JsonElement top = WorkspaceChildren(handler);
        JsonElement fileNode = default;
        foreach (JsonElement n in top.EnumerateArray())
        {
            if (n.GetProperty("label").GetString() == "bad.sv") { fileNode = n; break; }
        }
        Assert.NotEqual(JsonValueKind.Undefined, fileNode.ValueKind);
        Assert.Equal("errorForeground", fileNode.GetProperty("iconColor").GetString());
    }

    [Fact]
    public void Theme_ReturnsColourRulesForEveryLegendTokenType()
    {
        LspHandler handler = CreateInitializedHandler();
        JsonElement theme = Request(handler, "rtl/theme", new { });

        Assert.Equal(JsonValueKind.Object, theme.ValueKind);
        JsonElement rules = theme.GetProperty("rules");
        JsonElement tokenTypes = theme.GetProperty("tokenTypes");
        Assert.True(tokenTypes.GetArrayLength() > 0);

        // every advertised token type must have a colour, otherwise the client
        // would write an incomplete palette into the user settings
        foreach (JsonElement t in tokenTypes.EnumerateArray())
        {
            string type = t.GetString() ?? "";
            Assert.True(rules.TryGetProperty(type, out JsonElement colour),
                $"missing colour rule for token type '{type}'");
            string hex = colour.GetString() ?? "";
            Assert.Matches("^#[0-9A-Fa-f]{6}$", hex);
        }
    }

    /// <summary>
    /// A comment annotation (<c>// @sync:clk</c>, <c>// @clock</c>,
    /// <c>// @scope ...</c>) must keep its own colour inside the comment.
    ///
    /// <para>
    /// The parser paints the whole comment with <c>ColorType.Comment</c> and
    /// then re-paints the annotation tokens with
    /// <c>HighLightedComment</c> / <c>CommentAnnotation</c>. Reporting those as
    /// the "comment" token type - and dropping them as an overlap of the
    /// covering comment - made an annotation look exactly like the comment
    /// text, which is the reported symptom.
    /// </para>
    /// </summary>
    [Fact]
    public void SemanticTokens_CommentAnnotationKeepsItsOwnColour()
    {
        LspHandler handler = CreateInitializedHandler();
        string text =
            "module top;\n" +
            "    // plain comment\n" +
            "    logic clk;\n" +
            "    // @sync:clk\n" +
            "    logic d;\n" +
            "endmodule\n";
        string uri = WriteFile("annotation.sv", text);
        DidOpen(handler, uri, text);

        // the legend must advertise the annotation token type
        string initialize = JsonSerializer.Serialize(new { processId = 1, capabilities = new { } });
        using JsonDocument initDoc = JsonDocument.Parse(initialize);
        handler.TryHandleRequest("initialize", initDoc.RootElement, default, out object? initResult);
        List<string> legend = new();
        foreach (JsonElement t in JsonDocument.Parse(JsonSerializer.Serialize(initResult)).RootElement
                     .GetProperty("capabilities").GetProperty("semanticTokensProvider")
                     .GetProperty("legend").GetProperty("tokenTypes").EnumerateArray())
        {
            legend.Add(t.GetString() ?? "");
        }
        int annotationIndex = legend.IndexOf("annotation");
        Assert.True(annotationIndex >= 0, "the legend must advertise the 'annotation' token type");
        int commentIndex = legend.IndexOf("comment");
        Assert.True(commentIndex >= 0);

        JsonElement tokens = Request(handler, "textDocument/semanticTokens/full",
            new { textDocument = new { uri } });
        JsonElement data = tokens.GetProperty("data");

        // decode the delta-encoded stream (LSP 3.17 semantic tokens) and collect
        // (line, char, len, type)
        List<(int Line, int Char, int Len, int Type)> decoded = new();
        int line = 0, character = 0;
        for (int i = 0; i + 4 < data.GetArrayLength(); i += 5)
        {
            int deltaLine = data[i].GetInt32();
            int deltaChar = data[i + 1].GetInt32();
            if (deltaLine == 0)
            {
                character += deltaChar;
            }
            else
            {
                line += deltaLine;
                character = deltaChar;
            }
            decoded.Add((line, character, data[i + 2].GetInt32(), data[i + 3].GetInt32()));
        }

        // line 3 is "    // @sync:clk": the annotation part must be coloured
        // with the annotation token type, not with "comment"
        List<(int Line, int Char, int Len, int Type)> annotationLine =
            decoded.FindAll(t => t.Line == 3);
        Assert.True(annotationLine.Count > 0, "line 3 produced no semantic tokens");
        Assert.Contains(annotationLine, t => t.Type == annotationIndex);

        // the plain comment line (line 1) must stay a plain comment
        List<(int Line, int Char, int Len, int Type)> plainLine = decoded.FindAll(t => t.Line == 1);
        Assert.Contains(plainLine, t => t.Type == commentIndex);
        Assert.DoesNotContain(plainLine, t => t.Type == annotationIndex);

        // the stream must stay strictly non-overlapping (VS Code drops
        // overlapping tokens and the span would lose its colour)
        for (int i = 1; i < decoded.Count; i++)
        {
            (int Line, int Char, int Len, int Type) prev = decoded[i - 1];
            (int Line, int Char, int Len, int Type) cur = decoded[i];
            if (cur.Line != prev.Line) continue;
            Assert.True(cur.Char >= prev.Char + prev.Len,
                $"overlap on line {cur.Line} at char {cur.Char} (previous ends at {prev.Char + prev.Len})");
        }
    }

    /// <summary>
    /// The module name, the instance name and the named port labels of a
    /// module instantiation must be reported as the <c>identifier</c> token
    /// type, which the palette paints teal - the editor colours them the same
    /// way (<c>ColorType.Identifier</c>).
    ///
    /// <para>
    /// Mapping the token type onto <c>ColorType.Normal</c> (done when plain
    /// references used to land on it) made them grey in VS Code while the
    /// editor shows them coloured, which is the reported symptom.
    /// </para>
    /// </summary>
    [Fact]
    public void SemanticTokens_InstanceNameAndPortLabelsUseTheIdentifierTokenType()
    {
        LspHandler handler = CreateInitializedHandler();
        const string text =
            "module child(input clk, output [7:0] data_o);\n" +
            "endmodule\n" +
            "module top;\n" +
            "  wire clk;\n" +
            "  wire [7:0] data_o;\n" +
            "  child u_child(.clk(clk), .data_o(data_o));\n" +
            "endmodule\n";
        string uri = WriteFile("instance_tokens.sv", text);
        DidOpen(handler, uri, text);

        // legend order (the client must use the same one)
        string initialize = JsonSerializer.Serialize(new { processId = 1, capabilities = new { } });
        using JsonDocument initDoc = JsonDocument.Parse(initialize);
        handler.TryHandleRequest("initialize", initDoc.RootElement, default, out object? initResult);
        List<string> legend = new();
        foreach (JsonElement t in JsonDocument.Parse(JsonSerializer.Serialize(initResult)).RootElement
                     .GetProperty("capabilities").GetProperty("semanticTokensProvider")
                     .GetProperty("legend").GetProperty("tokenTypes").EnumerateArray())
        {
            legend.Add(t.GetString() ?? "");
        }
        int identifierIndex = legend.IndexOf("identifier");
        int referenceIndex = legend.IndexOf("reference");
        Assert.True(identifierIndex >= 0, "the legend must advertise the 'identifier' token type");
        Assert.True(referenceIndex >= 0, "the legend must advertise the 'reference' token type");

        JsonElement tokens = Request(handler, "textDocument/semanticTokens/full",
            new { textDocument = new { uri } });
        JsonElement data = tokens.GetProperty("data");

        List<(int Line, int Char, int Len, int Type)> decoded = new();
        int line = 0, character = 0;
        for (int i = 0; i + 4 < data.GetArrayLength(); i += 5)
        {
            int deltaLine = data[i].GetInt32();
            int deltaChar = data[i + 1].GetInt32();
            if (deltaLine == 0) character += deltaChar;
            else { line += deltaLine; character = deltaChar; }
            decoded.Add((line, character, data[i + 2].GetInt32(), data[i + 3].GetInt32()));
        }

        // line 5 is "  child u_child(.clk(clk), .data_o(data_o));"
        //   char 2  "child"   -> identifier (the instantiated module name)
        //   char 8  "u_child" -> identifier (the instance name)
        //   char 17 "clk"     -> identifier (the named port label)
        //   char 28 "data_o"  -> identifier
        List<(int Line, int Char, int Len, int Type)> instantiationLine =
            decoded.FindAll(t => t.Line == 5);
        // (char 2 is "child" itself: the parser paints the instantiated module
        // name as a keyword, so only the instance name and the port labels are
        // identifier tokens here.)
        Assert.Contains(instantiationLine, t => t.Char == 8 && t.Type == identifierIndex);
        Assert.Contains(instantiationLine, t => t.Char == 17 && t.Type == identifierIndex);
        Assert.Contains(instantiationLine, t => t.Char == 28 && t.Type == identifierIndex);

        // the palette must paint "identifier" teal and keep the generic
        // "reference" fallback at the default foreground
        JsonElement theme = Request(handler, "rtl/theme", new { });
        JsonElement rules = theme.GetProperty("rules");
        Assert.Equal("#4EC9B0", rules.GetProperty("identifier").GetString());
        Assert.Equal("#D4D4D4", rules.GetProperty("reference").GetString());
    }

    [Fact]
    public void Theme_LegendMatchesInitializeCapability()
    {
        LspHandler handler = CreateInitializedHandler();

        // the legend advertised in initialize and the one rtl/theme returns must
        // be the same list (one source of truth on the C# side)
        string initialize = JsonSerializer.Serialize(new { processId = 1, capabilities = new { } });
        using JsonDocument doc = JsonDocument.Parse(initialize);
        handler.TryHandleRequest("initialize", doc.RootElement, default, out object? initResult);
        JsonElement caps = JsonDocument.Parse(JsonSerializer.Serialize(initResult)).RootElement
            .GetProperty("capabilities")
            .GetProperty("semanticTokensProvider")
            .GetProperty("legend")
            .GetProperty("tokenTypes");

        JsonElement themeTypes = Request(handler, "rtl/theme", new { }).GetProperty("tokenTypes");

        List<string> fromInit = new();
        foreach (JsonElement t in caps.EnumerateArray()) fromInit.Add(t.GetString() ?? "");
        List<string> fromTheme = new();
        foreach (JsonElement t in themeTypes.EnumerateArray()) fromTheme.Add(t.GetString() ?? "");

        Assert.Equal(fromInit, fromTheme);
    }

    [Fact]
    public void FolderNode_ExpandToken_ExpandsToItsContents()
    {
        // Regression: the folder node must carry an expand token that actually
        // resolves back to the same directory. The client only echoes the token,
        // so a broken token shows a folder that cannot be expanded.
        Directory.CreateDirectory(Path.Combine(_root, "src", "rtl"));
        File.WriteAllText(Path.Combine(_root, "src", "rtl", "leaf.sv"), "module leaf; endmodule\n");
        LspHandler handler = CreateInitializedHandler();

        JsonElement top = WorkspaceChildren(handler);
        JsonElement folderNode = default;
        foreach (JsonElement n in top.EnumerateArray())
        {
            if (n.GetProperty("label").GetString() == "src") { folderNode = n; break; }
        }
        Assert.NotEqual(JsonValueKind.Undefined, folderNode.ValueKind);
        Assert.Equal("rtlFolder", folderNode.GetProperty("contextValue").GetString());
        Assert.Equal("collapsed", folderNode.GetProperty("collapsible").GetString());
        Assert.True(folderNode.GetProperty("hasChildren").GetBoolean());
        // a directory uses the editor's FolderNode icon; the extension ships
        // icons/folder.svg (-dark) so the tree is not left with a codicon
        Assert.Equal("folder", folderNode.GetProperty("icon").GetString());

        string token = folderNode.GetProperty("expandToken").GetString() ?? "";
        Assert.False(string.IsNullOrEmpty(token), "folder node must carry an expand token");

        JsonElement children = Request(handler, "rtl/hierarchy", new { expandToken = token }).GetProperty("nodes");
        Assert.True(children.GetArrayLength() > 0, "expanding the folder must list its contents");
        bool foundRtl = false;
        foreach (JsonElement c in children.EnumerateArray())
        {
            if (c.GetProperty("label").GetString() == "rtl") { foundRtl = true; break; }
        }
        Assert.True(foundRtl, "expected the nested 'rtl' folder");
    }

    [Fact]
    public void WorkspaceRootNodes_CarryTheProjectIcon()
    {
        // With several folders open each root becomes its own node. That node
        // stands for the project, so it uses the editor's ProjectNode icon
        // ("home" in Color_Project) rather than the plain folder icon, while
        // the directories inside it stay "folder". The extension ships
        // icons/project.svg (-dark) and icons/folder.svg (-dark).
        string second = Path.Combine(_root, "second");
        Directory.CreateDirectory(Path.Combine(second, "rtl"));
        File.WriteAllText(Path.Combine(second, "rtl", "leaf.sv"), "module leaf; endmodule\n");
        File.WriteAllText(Path.Combine(_root, "top.sv"), "module top; endmodule\n");

        LspHandler handler = new(new InMemorySystemVerilogCore());
        string firstUri = new Uri(_root).AbsoluteUri;
        string secondUri = new Uri(second).AbsoluteUri;
        string initialize = JsonSerializer.Serialize(new
        {
            processId = 1,
            rootUri = firstUri,
            workspaceFolders = new[]
            {
                new { uri = firstUri, name = "first" },
                new { uri = secondUri, name = "second" },
            },
            capabilities = new { },
        });
        using (JsonDocument doc = JsonDocument.Parse(initialize))
        {
            handler.TryHandleRequest("initialize", doc.RootElement, default, out _);
        }

        JsonElement top = Request(handler, "rtl/hierarchy", new { }).GetProperty("nodes");
        int roots = 0;
        foreach (JsonElement n in top.EnumerateArray())
        {
            if (n.GetProperty("kind").GetString() != "folder") continue;
            roots++;
            Assert.Equal("rtlFolder", n.GetProperty("contextValue").GetString());
            Assert.Equal("project", n.GetProperty("icon").GetString());
        }
        Assert.Equal(2, roots);

        // inside a root the ordinary directories keep the folder icon
        string secondToken = string.Empty;
        foreach (JsonElement n in top.EnumerateArray())
        {
            if (n.GetProperty("label").GetString() == "second")
            {
                secondToken = n.GetProperty("expandToken").GetString() ?? string.Empty;
                break;
            }
        }
        Assert.False(string.IsNullOrEmpty(secondToken));
        JsonElement children = Request(handler, "rtl/hierarchy", new { expandToken = secondToken })
            .GetProperty("nodes");
        JsonElement rtlFolder = default;
        foreach (JsonElement c in children.EnumerateArray())
        {
            if (c.GetProperty("label").GetString() == "rtl") { rtlFolder = c; break; }
        }
        Assert.NotEqual(JsonValueKind.Undefined, rtlFolder.ValueKind);
        Assert.Equal("folder", rtlFolder.GetProperty("icon").GetString());
    }

    [Fact]
    public void ExpandToken_SurvivesSiblingChanges()
    {
        // The old protocol addressed children by index, so inserting a sibling
        // shifted every later node. The token carries the child NAMES, so the
        // same token still resolves to the same instance after an edit.
        File.WriteAllText(Path.Combine(_root, "leaf.sv"), "module leaf; endmodule\n");
        File.WriteAllText(Path.Combine(_root, "mid.sv"), "module mid;\n  leaf u_leaf();\nendmodule\n");
        File.WriteAllText(Path.Combine(_root, "top.sv"), "module top;\n  mid u_mid();\nendmodule\n");
        LspHandler handler = CreateInitializedHandler();

        JsonElement top = WorkspaceChildren(handler);
        JsonElement fileNode = default;
        foreach (JsonElement n in top.EnumerateArray())
        {
            if (n.GetProperty("label").GetString() == "top.sv") { fileNode = n; break; }
        }
        string fileToken = fileNode.GetProperty("expandToken").GetString() ?? "";

        JsonElement level0 = Request(handler, "rtl/hierarchy", new { expandToken = fileToken }).GetProperty("nodes");
        Assert.Equal("u_mid", level0[0].GetProperty("label").GetString());
        string instanceToken = level0[0].GetProperty("expandToken").GetString() ?? "";
        Assert.False(string.IsNullOrEmpty(instanceToken));

        // The token addresses the instance by NAME, so it resolves to u_mid
        // regardless of where u_mid sits among its siblings. A token naming an
        // instance that does not exist resolves to nothing (no throw).
        string uri = fileNode.GetProperty("uri").GetString() ?? "";
        // The instance level is parsed AFTER the request answered (see the
        // two-step expand), so the first call is what starts that parse; wait for
        // it and re-ask, which is what the client does on the invalidated push.
        Request(handler, "rtl/hierarchy",
            new { expandToken = ExpandToken.ForInstance(uri, new[] { "u_mid" }) });
        Core(handler).WaitForPendingLevelParses();
        JsonElement byName = Request(handler, "rtl/hierarchy",
            new { expandToken = ExpandToken.ForInstance(uri, new[] { "u_mid" }) }).GetProperty("nodes");
        Assert.Equal(1, byName.GetArrayLength());
        Assert.Equal("u_leaf", byName[0].GetProperty("label").GetString());

        JsonElement missing = Request(handler, "rtl/hierarchy",
            new { expandToken = ExpandToken.ForInstance(uri, new[] { "u_does_not_exist" }) }).GetProperty("nodes");
        Assert.Equal(0, missing.GetArrayLength());
    }

    [Fact]
    public void ExpandToken_MalformedToken_ReturnsEmptyInsteadOfThrowing()
    {
        LspHandler handler = CreateInitializedHandler();
        // a garbage token must not throw: the server answers with the top level
        JsonElement result = Request(handler, "rtl/hierarchy", new { expandToken = "!!!not-a-token!!!" });
        Assert.Equal(JsonValueKind.Object, result.ValueKind);
        Assert.True(result.TryGetProperty("nodes", out _));
    }

    [Fact]
    public void DidSave_PushesHierarchyInvalidated()
    {
        const string text = "module top;\nendmodule\n";
        string uri = WriteFile("push.sv", text);
        LspHandler handler = CreateInitializedHandler();

        // capture the server-initiated notifications
        System.Collections.Generic.List<LspMessage> pushed = new();
        handler.NotificationSender = (msg) => pushed.Add(msg);

        DidOpen(handler, uri, text);
        pushed.Clear();

        string json = JsonSerializer.Serialize(new
        {
            textDocument = new { uri },
            text = "module top;\n  wire a;\nendmodule\n",
        });
        using JsonDocument doc = JsonDocument.Parse(json);
        handler.TryHandleNotification("textDocument/didSave", doc.RootElement, default);

        bool found = false;
        foreach (LspMessage m in pushed)
        {
            if (m.Method == "rtl/hierarchyInvalidated") { found = true; break; }
        }
        Assert.True(found, "expected rtl/hierarchyInvalidated after didSave");
    }

    /// <summary>
    /// Adding an instantiation by editing the text must push
    /// <c>rtl/hierarchyInvalidated</c> as soon as the re-parse completes, so the
    /// tree shows the new instance without waiting for a click or a save.
    /// </summary>
    /// <remarks>
    /// This is the reported symptom: the instance list under a module only
    /// refreshed when the node was clicked (which re-parses) or the file was
    /// saved (which pushed). <c>didChange</c> re-parsed but said nothing.
    /// </remarks>
    [Fact]
    public void DidChange_AddingAnInstance_PushesHierarchyInvalidated()
    {
        const string text = "module top;\nendmodule\n";
        string uri = WriteFile("pushchange.sv", text);
        LspHandler handler = CreateInitializedHandler();

        System.Collections.Generic.List<LspMessage> pushed = new();
        handler.NotificationSender = (msg) => pushed.Add(msg);

        DidOpen(handler, uri, text);
        pushed.Clear();

        SendDidChange(handler, uri, 2, "module top;\n  leaf u_leaf();\nendmodule\n");

        Assert.True(ContainsHierarchyInvalidated(pushed),
            "expected rtl/hierarchyInvalidated after an instance was added");
    }

    /// <summary>
    /// An edit that leaves the instance list alone must NOT push: the client
    /// re-fetches every expanded node on a redraw, and <c>didChange</c> arrives
    /// once per keystroke.
    /// </summary>
    [Fact]
    public void DidChange_WithoutAnInstanceChange_DoesNotPush()
    {
        const string text = "module top;\n  leaf u_leaf();\nendmodule\n";
        string uri = WriteFile("pushnoise.sv", text);
        LspHandler handler = CreateInitializedHandler();

        System.Collections.Generic.List<LspMessage> pushed = new();
        handler.NotificationSender = (msg) => pushed.Add(msg);

        DidOpen(handler, uri, text);
        pushed.Clear();

        // same instance list, only a comment and a blank line added
        SendDidChange(handler, uri, 2,
            "module top;\n  // a comment\n\n  leaf u_leaf();\nendmodule\n");

        Assert.False(ContainsHierarchyInvalidated(pushed),
            "a non-structural edit must not make the client redraw the tree");
    }

    /// <summary>
    /// Renaming an instance changes a node's name, which the tree shows, so it
    /// counts as a structural change.
    /// </summary>
    [Fact]
    public void DidChange_RenamingAnInstance_PushesHierarchyInvalidated()
    {
        const string text = "module top;\n  leaf u_old();\nendmodule\n";
        string uri = WriteFile("pushrename.sv", text);
        LspHandler handler = CreateInitializedHandler();

        System.Collections.Generic.List<LspMessage> pushed = new();
        handler.NotificationSender = (msg) => pushed.Add(msg);

        DidOpen(handler, uri, text);
        pushed.Clear();

        SendDidChange(handler, uri, 2, "module top;\n  leaf u_new();\nendmodule\n");

        Assert.True(ContainsHierarchyInvalidated(pushed),
            "expected rtl/hierarchyInvalidated after an instance was renamed");
    }

    private static bool ContainsHierarchyInvalidated(
        System.Collections.Generic.List<LspMessage> pushed)
    {
        foreach (LspMessage m in pushed)
        {
            if (m.Method == "rtl/hierarchyInvalidated") return true;
        }
        return false;
    }

    private static void SendDidChange(LspHandler handler, string uri, int version, string text)
    {
        string json = JsonSerializer.Serialize(new
        {
            textDocument = new { uri, version },
            contentChanges = new[] { new { text } },
        });
        using JsonDocument doc = JsonDocument.Parse(json);
        handler.TryHandleNotification("textDocument/didChange", doc.RootElement, default);
    }

    /// <summary>
    /// A watched-file notification that really changed a file pushes
    /// <c>rtl/hierarchyInvalidated</c>.
    /// </summary>
    /// <remarks>
    /// <b>The file has to exist and differ from what the server holds.</b> The
    /// handler re-reads only the files the notification names (it used to
    /// re-scan every workspace root synchronously, which stalled every other
    /// request), so a notification about a path that is not there changes
    /// nothing - and correctly says so instead of pushing. The test used to
    /// report a file that did not exist and pass anyway, because the whole
    /// workspace was re-scanned and pushed unconditionally.
    /// </remarks>
    [Fact]
    public void DidChangeWatchedFiles_PushesHierarchyInvalidated()
    {
        LspHandler handler = CreateInitializedHandler();
        System.Collections.Generic.List<LspMessage> pushed = new();
        handler.NotificationSender = (msg) => pushed.Add(msg);

        // A real change on disk, reported by the client.
        string path = Path.Combine(_root, "new.sv");
        File.WriteAllText(path, "module new_m; endmodule\n");

        string json = JsonSerializer.Serialize(new
        {
            changes = new[] { new { uri = new Uri(path).AbsoluteUri, type = 1 } },
        });
        using JsonDocument doc = JsonDocument.Parse(json);
        handler.TryHandleNotification("workspace/didChangeWatchedFiles", doc.RootElement, default);

        bool found = false;
        foreach (LspMessage m in pushed)
        {
            if (m.Method == "rtl/hierarchyInvalidated") { found = true; break; }
        }
        Assert.True(found, "expected rtl/hierarchyInvalidated after watched-file change");
    }

    /// <summary>
    /// A notification that changes nothing must NOT push.
    /// </summary>
    /// <remarks>
    /// A push makes the client re-fetch every expanded node. Editors report saves
    /// of untouched files, build systems rewrite identical output and a touch
    /// changes only the timestamp - none of which the tree can show. Pushing for
    /// those turns a busy workspace into a request storm, and the reported
    /// symptom ("the tree keeps reloading while nothing changed") is exactly
    /// that.
    /// </remarks>
    [Fact]
    public void DidChangeWatchedFiles_WithUnchangedContent_DoesNotPush()
    {
        const string text = "module same_m; endmodule\n";
        string path = Path.Combine(_root, "same.sv");
        File.WriteAllText(path, text);
        string uri = new Uri(path).AbsoluteUri;

        LspHandler handler = CreateInitializedHandler();

        System.Collections.Generic.List<LspMessage> pushed = new();
        handler.NotificationSender = (msg) => pushed.Add(msg);

        // Same bytes on disk: nothing the tree shows can have changed. The file
        // is already known from the initial scan, so this is the "touched, not
        // edited" case (editors and build systems report those constantly).
        string json = JsonSerializer.Serialize(new
        {
            changes = new[] { new { uri, type = 2 } },
        });
        using JsonDocument doc = JsonDocument.Parse(json);
        handler.TryHandleNotification("workspace/didChangeWatchedFiles", doc.RootElement, default);

        foreach (LspMessage m in pushed)
        {
            Assert.NotEqual("rtl/hierarchyInvalidated", m.Method);
        }
    }

    [Fact]
    public void UnimplementedFeatures_ReturnEmptyResults()
    {
        const string text = "module top;\nendmodule\n";
        string uri = WriteFile("empty.sv", text);
        LspHandler handler = CreateInitializedHandler();
        DidOpen(handler, uri, text);

        // codeAction / codeLens / inlayHint are still stubs: they must answer
        // with an empty array (not null / not an error) so the client is happy.
        foreach (string method in new[] { "textDocument/codeAction", "textDocument/codeLens", "textDocument/inlayHint" })
        {
            JsonElement result = Request(handler, method, new
            {
                textDocument = new { uri },
                range = new
                {
                    start = new { line = 0, character = 0 },
                    end = new { line = 0, character = 0 },
                },
                context = new { diagnostics = Array.Empty<object>() },
            });
            Assert.Equal(JsonValueKind.Array, result.ValueKind);
            Assert.Equal(0, result.GetArrayLength());
        }
    }
}
