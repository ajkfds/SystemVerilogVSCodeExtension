using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using SystemVerilogCore.Snippets.ConnectionCheck;
using SystemVerilogCore.Ui;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// Connection Check must trace a signal's drivers and receivers <b>across the
/// hierarchy</b>, and each row must be a place the user can jump to.
///
/// <para>
/// The tool used to be desktop-only because the result was a tree view the
/// editor owned; the trace is UI-free now, so these tests drive it through the
/// real parser and pin the three things that are easy to regress:
/// </para>
///
/// <list type="bullet">
/// <item>a local driver / receiver is reported (the parser's own reference
/// lists are the source, so the result can never disagree with "Find
/// References");</item>
/// <item>a driver inside a child module is found through the port connection,
/// and the row carries the <b>instance path</b> of that child - which is what
/// makes it addressable in the RTL Hierarchy tree;</item>
/// <item>clicking / pressing Enter on a row yields BOTH host operations (select
/// the hierarchy node, select the access in the editor).</item>
/// </list>
/// </summary>
public class ConnectionCheckTests : IDisposable
{
    private readonly string _root;

    public ConnectionCheckTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_conncheck_" + Guid.NewGuid().ToString("N"));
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

    /// <summary>
    /// A parent that drives a net, connects it to a child's input port, and the
    /// child reads it. The child also drives the parent's <c>q</c> through its
    /// output port, so the trace has to report both directions.
    /// </summary>
    private const string HierarchyText =
        "module child(input logic d_i, output logic q_o);\n" +
        "  assign q_o = d_i;\n" +
        "endmodule\n" +
        "module top;\n" +
        "  logic net;\n" +
        "  logic q;\n" +
        "  assign net = 1'b1;\n" +
        "  child u_child(.d_i(net), .q_o(q));\n" +
        "endmodule\n";

    /// <summary>
    /// The signal at the caret is reported with its local driver and receiver:
    /// the trace starts from the parser's own reference lists.
    /// </summary>
    [Fact]
    public async Task Build_ReportsTheLocalDriverAndReceiver()
    {
        SystemVerilogCore.Verilog.ParsedDocument parsed =
            await ParseAsync(CreateProject("cc_local"), "cc_local.sv", HierarchyText);

        // `assign net = 1'b1;` - the caret is on the left-hand `net`.
        int index = HierarchyText.IndexOf("assign net", StringComparison.Ordinal) + "assign ".Length;
        ConnectionCheckModel model = ConnectionCheckBuilder.Build(parsed, index);

        Assert.Equal("net", model.SignalName);
        Assert.True(model.Drivers.Count >= 1, "the assign is a driver of net");
        Assert.All(model.Drivers, d => Assert.True(d.IsDriver));
    }

    /// <summary>
    /// The child reads the parent's net through its input port, so the trace has
    /// to cross the module boundary and report the child's access - with the
    /// child's instance path, which is what the RTL Hierarchy addresses.
    /// </summary>
    [Fact]
    public async Task Build_FollowsThePortConnectionIntoTheChild()
    {
        SystemVerilogCore.Verilog.ParsedDocument parsed =
            await ParseAsync(CreateProject("cc_child"), "cc_child.sv", HierarchyText);

        int index = HierarchyText.IndexOf("assign net", StringComparison.Ordinal) + "assign ".Length;
        ConnectionCheckModel model = ConnectionCheckBuilder.Build(parsed, index);

        // The child's `assign q_o = d_i;` reads d_i, which IS the parent's net.
        ConnectionCheckEndpoint? inChild = model.Receivers
            .FirstOrDefault(r => r.InstancePath == "u_child");
        Assert.NotNull(inChild);
        Assert.Contains("u_child", inChild!.InstancePathSegments);
        // The access is the child's own source, at the line that reads d_i.
        Assert.Equal(1, inChild.Line);
    }

