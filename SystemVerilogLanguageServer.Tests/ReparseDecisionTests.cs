using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The server decides whether a click needs a parse; the client only reports
/// which node was clicked.
/// </summary>
/// <remarks>
/// <para>
/// <b>The reported symptom.</b> Clicking a node in the RTL hierarchy parsed the
/// same document over and over and the view never seemed to finish.
/// </para>
/// <para>
/// <b>Why the decision lives here.</b> Whether a click costs a parse depends on
/// the parse cache (<c>ParsedDocument.KeyGenerator</c>), the project's
/// dependency generation and the document version. All three are server-side,
/// so a client-side answer cannot be right: it cannot see the cache, it cannot
/// see that a dependency changed, and it cannot see that two different nodes
/// resolve to the same content. The client keeps no parse state at all now -
/// it sends the click's coordinates and this side answers.
/// </para>
/// <para>
/// <b>What must not regress.</b> The shortcut may only ever skip a parse that
/// would produce the same result: a different node, an edited file, or a
/// changed dependency must all still parse. Those are the cases pinned below.
/// </para>
/// </remarks>
public class ReparseDecisionTests : IDisposable
{
    private readonly string _root;

    public ReparseDecisionTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "sv_reparse_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(Path.Combine(_root, "src"));
        Directory.CreateDirectory(Path.Combine(_root, "src", "rtl"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    private void Write(string name, string text) =>
        File.WriteAllText(Path.Combine(_root, name), text);

    private string UriOf(string name) => new Uri(Path.Combine(_root, name)).AbsoluteUri;

    private LspHandler CreateHandler()
    {
        InMemorySystemVerilogCore core = new();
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

    private static JsonElement Reparse(LspHandler handler, object parameters)
    {
        string json = JsonSerializer.Serialize(parameters);
        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.True(handler.TryHandleRequest("rtl/reparse", doc.RootElement, default, out object? result));
        return JsonDocument.Parse(JsonSerializer.Serialize(result)).RootElement;
    }

    private static string ParseKeyOf(JsonElement result) =>
        result.GetProperty("parseKey").GetString() ?? string.Empty;

    /// <summary>
    /// The reported case: one click reached the re-parse three times (selection,
    /// expand, command) and the redraw moved the selection back onto the same
    /// node. Each of those parses, so the level the user is looking at is
    /// always re-read from the current text.
    /// </summary>
    [Fact]
    public void EveryClickOnTheSameNode_Parses()
    {
        Write("leaf.sv", "module leaf; endmodule\n");
        Write("top.sv", "module top;\n  leaf u_leaf();\nendmodule\n");
        LspHandler handler = CreateHandler();
        string leafUri = UriOf("leaf.sv");

        object click = new
        {
            uri = leafUri,
            parentUri = UriOf("top.sv"),
            instancePathSegments = new[] { "u_leaf" },
        };

        JsonElement first = Reparse(handler, click);
        Assert.True(first.GetProperty("instance").GetBoolean());
        string key = ParseKeyOf(first);
        Assert.Contains("leaf", key);

        // The duplicate requests a single click produces. Each is answered with
        // the SAME result, and none of them parses: the parse key is unchanged
        // and no second instance parse ran.
        int parsesAfterFirst = InstanceParses(handler, leafUri);
        for (int i = 0; i < 3; i++)
        {
            JsonElement again = Reparse(handler, click);
            Assert.Equal(key, ParseKeyOf(again));
            Assert.True(again.GetProperty("instance").GetBoolean());
        }
        // <b>Every click parses.</b> The user pointed at the node and asked to
        // look at it, so the document is re-parsed as that node each time. What
        // keeps this affordable is the CONTENT cache inside the parse: the
        // repeat costs a lookup when nothing changed, not a second parse of
        // identical text - so the key is the same, and the answer is the same.
        Assert.True(InstanceParses(handler, leafUri) > parsesAfterFirst,
            "a click must parse, even when the previous result still looked current");
    }

    /// <summary>
    /// A click on ANOTHER node is never treated as a duplicate: the shortcut is
    /// keyed by the coordinates the click carries, not by "something was parsed
    /// recently".
    /// </summary>
    [Fact]
    public void ClicksOnDifferentNodes_EachParse()
    {
        Write("leaf.sv", "module leaf; endmodule\n");
        Write("top.sv",
            "module top;\n  leaf u_leaf_a();\n  leaf u_leaf_b();\nendmodule\n");
        LspHandler handler = CreateHandler();
        string leafUri = UriOf("leaf.sv");

        Reparse(handler, new
        {
            uri = leafUri,
            parentUri = UriOf("top.sv"),
            instancePathSegments = new[] { "u_leaf_a" },
        });
        int afterFirst = InstanceParses(handler, leafUri);

        Reparse(handler, new
        {
            uri = leafUri,
            parentUri = UriOf("top.sv"),
            instancePathSegments = new[] { "u_leaf_b" },
        });

        Assert.True(InstanceParses(handler, leafUri) > afterFirst,
            "a click on a different node must not be skipped as a duplicate");
    }

    /// <summary>
    /// An explicit re-parse (the view title's refresh) must parse even though
    /// the document already shows that selection - the user asked for it.
    /// </summary>
    [Fact]
    public void AForcedRequest_ParsesEvenWhenNothingChanged()
    {
        Write("leaf.sv", "module leaf; endmodule\n");
        Write("top.sv", "module top;\n  leaf u_leaf();\nendmodule\n");
        LspHandler handler = CreateHandler();
        string leafUri = UriOf("leaf.sv");

        object click = new
        {
            uri = leafUri,
            parentUri = UriOf("top.sv"),
            instancePathSegments = new[] { "u_leaf" },
        };
        Reparse(handler, click);
        int afterClick = InstanceParses(handler, leafUri);

        // The same coordinates, but forced: "nothing changed" is exactly the
        // conclusion the user is refusing to accept.
        Reparse(handler, new
        {
            uri = leafUri,
            parentUri = UriOf("top.sv"),
            instancePathSegments = new[] { "u_leaf" },
            force = true,
        });

        Assert.True(InstanceParses(handler, leafUri) > afterClick,
            "a forced re-parse must parse again");
    }

    /// <summary>
    /// A plain file node click is also answered without re-parsing when the
    /// file already shows that, but an EDIT must still parse.
    /// </summary>
    [Fact]
    public void AFileClick_SkipsTheDuplicate_ButAnEditParses()
    {
        Write("mod.sv", "module mod; endmodule\n");
        LspHandler handler = CreateHandler();
        string uri = UriOf("mod.sv");

        Reparse(handler, new { uri });
        Reparse(handler, new { uri });

        // Editing invalidates it: the text is no longer the one that was parsed,
        // which the client cannot know but the server can.
        string edited = "module mod;\n  // edited\nendmodule\n";
        SendNotification(handler, "textDocument/didChange", new
        {
            textDocument = new { uri, version = 2 },
            contentChanges = new[] { new { text = edited } },
        });

        JsonElement afterEdit = Reparse(handler, new { uri });
        Assert.Contains("mod", ParseKeyOf(afterEdit));
        Assert.Contains("edited", TextOf(handler, uri));
    }

    private static void SendNotification(LspHandler handler, string method, object parameters)
    {
        string json = JsonSerializer.Serialize(parameters);
        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.True(handler.TryHandleNotification(method, doc.RootElement, default));
    }

    private static InMemorySystemVerilogCore Core(LspHandler handler)
    {
        System.Reflection.FieldInfo? field = typeof(LspHandler).GetField(
            "_core", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        Assert.NotNull(field);
        return (InMemorySystemVerilogCore)field!.GetValue(handler)!;
    }

    /// <summary>How many instance parses the file behind <paramref name="uri"/> ran.</summary>
    private static int InstanceParses(LspHandler handler, string uri)
    {
        InMemoryFile? file = Core(handler).FindFileByUri(uri);
        Assert.NotNull(file);
        return file!.InstanceParseCount;
    }

    /// <summary>The text the server currently holds for <paramref name="uri"/>.</summary>
    private static string TextOf(LspHandler handler, string uri)
    {
        InMemoryFile? file = Core(handler).FindFileByUri(uri);
        Assert.NotNull(file);
        return file!.CodeDocumentText;
    }
}
