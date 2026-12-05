using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using SystemVerilogCore.Snippets;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// <c>rtl/ui/open</c> with <c>kind: "snippetForm"</c>: a snippet's rows served
/// through the SAME form protocol as auto-connect.
///
/// <para>
/// <b>Why this is the point of the refactor.</b> Auto-connect used to be the only
/// form, because the interaction model lived inside its controller. Now a form is
/// described by <see cref="SystemVerilogCore.Ui.UiSelectionForm"/> and rendered by
/// the generic controller, so a <b>second</b> snippet gets the same keyboard
/// model, the same states and the same webview with no client change - the client
/// only passes a snippet id.
/// </para>
///
/// <para>
/// These tests cover the dispatch (which is where a new form can go wrong
/// silently): an unknown snippet kind, a snippet without a form, and a missing
/// document must all be REPORTED rather than opening an empty panel.
/// </para>
/// </summary>
public class SnippetFormUiTests : IDisposable
{
    private readonly string _root;

    public SnippetFormUiTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_snippetform_" + Guid.NewGuid().ToString("N"));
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
        return handler;
    }

    private string WriteFile(string name, string text)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, text);
        return new Uri(path).AbsoluteUri;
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
        Assert.True(handler.TryHandleRequest(method, doc.RootElement, default, out object? result),
            method + " was not handled");
        return JsonDocument.Parse(JsonSerializer.Serialize(result)).RootElement.Clone();
    }

    private JsonElement OpenSnippetForm(LspHandler handler, string uri, string snippet)
        => Request(handler, "rtl/ui/open", new
        {
            kind = "snippetForm",
            snippet,
            textDocument = new { uri },
            position = new { line = 0, character = 0 },
        });

    /// <summary>
    /// The kind is routed: an unknown snippet kind is reported, not opened as an
    /// empty form (which would look like a broken tool).
    /// </summary>
    [Fact]
    public void UnknownSnippet_IsReported()
    {
        LspHandler handler = CreateInitializedHandler();

        JsonElement result = OpenSnippetForm(
            handler, new Uri(Path.Combine(_root, "x.sv")).AbsoluteUri, "noSuchSnippet");

        Assert.Contains("no form", result.GetProperty("message").GetString());
        // no session was created, so there is no panel to open
        Assert.True(!result.TryGetProperty("panelId", out JsonElement panelId)
                    || panelId.ValueKind == JsonValueKind.Null);
    }

    /// <summary>
    /// A snippet that has no rows at all (the built-in ones insert text) is
    /// reported: offering it as a form would be a menu row that does nothing.
    /// </summary>
    [Fact]
    public void SnippetWithoutAForm_IsReported()
    {
        LspHandler handler = CreateInitializedHandler();

        JsonElement result = OpenSnippetForm(
            handler, new Uri(Path.Combine(_root, "x.sv")).AbsoluteUri,
            SnippetProvider.SnippetName.AlwaysFF);

        Assert.Contains("no form", result.GetProperty("message").GetString());
    }

    /// <summary>
    /// A form request with no document is reported instead of throwing.
    /// </summary>
    [Fact]
    public void WithoutADocument_IsReported()
    {
        LspHandler handler = CreateInitializedHandler();

        JsonElement result = Request(handler, "rtl/ui/open", new
        {
            kind = "snippetForm",
            snippet = SnippetFormBuilder.FormKind.PortConnections,
        });

        Assert.Contains("no document", result.GetProperty("message").GetString());
    }

    /// <summary>
    /// The form kind and the snippet name are the SAME string, so the tool menu
    /// and the form cannot disagree about which tool has rows.
    /// </summary>
    [Fact]
    public void FormKind_IsTheSnippetName()
    {
        Assert.Equal(
            SnippetProvider.SnippetName.PortConnectionCreate,
            SnippetFormBuilder.FormKind.PortConnections);

        Assert.True(SnippetFormBuilder.HasForm(SnippetFormBuilder.FormKind.PortConnections));
        // a built-in snippet with no rows must not claim one
        Assert.False(SnippetFormBuilder.HasForm(SnippetProvider.SnippetName.AlwaysFF));
        Assert.False(SnippetFormBuilder.HasForm("noSuchSnippet"));
    }

    /// <summary>
    /// The snippet whose rows are offered must also be reachable WITHOUT the
    /// form, otherwise the refactor removed a working tool. "Fill Port
    /// Connections" still answers <c>rtl/snippet</c>.
    /// </summary>
    [Fact]
    public void TheSnippetStillAnswersRtlSnippet()
    {
        const string text =
            "module leaf (input logic CLK_I);\n" +
            "endmodule\n" +
            "module top;\n" +
            "  leaf u_leaf ();\n" +
            "endmodule\n";
        string uri = WriteFile("top.sv", text);

        LspHandler handler = CreateInitializedHandler();
        DidOpen(handler, uri, text);

        JsonElement result = Request(handler, "rtl/snippet", new
        {
            textDocument = new { uri },
            position = new { line = 3, character = 9 },
            kind = SnippetProvider.SnippetName.PortConnectionCreate,
        });

        JsonElement snippets = result.GetProperty("snippets");
        Assert.Equal(1, snippets.GetArrayLength());
        Assert.Contains("u_leaf", snippets[0].GetProperty("plainText").GetString());
    }
}
