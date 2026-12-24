using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// Opening a <c>// @project</c> instance and then EDITING / SAVING it.
/// </summary>
public class CrossProjectInstanceParseTests : IDisposable
{
    private readonly string _rootA;
    private readonly string _rootB;

    public CrossProjectInstanceParseTests()
    {
        string parent = Path.Combine(
            Path.GetTempPath(), "svlsp_xproj_edit_" + Guid.NewGuid().ToString("N"));
        _rootA = Path.Combine(parent, "projA");
        _rootB = Path.Combine(parent, "projB");
        Directory.CreateDirectory(_rootA);
        Directory.CreateDirectory(_rootB);
    }

    public void Dispose()
    {
        try { Directory.Delete(Path.GetDirectoryName(_rootA)!, true); } catch { /* best effort */ }
    }

    private LspHandler CreateHandler(InMemorySystemVerilogCore? core = null)
    {
        LspHandler handler = new(core ?? new InMemorySystemVerilogCore());
        string initialize = JsonSerializer.Serialize(new
        {
            processId = 1,
            rootUri = new Uri(_rootA).AbsoluteUri,
            workspaceFolders = new[]
            {
                new { uri = new Uri(_rootA).AbsoluteUri, name = "projA" },
                new { uri = new Uri(_rootB).AbsoluteUri, name = "projB" },
            },
            capabilities = new { },
        });
        using JsonDocument doc = JsonDocument.Parse(initialize);
        handler.TryHandleRequest("initialize", doc.RootElement, default, out _);
        // The workspace scan runs in the BACKGROUND (see
        // WorkspacePreparationTestWait). Every other test class waits here; this
        // one did not, so the scan raced the click: the files were registered
        // and parsed while the test was already re-parsing and expanding, which
        // made the three tests in this class fail intermittently - and only when
        // run together, because a warm background thread changed the timing.
        // Measured before the fix: 1 of 3 failing per run, a different one each
        // time; passing when the class was run alone.
        WorkspacePreparationTestWait.WaitForPrepared(handler);
        return handler;
    }

    private static void DidOpen(LspHandler handler, string path, string text)
    {
        string uri = new Uri(path).AbsoluteUri;
        string json = JsonSerializer.Serialize(new
        {
            textDocument = new { uri, languageId = "systemverilog", version = 1, text },
        });
        using JsonDocument doc = JsonDocument.Parse(json);
        handler.TryHandleNotification("textDocument/didOpen", doc.RootElement, default);
    }

    private static void DidChange(LspHandler handler, string path, string text, int version)
    {
        string uri = new Uri(path).AbsoluteUri;
        string json = JsonSerializer.Serialize(new
        {
            textDocument = new { uri, version },
            contentChanges = new[] { new { text } },
        });
        using JsonDocument doc = JsonDocument.Parse(json);
        handler.TryHandleNotification("textDocument/didChange", doc.RootElement, default);
    }

    private static void DidSave(LspHandler handler, string path)
    {
        string uri = new Uri(path).AbsoluteUri;
        string json = JsonSerializer.Serialize(new { textDocument = new { uri } });
        using JsonDocument doc = JsonDocument.Parse(json);
        handler.TryHandleNotification("textDocument/didSave", doc.RootElement, default);
    }

    private static JsonElement Request(LspHandler handler, string method, object parameters)
    {
        string json = JsonSerializer.Serialize(parameters);
        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.True(handler.TryHandleRequest(method, doc.RootElement, default, out object? result),
            method + " was not handled");
        return JsonDocument.Parse(JsonSerializer.Serialize(result)).RootElement.Clone();
    }

    /// <summary>Number of semantic tokens the server reports for a file.</summary>
    private static int TokenCount(LspHandler handler, string path)
    {
        JsonElement result = Request(handler, "textDocument/semanticTokens/full", new
        {
            textDocument = new { uri = new Uri(path).AbsoluteUri },
        });
        return result.GetProperty("data").GetArrayLength() / 5;
    }

    /// <summary>Expands one file's instance list, exactly like the client does.</summary>
    private static JsonElement ExpandFile(LspHandler handler, string path)
    {
        string uri = new Uri(path).AbsoluteUri;
        return Request(handler, "rtl/hierarchy", new
        {
            expandToken = SystemVerilogLanguageServer.ExpandToken.ForFile(uri),
        });
    }

    /// <summary>
    /// The expression text of <paramref name="parameterName"/> in the file's
    /// CURRENT parse result ("8" for the declared default, "4" after the
    /// instance override).
    /// </summary>
    private static string? ParameterValue(
        InMemorySystemVerilogCore core, string uri, string blockName, string parameterName)
    {
        InMemoryFile? file = null;
        foreach (InMemoryProject project in core.Projects)
        {
            if (project.FindFile(uri) is InMemoryFile found) { file = found; break; }
        }
        if (file == null) return null;
        SystemVerilogCore.Verilog.ParsedDocument? parsed = file.ParsedDocument;
        if (parsed?.Root == null) return null;
        if (!parsed.Root.BuildingBlocks.TryGetValue(blockName, out var block)) return null;
        if (!block.NamedElements.TryGetValue(parameterName, out var element)) return null;
        if (element is not SystemVerilogCore.Verilog.DataObjects.Constants.Constants constant) return null;
        return constant.Expression?.CreateString();
    }

    private static List<string> Labels(JsonElement result)
    {
        List<string> labels = new();
        foreach (JsonElement node in result.GetProperty("nodes").EnumerateArray())
        {
            labels.Add(node.GetProperty("label").GetString() ?? string.Empty);
        }
        return labels;
    }

