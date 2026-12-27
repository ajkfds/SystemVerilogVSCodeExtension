using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// <c>rtl/ui/*</c> is the protocol that lets the server own a form: the client
/// receives a tree, renders it, and forwards interactions as events.
///
/// These tests pin the wire contract (what the webview will consume) and the
/// session lifecycle (an event for an unknown panel must close it rather than
/// silently doing nothing).
/// </summary>
public class UiProtocolTests : IDisposable
{
    private readonly string _root;

    public UiProtocolTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_uiproto_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
    }

    private const string ModuleText =
        "module child(input clk_i, input [7:0] data_i, output [7:0] result_o);\n" +
        "endmodule\n" +
        "module top;\n" +
        "  wire clk;\n" +
        "  wire [7:0] data;\n" +
        "  wire [7:0] result;\n" +
        "  child u_child();\n" +
        "endmodule\n";

    private const int InstantiationLine = 6;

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
        return handler;
    }

    private (string uri, string text) WriteModule(string name = "ui_top.sv")
    {
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, ModuleText);
        return (new Uri(path).AbsoluteUri, ModuleText);
    }

    /// <summary>
    /// A module that drives and reads one net, so Connection Check has a trace to
    /// show. The signal sits on <see cref="TraceSignalLine"/> /
    /// <see cref="TraceSignalCharacter"/> (the `net` in `assign net = 1'b1;`).
    /// </summary>
    private const string TraceModuleText =
        "module ui_cc;\n" +
        "  logic net;\n" +
        "  logic q;\n" +
        "  assign net = 1'b1;\n" +
        "  assign q = net;\n" +
        "endmodule\n";

    private const int TraceSignalLine = 3;
    private const int TraceSignalCharacter = 9;

    private (string uri, string text) WriteTraceModule(string name)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, TraceModuleText);
        return (new Uri(path).AbsoluteUri, TraceModuleText);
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
        string serialized = JsonSerializer.Serialize(result);
        return JsonDocument.Parse(serialized).RootElement;
    }

    /// <summary>Opens the auto-connect form and returns the open result.</summary>
    private JsonElement OpenAutoConnect(LspHandler handler, string uri)
        => Request(handler, "rtl/ui/open", new
        {
            kind = "autoConnect",
            textDocument = new { uri },
            position = new { line = InstantiationLine, character = 10 },
        });

    // ------------------------------------------------------------------
    // tests
    // ------------------------------------------------------------------

    /// <summary>
    /// Opening a form returns a panel id, a title and the tree. The client keeps
    /// the id and echoes it on every event.
    /// </summary>
    [Fact]
    public void Open_ReturnsAPanelIdTitleAndTree()
    {
        (string uri, string text) = WriteModule();
        LspHandler handler = CreateInitializedHandler();
        DidOpen(handler, uri, text);

        JsonElement opened = OpenAutoConnect(handler, uri);

        Assert.False(string.IsNullOrEmpty(opened.GetProperty("panelId").GetString()));
        Assert.Contains("child u_child", opened.GetProperty("title").GetString());
        Assert.Equal("stack", opened.GetProperty("tree").GetProperty("type").GetString());
    }

    /// <summary>
    /// An event re-renders the tree and the session survives until the panel
    /// closes: this is the round trip the webview performs on every keystroke.
    /// </summary>
    [Fact]
    public void Event_ReRendersTheTreeAndKeepsTheSession()
    {
        (string uri, string text) = WriteModule();
        LspHandler handler = CreateInitializedHandler();
        DidOpen(handler, uri, text);

        JsonElement opened = OpenAutoConnect(handler, uri);
        string panelId = opened.GetProperty("panelId").GetString()!;

        JsonElement moved = Request(handler, "rtl/ui/event", new
        {
            panelId,
            kind = "key",
            key = "ArrowDown",
        });

        // The tree comes back (the client repaints from it) and nothing closed.
        Assert.Equal("stack", moved.GetProperty("tree").GetProperty("type").GetString());
        Assert.Equal(0, moved.GetProperty("hostActions").GetArrayLength());

        // The session is still alive: a second event is accepted.
        JsonElement accepted = Request(handler, "rtl/ui/event", new
        {
            panelId,
            kind = "key",
            key = "ArrowLeft",
        });
        Assert.Equal(0, accepted.GetProperty("hostActions").GetArrayLength());
    }

    /// <summary>
    /// Enter produces the text edit for the instantiation and closes the panel,
    /// in that order: the client applies the edit, then disposes the webview.
    /// </summary>
    [Fact]
    public void Apply_ReturnsTextEditsAndClosesThePanel()
    {
        (string uri, string text) = WriteModule();
        LspHandler handler = CreateInitializedHandler();
        DidOpen(handler, uri, text);

        JsonElement opened = OpenAutoConnect(handler, uri);
        string panelId = opened.GetProperty("panelId").GetString()!;

        // Accept all three ports, then apply.
        Request(handler, "rtl/ui/event", new { panelId, kind = "key", key = "ArrowLeft" });
        Request(handler, "rtl/ui/event", new { panelId, kind = "key", key = "ArrowLeft" });
        Request(handler, "rtl/ui/event", new { panelId, kind = "key", key = "ArrowLeft" });
        JsonElement applied = Request(handler, "rtl/ui/event", new { panelId, kind = "key", key = "Enter" });

        JsonElement actions = applied.GetProperty("hostActions");
        Assert.Equal(2, actions.GetArrayLength());
        Assert.Equal("applyTextEdits", actions[0].GetProperty("kind").GetString());
        Assert.Equal("closePanel", actions[1].GetProperty("kind").GetString());

        // The edit must be an LSP range (line/character), not document offsets:
        // the client applies it through vscode.WorkspaceEdit, and an undefined
        // range put the replacement on an empty range at the top of the file,
        // which looked like "accept does nothing".
        JsonElement edit = actions[0].GetProperty("edits")[0];
        string newText = edit.GetProperty("newText").GetString()!;
        Assert.Contains(".clk_i", newText);
        Assert.Contains("( clk )", newText);
        Assert.False(edit.TryGetProperty("start", out _), "offsets must not reach the client");
        Assert.False(edit.TryGetProperty("end", out _), "offsets must not reach the client");

        JsonElement range = edit.GetProperty("range");
        JsonElement start = range.GetProperty("start");
        JsonElement end = range.GetProperty("end");
        // The instantiation sits on line 5 of the fixture.
        Assert.Equal(InstantiationLine, start.GetProperty("line").GetInt32());
        // The instantiation is indented by two spaces in the fixture and fits on
        // one line, so the range spans characters on that line.
        Assert.Equal(2, start.GetProperty("character").GetInt32());
        int startLine = start.GetProperty("line").GetInt32();
        int endLine = end.GetProperty("line").GetInt32();
        int startChar = start.GetProperty("character").GetInt32();
        int endChar = end.GetProperty("character").GetInt32();
        Assert.True(endLine > startLine || (endLine == startLine && endChar > startChar),
            "the range must span the instantiation, not collapse to a point");

        // The session is gone, so the id cannot be used again.
        JsonElement stale = Request(handler, "rtl/ui/event", new { panelId, kind = "key", key = "ArrowDown" });
        Assert.Contains("closePanel", Actions(stale.GetProperty("hostActions")));
    }

    /// <summary>
    /// An event for an unknown panel must tell the client to close it. Leaving a
    /// dead form on screen (all events silently ignored) is worse than closing
    /// it: the user would keep pressing keys with no feedback.
    /// </summary>
    [Fact]
    public void Event_ForAnUnknownPanel_AsksTheClientToCloseIt()
    {
        LspHandler handler = CreateInitializedHandler();

        JsonElement result = Request(handler, "rtl/ui/event", new
        {
            panelId = "no-such-panel",
            kind = "key",
            key = "Enter",
        });

        List<string> kinds = Actions(result.GetProperty("hostActions"));
        Assert.Contains("closePanel", kinds);
        Assert.Contains("showMessage", kinds);
    }

    /// <summary>Closing drops the session; a later event for it is stale.</summary>
    [Fact]
    public void Close_DropsTheSession()
    {
        (string uri, string text) = WriteModule();
        LspHandler handler = CreateInitializedHandler();
        DidOpen(handler, uri, text);

        JsonElement opened = OpenAutoConnect(handler, uri);
        string panelId = opened.GetProperty("panelId").GetString()!;

        Request(handler, "rtl/ui/close", new { panelId });

        JsonElement stale = Request(handler, "rtl/ui/event", new { panelId, kind = "key", key = "Enter" });
        Assert.Contains("closePanel", Actions(stale.GetProperty("hostActions")));
    }

    /// <summary>
    /// Opening a form when the caret is not on an instantiation still succeeds:
    /// the tree explains why and offers a Close button, so the client never has
    /// to special-case an empty form.
    /// </summary>
    [Fact]
    public void Open_WithoutAnInstantiation_ReturnsAnExplanatoryTree()
    {
        const string text = "module top;\n  wire a;\nendmodule\n";
        string path = Path.Combine(_root, "ui_empty.sv");
        File.WriteAllText(path, text);
        string uri = new Uri(path).AbsoluteUri;

        LspHandler handler = CreateInitializedHandler();
        DidOpen(handler, uri, text);

        JsonElement opened = Request(handler, "rtl/ui/open", new
        {
            kind = "autoConnect",
            textDocument = new { uri },
            position = new { line = 1, character = 2 },
        });

        Assert.False(string.IsNullOrEmpty(opened.GetProperty("message").GetString()));
        // The tree is still renderable and carries the close button.
        Assert.Equal("stack", opened.GetProperty("tree").GetProperty("type").GetString());
        string serialized = opened.GetProperty("tree").GetRawText();
        Assert.Contains("\"cancel\"", serialized);
    }

    /// <summary>
    /// Connection Check is served through the SAME <c>rtl/ui/open</c> path as the
    /// port-connections form (<c>kind: "snippetForm"</c>), so the client needs no
    /// new form kind for it.
    ///
    /// <para>
    /// The answer must be a renderable tree, and the row text must not be the
    /// port shape (<c>.port(value)</c>) - the form is a list of places, which is
    /// what the <c>RenderRow</c> hook exists for.
    /// </para>
    /// </summary>
    [Fact]
    public void Open_ConnectionCheckForm_RendersTheTraceNotPortRows()
    {
        (string uri, string text) = WriteTraceModule("ui_cc.sv");
        LspHandler handler = CreateInitializedHandler();
        DidOpen(handler, uri, text);

        JsonElement opened = Request(handler, "rtl/ui/open", new
        {
            kind = "snippetForm",
            snippet = "connectionCheck",
            textDocument = new { uri },
            position = new { line = TraceSignalLine, character = TraceSignalCharacter },
        });

        Assert.False(string.IsNullOrEmpty(opened.GetProperty("panelId").GetString()));
        string tree = opened.GetProperty("tree").GetRawText();
        Assert.Equal("stack", opened.GetProperty("tree").GetProperty("type").GetString());
        // the trace produced rows (the module drives `net` and reads it)
        Assert.Contains("DRIVER", tree);
        // a navigation list has no per-row accept / reject decision
        Assert.DoesNotContain("\"accept:0\"", tree);
        Assert.DoesNotContain("\"reject:0\"", tree);
        // ... and no apply button, because there is nothing to write
        Assert.DoesNotContain("\"apply\"", tree);
    }

    /// <summary>
    /// A Connection Check row is sent as COLOURED runs, not one flat string.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>What this pins.</b> A row is a line of the design
    /// (<c>DRIVER assign top.u_mid mid.sv:42</c>), and the editor paints its
    /// pieces with different palette slots. One <c>RenderRow</c> string cannot
    /// carry those boundaries, so the row goes over the wire as a stack of
    /// toned texts.
    /// </para>
    /// <para>
    /// The tones must be the PARSER's: the access phrase is a keyword, the
    /// instance path an identifier, the file:line a comment. Re-deriving them
    /// from the text on the host would be a second opinion that can disagree
    /// with the editor's own highlighting.
    /// </para>
    /// </remarks>
    [Fact]
    public void Open_ConnectionCheckForm_SendsTheRowsAsColoredRuns()
    {
        (string uri, string text) = WriteTraceModule("ui_cc_tone.sv");
        LspHandler handler = CreateInitializedHandler();
        DidOpen(handler, uri, text);

        JsonElement opened = Request(handler, "rtl/ui/open", new
        {
            kind = "snippetForm",
            snippet = "connectionCheck",
            textDocument = new { uri },
            position = new { line = TraceSignalLine, character = TraceSignalCharacter },
        });

        string tree = opened.GetProperty("tree").GetRawText();

        // The row is a stack of runs, each carrying its own tone.
        Assert.Contains("\"tone\"", tree);
        Assert.Contains("\"keyword\"", tree);
        Assert.Contains("\"comment\"", tree);

        // A run is one line: a coloured piece must not wrap away from the rest
        // of the row it belongs to.
        Assert.Contains("\"noWrap\":true", tree);

        // The plain string form is still there for a host that cannot render
        // runs, and it is what the coloured runs must agree with - so both are
        // present, not one instead of the other.
        Assert.Contains("DRIVER", tree);
    }

    /// <summary>
    /// The <c>reveal</c> action carries the LENGTH of the word, so the client can
    /// select it rather than only place a caret in front of it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>What this pins.</b> A row points at one ACCESS, and a line can hold
    /// several identifiers (<c>assign net = other;</c>). A bare position leaves
    /// the user unable to tell which one was meant, and the next keystroke edits
    /// the wrong place.
    /// </para>
    /// <para>
    /// The length must be the PARSER's reference length - the exact word the
    /// trace followed - not a word boundary re-derived on the host from the text.
    /// </para>
    /// </remarks>
    [Fact]
    public void Event_ConnectionCheckActivation_SelectsTheWord()
    {
        (string uri, string text) = WriteTraceModule("ui_cc_sel.sv");
        LspHandler handler = CreateInitializedHandler();
        DidOpen(handler, uri, text);

        JsonElement opened = Request(handler, "rtl/ui/open", new
        {
            kind = "snippetForm",
            snippet = "connectionCheck",
            textDocument = new { uri },
            position = new { line = TraceSignalLine, character = TraceSignalCharacter },
        });
        string panelId = opened.GetProperty("panelId").GetString()!;

        JsonElement result = Request(handler, "rtl/ui/event",
            new { panelId, kind = "key", key = "Enter" });

        bool sawReveal = false;
        foreach (JsonElement action in result.GetProperty("hostActions").EnumerateArray())
        {
            if (action.GetProperty("kind").GetString() != "reveal") continue;
            sawReveal = true;

            // A length is present and non-zero: the traced signal's own name.
            Assert.Equal(JsonValueKind.Number, action.GetProperty("length").ValueKind);
            int length = action.GetProperty("length").GetInt32();
            Assert.True(length > 0, "the reveal must carry the word's length");
            Assert.Equal("net".Length, length);
        }
        Assert.True(sawReveal, "activating a row must reveal the access");
    }

    /// <summary>
    /// Activating a Connection Check row yields the two host operations the user
    /// asked for: select the RTL Hierarchy node, and select the access.
    ///
    /// <para>
    /// The hierarchy selection is transported as (base file, instance path
    /// chain) - the tree's own scheme - so the client resolves it against the
    /// tree it already holds instead of the server sending a node index.
    /// </para>
    /// </summary>
    [Fact]
    public void Event_ConnectionCheckActivation_ReturnsHierarchyAndRevealActions()
    {
        (string uri, string text) = WriteTraceModule("ui_cc_event.sv");
        LspHandler handler = CreateInitializedHandler();
        DidOpen(handler, uri, text);

        JsonElement opened = Request(handler, "rtl/ui/open", new
        {
            kind = "snippetForm",
            snippet = "connectionCheck",
            textDocument = new { uri },
            position = new { line = TraceSignalLine, character = TraceSignalCharacter },
        });
        string panelId = opened.GetProperty("panelId").GetString()!;

        JsonElement result = Request(handler, "rtl/ui/event",
            new { panelId, kind = "key", key = "Enter" });

        JsonElement actions = result.GetProperty("hostActions");
        List<string> kinds = Actions(actions);
        Assert.Contains("selectHierarchyNode", kinds);
        Assert.Contains("reveal", kinds);

        foreach (JsonElement action in actions.EnumerateArray())
        {
            if (action.GetProperty("kind").GetString() != "selectHierarchyNode") continue;
            // The chain is always present (empty for a top-level access), so the
            // client never has to treat "no chain" as a different shape.
            Assert.Equal(JsonValueKind.Array,
                action.GetProperty("instancePathSegments").ValueKind);
            Assert.False(string.IsNullOrEmpty(action.GetProperty("uri").GetString()));
        }
    }

    /// <summary>An unknown form kind is reported, not thrown.</summary>
    [Fact]
    public void Open_WithAnUnknownKind_ReportsIt()
    {
        LspHandler handler = CreateInitializedHandler();

        JsonElement opened = Request(handler, "rtl/ui/open", new { kind = "noSuchForm" });

        Assert.Contains("unknown form kind", opened.GetProperty("message").GetString());
        Assert.Equal(JsonValueKind.Null, opened.GetProperty("tree").ValueKind);
    }

    private static List<string> Actions(JsonElement actions)
    {
        List<string> kinds = new();
        foreach (JsonElement action in actions.EnumerateArray())
        {
            kinds.Add(action.GetProperty("kind").GetString() ?? string.Empty);
        }
        return kinds;
    }
}