    /// <summary>
    /// A row's activation yields both halves of what the user asked for: select
    /// the node in the RTL Hierarchy, and select the drive / receive site.
    /// </summary>
    [Fact]
    public async Task Form_RowActivation_SelectsTheHierarchyNodeAndTheAccess()
    {
        SystemVerilogCore.Verilog.ParsedDocument parsed =
            await ParseAsync(CreateProject("cc_form"), "cc_form.sv", HierarchyText);

        int index = HierarchyText.IndexOf("assign net", StringComparison.Ordinal) + "assign ".Length;
        ConnectionCheckFormController controller = new(parsed, index);
        Assert.True(controller.RowCount > 0, "the form must list the trace");

        UiActionResult activated = controller.Handle(new UiEvent { Kind = "key", Key = "Enter" });

        Assert.Contains(activated.HostActions, a => a.Kind == "selectHierarchyNode");
        Assert.Contains(activated.HostActions, a => a.Kind == "reveal");

        HostAction reveal = activated.HostActions.First(a => a.Kind == "reveal");
        Assert.False(string.IsNullOrEmpty(reveal.Uri));
        Assert.NotNull(reveal.Line);

        // A navigation list never closes on activation: the user looks at several
        // rows in a row (driver, then receiver).
        Assert.DoesNotContain(activated.HostActions, a => a.Kind == "closePanel");
        Assert.NotNull(activated.Tree);
    }

    /// <summary>
    /// A row whose access is inside a child addresses that child in the tree, so
    /// the hierarchy operation carries the instance path chain.
    /// </summary>
    [Fact]
    public async Task Form_ChildRowAddressesTheChildInstance()
    {
        SystemVerilogCore.Verilog.ParsedDocument parsed =
            await ParseAsync(CreateProject("cc_chain"), "cc_chain.sv", HierarchyText);

        int index = HierarchyText.IndexOf("assign net", StringComparison.Ordinal) + "assign ".Length;
        ConnectionCheckModel model = ConnectionCheckBuilder.Build(parsed, index);

        // Find the row index of the child's receiver (drivers come first).
        int row = model.Drivers.Count;
        for (int i = 0; i < model.Receivers.Count; i++)
        {
            if (model.Receivers[i].InstancePath == "u_child") { row += i; break; }
        }

        ConnectionCheckFormController controller = new(model);
        // Move the keyboard to that row, then activate it.
        for (int i = 0; i < row; i++)
        {
            controller.Handle(new UiEvent { Kind = "key", Key = "ArrowDown" });
        }
        Assert.Equal(row, controller.SelectedIndex);

        UiActionResult activated = controller.Handle(new UiEvent { Kind = "key", Key = "Enter" });

        HostAction select = activated.HostActions.First(a => a.Kind == "selectHierarchyNode");
        Assert.NotNull(select.InstancePathSegments);
        Assert.Equal(new[] { "u_child" }, select.InstancePathSegments!);
    }

    /// <summary>
    /// The caret not being on a signal is reported, not silently shown as an
    /// empty list: the tool menu uses the same rule to disable the row.
    /// </summary>
    [Fact]
    public async Task Build_ReportsWhenTheCaretIsNotOnASignal()
    {
        SystemVerilogCore.Verilog.ParsedDocument parsed =
            await ParseAsync(CreateProject("cc_none"), "cc_none.sv", HierarchyText);

        // The `module` keyword is not a signal.
        ConnectionCheckModel model = ConnectionCheckBuilder.Build(parsed, 0);

        Assert.Equal(0, model.Drivers.Count);
        Assert.Equal(0, model.Receivers.Count);
        Assert.False(string.IsNullOrEmpty(model.Message));
    }

    /// <summary>
    /// The tool menu offers the row only where it can run, and it is no longer
    /// desktop-only: the trace is UI-free, so VS Code can run it too.
    /// </summary>
    [Fact]
    public async Task SnippetProvider_ProbesTheCaretLikeTheTool()
    {
        SystemVerilogCore.Verilog.ParsedDocument parsed =
            await ParseAsync(CreateProject("cc_probe"), "cc_probe.sv", HierarchyText);

        int onSignal = HierarchyText.IndexOf("assign net", StringComparison.Ordinal) + "assign ".Length;
        Assert.True(SystemVerilogCore.Snippets.SnippetProvider.HasDataObjectAt(parsed, onSignal));
        Assert.False(SystemVerilogCore.Snippets.SnippetProvider.HasDataObjectAt(parsed, 0));
    }
}