    /// <summary>
    /// Editing a document that is open AS a cross-project instance must keep its
    /// colouring.
    /// </summary>
    /// <remarks>
    /// The reported symptom: clicking the node colours the code, and the first
    /// keystroke removes every colour. The instance is re-parsed on every edit
    /// (<c>RebuildAsSelectedInstance</c>), and that path resolves the PARENT file
    /// through <c>GetFileForUri</c>. For a <c>// @project</c> instance the parent
    /// lives in ANOTHER project, so a project-local lookup fails, the re-parse is
    /// abandoned, and the file is left with no parse result - no colours, no
    /// diagnostics.
    /// </remarks>
    [Fact]
    public void CrossProjectInstance_KeepsColouringAfterAnEdit()
    {
        File.WriteAllText(Path.Combine(_rootB, "borrowed.sv"),
            "module borrowed;\n  logic sig;\n  leaf u_leaf();\nendmodule\n");
        File.WriteAllText(Path.Combine(_rootB, "leaf.sv"), "module leaf; endmodule\n");
        string topPath = Path.Combine(_rootA, "top.sv");
        string borrowedPath = Path.Combine(_rootB, "borrowed.sv");

        LspHandler handler = CreateHandler();
        DidOpen(handler, topPath,
            "module top;\n  borrowed // @project projB\n  u_borrowed();\nendmodule\n");

        // the click: open the instance in the OTHER project, then colour it
        Request(handler, "rtl/reparse", new
        {
            uri = new Uri(borrowedPath).AbsoluteUri,
            instancePathSegments = new[] { "u_borrowed" },
            parentUri = new Uri(topPath).AbsoluteUri,
        });
        int afterClick = TokenCount(handler, borrowedPath);
        Assert.True(afterClick > 0, "the clicked instance must be coloured");

        // ...and an edit must not lose that colouring
        DidChange(handler, borrowedPath,
            "module borrowed;\n  logic sig;\n  logic other;\n  leaf u_leaf();\nendmodule\n", 2);

        Assert.True(TokenCount(handler, borrowedPath) > 0,
            "editing a cross-project instance must keep its colouring");
    }

    /// <summary>
    /// Editing a document that is open AS a cross-project instance must keep
    /// parsing it AS that instance: the parameter overrides written at the
    /// instantiation are what make the widths / generate branches correct.
    /// </summary>
    [Fact]
    public void CrossProjectInstance_KeepsParameterOverridesAfterAnEdit()
    {
        File.WriteAllText(Path.Combine(_rootB, "borrowed.sv"),
            "module borrowed #(parameter WIDTH = 8);\n" +
            "  logic [WIDTH-1:0] sig;\n" +
            "endmodule\n");
        string topPath = Path.Combine(_rootA, "top.sv");
        string borrowedPath = Path.Combine(_rootB, "borrowed.sv");
        string borrowedUri = new Uri(borrowedPath).AbsoluteUri;

        InMemorySystemVerilogCore core = new();
        LspHandler handler = CreateHandler(core);
        DidOpen(handler, topPath,
            "module top;\n" +
            "  borrowed // @project projB\n" +
            "  #(.WIDTH(4)) u_borrowed();\n" +
            "endmodule\n");

        Request(handler, "rtl/reparse", new
        {
            uri = new Uri(borrowedPath).AbsoluteUri,
            instancePathSegments = new[] { "u_borrowed" },
            parentUri = new Uri(topPath).AbsoluteUri,
        });
        Assert.Equal("4", ParameterValue(core, borrowedUri, "borrowed", "WIDTH"));

        // the edit must keep the document parsed AS the instance
        DidChange(handler, borrowedPath,
            "module borrowed #(parameter WIDTH = 8);\n" +
            "  logic [WIDTH-1:0] sig;\n" +
            "  logic x;\n" +
            "endmodule\n", 2);

        Assert.Equal("4", ParameterValue(core, borrowedUri, "borrowed", "WIDTH"));
    }

    /// <summary>
    /// Saving a document that is open AS a cross-project instance must keep the
    /// instance tree below it.
    /// </summary>
    /// <remarks>
    /// Same cause as <see cref="CrossProjectInstance_KeepsColouringAfterAnEdit"/>:
    /// <c>didSave</c> re-parses through <c>RebuildAsSelectedInstance</c>, which
    /// resolves the parent in the file's OWN project. That fails for
    /// <c>// @project</c>, so the file ends up with the plain file parse - which
    /// knows the building blocks but has no instance below it, so the child node
    /// disappears from the tree.
    /// </remarks>
    [Fact]
    public void CrossProjectInstance_KeepsChildNodesAfterSave()
    {
        File.WriteAllText(Path.Combine(_rootB, "borrowed.sv"),
            "module borrowed;\n  leaf u_leaf();\nendmodule\n");
        File.WriteAllText(Path.Combine(_rootB, "leaf.sv"), "module leaf; endmodule\n");
        string topPath = Path.Combine(_rootA, "top.sv");
        string borrowedPath = Path.Combine(_rootB, "borrowed.sv");

        LspHandler handler = CreateHandler();
        DidOpen(handler, topPath,
            "module top;\n  borrowed // @project projB\n  u_borrowed();\nendmodule\n");

        Request(handler, "rtl/reparse", new
        {
            uri = new Uri(borrowedPath).AbsoluteUri,
            instancePathSegments = new[] { "u_borrowed" },
            parentUri = new Uri(topPath).AbsoluteUri,
        });
        Assert.Contains("u_leaf", Labels(ExpandFile(handler, borrowedPath)));

        DidSave(handler, borrowedPath);

        Assert.Contains("u_leaf", Labels(ExpandFile(handler, borrowedPath)));
    }
}
