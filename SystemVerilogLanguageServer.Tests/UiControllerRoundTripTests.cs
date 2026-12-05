using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using SystemVerilogCore.Ui;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The desktop editor renders the same <see cref="UiNode"/> tree as the webview.
///
/// <para>
/// It used to render once, in the constructor, and then only forward events to
/// the controller — so pressing a key changed the controller's state but the
/// window kept showing the old tree ("キー入力が反応しません"). The renderer must
/// rebuild after every interaction, which is what these tests pin. They run
/// against the controller (UI free), not Avalonia, so they work headless.
/// </para>
/// </summary>
public class UiControllerRoundTripTests : IDisposable
{
    private readonly string _root;

    public UiControllerRoundTripTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_uiround_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
    }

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

    private static async Task<SystemVerilogCore.Verilog.ParsedDocument> ParseAsync(
        CodeEditor2.Data.Project project, string relativePath, string text)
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

    private const string ModuleText =
        "module child(input clk_i, input [7:0] data_i, output [7:0] result_o);\n" +
        "endmodule\n" +
        "module top;\n" +
        "  wire clk;\n" +
        "  wire [7:0] data;\n" +
        "  wire [7:0] result;\n" +
        "  child u_child();\n" +
        "endmodule\n";

    private static List<UiNode> Flatten(UiNode node)
    {
        List<UiNode> all = new() { node };
        if (node is UiStack stack)
        {
            foreach (UiNode child in stack.Children) all.AddRange(Flatten(child));
        }
        return all;
    }

    /// <summary>The marker text tells which row the keyboard is on.</summary>
    private static string MarkerOf(UiNode tree)
    {
        UiText marker = Flatten(tree).OfType<UiText>().First(t => t.Id == "marker:0");
        return marker.Text;
    }

    /// <summary>
    /// The tree the controller returns after a key differs from the one before:
    /// this is the change the desktop window failed to show, because it never
    /// re-rendered.
    /// </summary>
    [Fact]
    public async Task EveryKeyReturnsANewTreeThatReflectsTheMove()
    {
        SystemVerilogCore.Verilog.ParsedDocument parsed =
            await ParseAsync(CreateProject("uiround"), "uiround.sv", ModuleText);
        int index = ModuleText.IndexOf("u_child", StringComparison.Ordinal);

        SystemVerilogCore.Snippets.AutoConnect.AutoConnectFormController controller = new(
            parsed, index, resolveIndex: () => index, getIndent: _ => "  ");

        UiNode before = controller.Build();
        // Row 0 is selected: its marker is the triangle, row 1 has none.
        Assert.Equal("\u25b6", MarkerOf(before));

        UiActionResult moved = controller.Handle(new UiEvent { Kind = "key", Key = "ArrowDown" });

        // A tree must come back, and it must be different: the renderer only has
        // the tree to repaint from.
        Assert.NotNull(moved.Tree);
        Assert.Equal(string.Empty, MarkerOf(moved.Tree!));

        UiNode row1Before = Flatten(before).OfType<UiStack>().First(s => s.Id == "select:1");
        UiNode row1After = Flatten(moved.Tree!).OfType<UiStack>().First(s => s.Id == "select:1");
        Assert.NotEqual(row1Before.Style, row1After.Style);
        Assert.Equal(UiStyle.Selected, row1After.Style);
    }

    /// <summary>
    /// Accepting a row changes the connection shown in the tree, so a re-render
    /// is what makes the key feel like it did something.
    /// </summary>
    [Fact]
    public async Task AcceptReturnsATreeWithTheNewConnection()
    {
        SystemVerilogCore.Verilog.ParsedDocument parsed =
            await ParseAsync(CreateProject("uiround2"), "uiround2.sv", ModuleText);
        int index = ModuleText.IndexOf("u_child", StringComparison.Ordinal);

        SystemVerilogCore.Snippets.AutoConnect.AutoConnectFormController controller = new(
            parsed, index, resolveIndex: () => index, getIndent: _ => "  ");

        List<string> before = Flatten(controller.Build()).OfType<UiText>().Select(t => t.Text).ToList();
        Assert.Contains(".clk_i() \u2192 clk", before);

        UiActionResult accepted = controller.Handle(new UiEvent { Kind = "key", Key = "ArrowLeft" });

        Assert.NotNull(accepted.Tree);
        List<string> after = Flatten(accepted.Tree!).OfType<UiText>().Select(t => t.Text).ToList();
        // The row now shows the connection it will write, and its state changed.
        Assert.Contains(".clk_i(clk)", after);
        Assert.DoesNotContain(".clk_i() \u2192 clk", after);

        UiStack row = Flatten(accepted.Tree!).OfType<UiStack>().First(s => s.Id == "select:0");
        Assert.Equal(UiState.Accepted, row.State);
    }

    /// <summary>
    /// Escape returns no tree and asks for the panel to close: a renderer must
    /// not try to rebuild from a null tree.
    /// </summary>
    [Fact]
    public async Task ClosingReturnsNoTree()
    {
        SystemVerilogCore.Verilog.ParsedDocument parsed =
            await ParseAsync(CreateProject("uiround3"), "uiround3.sv", ModuleText);
        int index = ModuleText.IndexOf("u_child", StringComparison.Ordinal);

        SystemVerilogCore.Snippets.AutoConnect.AutoConnectFormController controller = new(
            parsed, index, resolveIndex: () => index, getIndent: _ => "  ");
        controller.Build();

        UiActionResult closed = controller.Handle(new UiEvent { Kind = "key", Key = "Escape" });

        Assert.Null(closed.Tree);
        Assert.Contains(closed.HostActions, a => a.Kind == "closePanel");
    }

    /// <summary>
    /// The serialised tree must carry the state the renderer keys its CSS on.
    /// A missing / misspelled value renders an uncoloured row.
    /// </summary>
    [Fact]
    public async Task TreeSerialisesStateAndStyleInTheRendererVocabulary()
    {
        SystemVerilogCore.Verilog.ParsedDocument parsed =
            await ParseAsync(CreateProject("uiround4"), "uiround4.sv", ModuleText);
        int index = ModuleText.IndexOf("u_child", StringComparison.Ordinal);

        SystemVerilogCore.Snippets.AutoConnect.AutoConnectFormController controller = new(
            parsed, index, resolveIndex: () => index, getIndent: _ => "  ");

        string json = JsonSerializer.Serialize(controller.Build());
        using JsonDocument doc = JsonDocument.Parse(json);

        // Selected row: style "selected" (the renderer adds .selected + .row).
        Assert.Contains("\"style\":\"selected\"", json);
        // Unconnected rows: state "empty" (the renderer adds .state-empty).
        Assert.Contains("\"state\":\"empty\"", json);
        // The apply button is primary.
        Assert.Contains("\"style\":\"primary\"", json);
    }
}
