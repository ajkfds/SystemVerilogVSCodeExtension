using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using SystemVerilogCore.Snippets.AutoConnect;
using SystemVerilogCore.Ui;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The auto-connect form used to keep its whole interaction model in
/// <c>autoConnectView.js</c>: which row is "kept" / "accepted" / "rejected",
/// what "accept" means (<c>candidates[0]</c>, unless the row keeps an
/// expression), how the selection moves, and how the selections are assembled.
///
/// Those were domain decisions, so they now live in
/// <see cref="AutoConnectFormController"/> and are pinned here. The webview is
/// only a renderer, which is what these tests make possible: the whole
/// behaviour can be driven without a UI.
/// </summary>
public class AutoConnectFormControllerTests : IDisposable
{
    private readonly string _root;

    public AutoConnectFormControllerTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_acform_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
    }

    // ------------------------------------------------------------------
    // helpers
    // ------------------------------------------------------------------

    private const string ModuleText =
        "module child(input clk_i, input [7:0] data_i, output [7:0] result_o);\n" +
        "endmodule\n" +
        "module top;\n" +
        "  wire clk;\n" +
        "  wire [7:0] data;\n" +
        "  wire [7:0] result;\n" +
        "  child u_child();\n" +
        "endmodule\n";

    /// <summary>Line of the instantiation inside <see cref="ModuleText"/>.</summary>
    private const int InstantiationLine = 6;

    private static void EnsurePluginRegistered()
    {
        if (CodeEditor2.Global.FileTypes.Count == 0)
        {
            new pluginVerilog.Plugin().Register();
        }
    }

    private class TestProject : CodeEditor2.Data.Project
    {
        [System.Diagnostics.CodeAnalysis.SetsRequiredMembers]
        public TestProject(string name, string path) : base(name, path, "") { }
    }

    private CodeEditor2.Data.Project CreateProject(string name)
    {
        EnsurePluginRegistered();
        TestProject project = new(name, _root);
        project.ProjectProperties.Add(
            pluginVerilog.Plugin.StaticID,
            new pluginVerilog.ProjectProperty(project, new pluginVerilog.ProjectProperty.Setup()));
        return project;
    }

    /// <summary>
    /// Parses <paramref name="text"/> with the real (UI-free) parser through a
    /// file the parser can resolve cross-file references from.
    /// </summary>
    private static async Task<SystemVerilogCore.Verilog.ParsedDocument> ParseAsync(
        CodeEditor2.Data.Project project,
        string relativePath,
        string text)
    {
        string absolute = project.GetAbsolutePath(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(absolute)!);
        File.WriteAllText(absolute, text);

        pluginVerilog.Data.VerilogFile file = new()
        {
            Name = Path.GetFileName(relativePath),
            Project = project,
            RelativePath = relativePath,
        };
        file.SystemVerilog = true;

        SystemVerilogCore.Verilog.ParsedDocument? parsed =
            await pluginVerilog.CoreBridge.ParseEngine.ParseSystemVerilogAsync(text, file);
        Assert.NotNull(parsed);
        return parsed!;
    }

    /// <summary>
    /// Builds the controller for <paramref name="text"/> at
    /// <paramref name="instantiationText"/>'s offset, the same way the LSP
    /// handler will after Phase 3.
    /// </summary>
    private static async Task<AutoConnectFormController> CreateControllerAsync(
        CodeEditor2.Data.Project project,
        string relativePath,
        string text,
        string? instantiationText = null)
    {
        SystemVerilogCore.Verilog.ParsedDocument parsed = await ParseAsync(project, relativePath, text);
        int index = instantiationText == null
            ? text.IndexOf("u_child", StringComparison.Ordinal)
            : text.IndexOf(instantiationText, StringComparison.Ordinal);
        Assert.True(index >= 0, "the instantiation text must exist in the source");
        return new AutoConnectFormController(
            parsed,
            index,
            resolveIndex: () => index,
            getIndent: _ => "  ");
    }

    private async Task<AutoConnectFormController> CreateDefaultControllerAsync()
        => await CreateControllerAsync(CreateProject("ac_form"), "ac_form.sv", ModuleText);

    // ------------------------------------------------------------------
    // the language server still answers rtl/autoConnect (unchanged wire shape)
    // ------------------------------------------------------------------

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
        Assert.True(handler.TryHandleRequest(method, doc.RootElement, default, out object? result));
        string serialized = JsonSerializer.Serialize(result);
        return JsonDocument.Parse(serialized).RootElement;
    }

    // ------------------------------------------------------------------
    // tests
    // ------------------------------------------------------------------

    /// <summary>
    /// The form opens on the first row and lists every port, with the state the
    /// webview used to compute in <c>stateOf()</c>.
    /// </summary>
    [Fact]
    public async Task Build_ListsEveryPortAndStartsOnTheFirstRow()
    {
        AutoConnectFormController controller = await CreateDefaultControllerAsync();
        UiNode tree = controller.Build();

        Assert.Equal(3, controller.RowCount);
        Assert.Equal(0, controller.SelectedIndex);

        List<string> texts = Flatten(tree).OfType<UiText>().Select(t => t.Text).ToList();
        // Nothing is connected yet, so each row shows an empty connection plus
        // the candidate the arrow would apply.
        Assert.Contains(".clk_i() \u2192 clk", texts);
        Assert.Contains(".data_i() \u2192 data", texts);
        Assert.Contains(".result_o() \u2192 result", texts);
        // Nothing is connected yet, so no row has a connection to keep.
        Assert.DoesNotContain(texts, t => t.Contains("kept as written"));
    }

    /// <summary>
    /// Down / Up move the selection and clamp at both ends, exactly like the
    /// desktop window's moveDownWard / moveUpWard.
    /// </summary>
    [Fact]
    public async Task ArrowKeys_MoveTheSelectionAndClamp()
    {
        AutoConnectFormController controller = await CreateDefaultControllerAsync();

        controller.Handle(new UiEvent { Kind = "key", Key = "ArrowDown" });
        Assert.Equal(1, controller.SelectedIndex);

        controller.Handle(new UiEvent { Kind = "key", Key = "ArrowDown" });
        controller.Handle(new UiEvent { Kind = "key", Key = "ArrowDown" });
        Assert.Equal(2, controller.SelectedIndex);   // clamped at the last row

        controller.Handle(new UiEvent { Kind = "key", Key = "ArrowUp" });
        Assert.Equal(1, controller.SelectedIndex);
    }

    /// <summary>
    /// Left / Space connect the best candidate and advance to the next row, the
    /// same as the desktop window's Accept() followed by moveDownWard().
    /// </summary>
    [Fact]
    public async Task Accept_ConnectsTheBestCandidateAndAdvances()
    {
        AutoConnectFormController controller = await CreateDefaultControllerAsync();

        controller.Handle(new UiEvent { Kind = "key", Key = "ArrowLeft" });

        // clk_i matches the `clk` signal (the _i suffix is stripped).
        Assert.Equal("clk", controller.GetResult("clk_i"));
        Assert.Equal(1, controller.SelectedIndex);
    }

    /// <summary>Right leaves the port unconnected and advances.</summary>
    [Fact]
    public async Task Reject_LeavesThePortUnconnectedAndAdvances()
    {
        AutoConnectFormController controller = await CreateDefaultControllerAsync();

        controller.Handle(new UiEvent { Kind = "key", Key = "ArrowRight" });

        Assert.Null(controller.GetResult("clk_i"));
        Assert.Equal(1, controller.SelectedIndex);
    }

    /// <summary>
    /// A row state is derived from the current connection and the chosen
    /// result: this is the rule the webview used to hold in <c>stateOf()</c>.
    /// </summary>
    [Theory]
    [InlineData(null, null, UiState.Empty)]
    [InlineData(null, "clk", UiState.Accepted)]
    [InlineData("clk", "clk", UiState.Kept)]
    [InlineData("clk", "other", UiState.Accepted)]
    [InlineData("clk", null, UiState.Rejected)]
    public void StateOf_MatchesTheDesktopWindowRule(string? current, string? result, UiState expected)
    {
        Assert.Equal(expected, AutoConnectFormController.StateOf(current, result));
    }

    /// <summary>
    /// Enter applies the form: the host receives one text edit covering the
    /// instantiation, and the panel is closed.
    /// </summary>
    [Fact]
    public async Task Apply_EmitsOneTextEditAndClosesThePanel()
    {
        AutoConnectFormController controller = await CreateDefaultControllerAsync();

        controller.Handle(new UiEvent { Kind = "key", Key = "ArrowLeft" });   // accept clk_i
        controller.Handle(new UiEvent { Kind = "key", Key = "ArrowLeft" });   // accept data_i
        controller.Handle(new UiEvent { Kind = "key", Key = "ArrowLeft" });   // accept result_o

        UiActionResult result = controller.Handle(new UiEvent { Kind = "key", Key = "Enter" });

        Assert.Null(result.Tree);                       // the panel is going away
        Assert.Contains(result.HostActions, a => a.Kind == "closePanel");

        HostAction edit = Assert.Single(result.HostActions.Where(a => a.Kind == "applyTextEdits"));
        HostTextEdit textEdit = Assert.Single(edit.Edits!);
        Assert.Contains(".clk_i", textEdit.NewText);
        Assert.Contains("( clk )", textEdit.NewText);
        Assert.Contains("( data )", textEdit.NewText);
        Assert.Contains("( result )", textEdit.NewText);
        Assert.Equal(ModuleText.IndexOf("u_child", StringComparison.Ordinal) - "child ".Length, textEdit.Start);
        Assert.True(textEdit.End > textEdit.Start);
    }

    /// <summary>Escape closes without touching the document.</summary>
    [Fact]
    public async Task Escape_ClosesWithoutEditing()
    {
        AutoConnectFormController controller = await CreateDefaultControllerAsync();

        UiActionResult result = controller.Handle(new UiEvent { Kind = "key", Key = "Escape" });

        Assert.Contains(result.HostActions, a => a.Kind == "closePanel");
        Assert.DoesNotContain(result.HostActions, a => a.Kind == "applyTextEdits");
    }

    /// <summary>
    /// Clicking a row selects it; clicking the row's accept button decides that
    /// row (the mouse equivalent the webview offered).
    /// </summary>
    [Fact]
    public async Task Click_SelectsARowAndItsButtonsDecideIt()
    {
        AutoConnectFormController controller = await CreateDefaultControllerAsync();

        controller.Handle(new UiEvent { Kind = "click", NodeId = "select:2" });
        Assert.Equal(2, controller.SelectedIndex);

        controller.Handle(new UiEvent { Kind = "click", NodeId = "accept:2" });
        Assert.Equal("result", controller.GetResult("result_o"));
        // accepting the last row cannot advance past the end
        Assert.Equal(2, controller.SelectedIndex);

        controller.Handle(new UiEvent { Kind = "click", NodeId = "reject:2" });
        Assert.Null(controller.GetResult("result_o"));
    }

    /// <summary>
    /// A row whose existing connection is a bit select keeps it when accepted:
    /// the candidates are whole signal names, so replacing the connection would
    /// silently drop the select. This is the rule the webview held in
    /// <c>keepsExisting()</c> / <c>acceptRow()</c>.
    /// </summary>
    [Fact]
    public async Task Accept_KeepsAnExpressionConnection()
    {
        const string text =
            "module child(input [1:0] d);\n" +
            "endmodule\n" +
            "module top;\n" +
            "  wire [7:0] AAA;\n" +
            "  child u_child(.d(AAA[2:1]));\n" +
            "endmodule\n";

        AutoConnectFormController controller = await CreateControllerAsync(
            CreateProject("ac_keep"), "ac_keep.sv", text);

        Assert.Equal("AAA[2:1]", controller.GetResult("d"));

        controller.Handle(new UiEvent { Kind = "key", Key = "ArrowLeft" });
        // accepted but unchanged: the select survives
        Assert.Equal("AAA[2:1]", controller.GetResult("d"));

        UiActionResult applied = controller.Handle(new UiEvent { Kind = "key", Key = "Enter" });
        HostAction edit = Assert.Single(applied.HostActions.Where(a => a.Kind == "applyTextEdits"));
        Assert.Contains("AAA[2:1]", Assert.Single(edit.Edits!).NewText);
    }

    /// <summary>
    /// A form with no rows still renders and can be closed; nothing may throw.
    /// </summary>
    [Fact]
    public async Task WithoutAnInstantiation_TheFormExplainsItself()
    {
        const string text = "module top;\n  wire a;\nendmodule\n";
        SystemVerilogCore.Verilog.ParsedDocument parsed =
            await ParseAsync(CreateProject("ac_empty"), "ac_empty.sv", text);

        AutoConnectFormController controller = new(parsed, 12);

        Assert.Equal(0, controller.RowCount);
        Assert.NotNull(controller.Message);

        List<string> texts = Flatten(controller.Build()).OfType<UiText>().Select(t => t.Text).ToList();
        Assert.Contains(controller.Message!, texts);

        // Closing works even with no rows.
        UiActionResult result = controller.Handle(new UiEvent { Kind = "click", NodeId = "cancel" });
        Assert.Contains(result.HostActions, a => a.Kind == "closePanel");
    }

    /// <summary>
    /// An event that no node owns must not throw and must not change the tree.
    /// A server-described form runs inside the language server, so a stray
    /// event may never take the process down.
    /// </summary>
    [Fact]
    public async Task UnknownEvents_AreIgnored()
    {
        AutoConnectFormController controller = await CreateDefaultControllerAsync();

        UiActionResult unknownKind = controller.Handle(new UiEvent { Kind = "wat" });
        Assert.NotNull(unknownKind.Tree);
        Assert.Equal(0, controller.SelectedIndex);

        UiActionResult unknownNode = controller.Handle(new UiEvent { Kind = "click", NodeId = "no-such-node" });
        Assert.NotNull(unknownNode.Tree);

        UiActionResult unknownKey = controller.Handle(new UiEvent { Kind = "key", Key = "F7" });
        Assert.NotNull(unknownKey.Tree);
        Assert.Equal(0, controller.SelectedIndex);
    }

    /// <summary>
    /// The tree is JSON round-trippable: the client receives it as JSON, so the
    /// polymorphic discriminator and the enum names must survive serialization.
    /// </summary>
    [Fact]
    public async Task Build_SerialisesToTheDocumentedWireShape()
    {
        AutoConnectFormController controller = await CreateDefaultControllerAsync();

        string json = JsonSerializer.Serialize(controller.Build());
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        Assert.Equal("stack", root.GetProperty("type").GetString());
        Assert.True(root.TryGetProperty("children", out JsonElement children));
        Assert.True(children.GetArrayLength() > 0);

        // Buttons carry the handler id the client echoes back.
        List<JsonElement> buttons = new();
        Collect(children, "button", buttons);
        Assert.NotEmpty(buttons);
        Assert.Contains(buttons, b => b.GetProperty("onClick").GetString() == "apply");
        Assert.Contains(buttons, b => b.GetProperty("onClick").GetString() == "cancel");

        // Rows carry their semantic state (the webview used to derive it).
        List<JsonElement> rows = new();
        Collect(children, "stack", rows);
        Assert.Contains(rows, r => r.TryGetProperty("state", out JsonElement s)
            && s.GetString() == "empty");
    }

    /// <summary>
    /// The legacy <c>rtl/autoConnect</c> request keeps answering: Phase 3 builds
    /// the new <c>rtl/ui/*</c> requests on top of the same model, so the old
    /// wire shape must not change while the migration is in flight.
    /// </summary>
    [Fact]
    public void LegacyAutoConnectRequest_StillListsThePorts()
    {
        string uri = WriteFile("ac_legacy.sv", ModuleText);
        LspHandler handler = CreateInitializedHandler();
        DidOpen(handler, uri, ModuleText);

        JsonElement result = Request(handler, "rtl/autoConnect", new
        {
            textDocument = new { uri },
            position = new { line = InstantiationLine, character = 10 },
        });

        Assert.Equal("child", result.GetProperty("moduleName").GetString());
        Assert.Equal("u_child", result.GetProperty("instanceName").GetString());
        Assert.Equal(3, result.GetProperty("ports").GetArrayLength());
    }

    // ------------------------------------------------------------------
    // small helpers
    // ------------------------------------------------------------------

    private static IEnumerable<UiNode> Flatten(UiNode node)
    {
        yield return node;
        if (node is not UiStack stack) yield break;
        foreach (UiNode child in stack.Children)
        {
            foreach (UiNode descendant in Flatten(child)) yield return descendant;
        }
    }

    private static void Collect(JsonElement parent, string type, List<JsonElement> found)
    {
        if (parent.ValueKind != JsonValueKind.Array) return;
        foreach (JsonElement node in parent.EnumerateArray())
        {
            if (node.TryGetProperty("type", out JsonElement t)
                && t.GetString() == type)
            {
                found.Add(node);
            }
            if (node.TryGetProperty("children", out JsonElement children))
            {
                Collect(children, type, found);
            }
        }
    }
}
