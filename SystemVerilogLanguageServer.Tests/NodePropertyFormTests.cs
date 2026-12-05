using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using SystemVerilogCore.Menus;
using SystemVerilogCore.Ui;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The Property row answers with a <b>form</b>, not a text dump.
///
/// <para>
/// It used to return a block of text that the client opened as a read-only
/// document, which is a different presentation in every host and cannot be
/// interacted with. The properties are now described with the same
/// <see cref="UiSelectionForm"/> the auto-connect snippet uses, so
/// <see cref="UiSelectionFormController"/> owns the keyboard model, the states and
/// the wire shape - there is no second engine and no second presentation.
/// </para>
///
/// <para>
/// The form is a <b>navigation list</b> (it sets
/// <see cref="UiSelectionForm.Activate"/>): properties are facts, not decisions, so
/// it renders read-only - no accept / reject buttons, no apply button - and closes
/// with Escape.
/// </para>
/// </summary>
public class NodePropertyFormTests
{
    private static NavigateNodeMenuContext FileContext() => new()
    {
        Kind = HierarchyMenuCatalog.AppliesTo.File,
        NodeLabel = "top.sv",
        WorkspaceRelativePath = "src/rtl/top.sv",
        FsPath = System.IO.Path.Combine("root", "src", "rtl", "top.sv"),
        DirPath = System.IO.Path.Combine("root", "src", "rtl"),
    };

    private static List<UiNode> Flatten(UiNode node)
    {
        List<UiNode> all = new() { node };
        if (node is UiStack stack)
        {
            foreach (UiNode child in stack.Children) all.AddRange(Flatten(child));
        }
        return all;
    }

    private static List<string> RowTexts(UiNode tree)
        => Flatten(tree).OfType<UiText>()
            .Where(t => t.Id != null && t.Id.StartsWith("expr:"))
            .Select(t => t.Text)
            .ToList();

    /// <summary>
    /// The row answers with a form KIND instead of text, so the client opens the
    /// form rather than a document.
    /// </summary>
    [Fact]
    public void PropertyRow_AnswersWithAFormKind()
    {
        NavigateNodeMenuBuilder.InvokeResult result =
            NavigateNodeMenuBuilder.Invoke(
                HierarchyMenuCatalog.MenuId.ShowProperty, FileContext(), null);

        Assert.Equal(NodePropertyFormBuilder.FormKind, result.FormKind);
        // No text: that is what tells the client "open a form".
        Assert.True(string.IsNullOrEmpty(result.Text));
        // Nothing else is claimed either.
        Assert.Null(result.Operation);
        Assert.Null(result.ClipboardText);
        Assert.Null(result.Message);
    }

    /// <summary>
    /// The form lists the node's facts as <c>name: value</c> rows, and it is a
    /// read-only list: no accept / reject buttons, no apply button.
    /// </summary>
    [Fact]
    public void Form_ListsTheNodeFactsReadOnly()
    {
        UiSelectionForm form = NodePropertyFormBuilder.Describe(FileContext());
        UiSelectionFormController controller = new(form);

        List<string> rows = RowTexts(controller.Build());

        Assert.Contains("kind: file", rows);
        Assert.Contains("label: top.sv", rows);
        Assert.Contains("path: src/rtl/top.sv", rows);

        // A navigation list draws no per-row decision and no apply button.
        List<UiNode> nodes = Flatten(controller.Build());
        Assert.DoesNotContain(nodes, n => n.Id == "accept:0");
        Assert.DoesNotContain(nodes, n => n.Id == "reject:0");
        Assert.DoesNotContain(nodes, n => n.Id == "apply");
    }

    /// <summary>
    /// Every node kind gets a form: the row is offered for a project, a folder, a
    /// file, an instance, a header and a package, so the form must not require a
    /// parse result to be useful.
    /// </summary>
    [Theory]
    [InlineData(HierarchyMenuCatalog.AppliesTo.Project, "project")]
    [InlineData(HierarchyMenuCatalog.AppliesTo.Folder, "folder")]
    [InlineData(HierarchyMenuCatalog.AppliesTo.File, "file")]
    [InlineData(HierarchyMenuCatalog.AppliesTo.Instance, "instance")]
    [InlineData(HierarchyMenuCatalog.AppliesTo.Header, "header")]
    [InlineData(HierarchyMenuCatalog.AppliesTo.Package, "package")]
    public void Form_DescribesEveryNodeKind(HierarchyMenuCatalog.AppliesTo kind, string expected)
    {
        UiSelectionForm form = NodePropertyFormBuilder.Describe(new NavigateNodeMenuContext
        {
            Kind = kind,
            NodeLabel = "node",
            WorkspaceRelativePath = "a.sv",
        });

        List<string> rows = RowTexts(new UiSelectionFormController(form).Build());
        Assert.Contains("kind: " + expected, rows);
        Assert.Contains("label: node", rows);
    }

    /// <summary>
    /// A node whose file could not be resolved reports no parse facts at all: "0
    /// errors" on a file nobody parsed is a lie the user cannot tell apart from a
    /// clean file.
    /// </summary>
    [Fact]
    public void Form_InventsNoParseFacts()
    {
        UiSelectionForm form = NodePropertyFormBuilder.Describe(new NavigateNodeMenuContext
        {
            Kind = HierarchyMenuCatalog.AppliesTo.File,
            NodeLabel = "top.sv",
            // No File: the host could not resolve it.
        });

        List<string> rows = RowTexts(new UiSelectionFormController(form).Build());

        Assert.DoesNotContain(rows, r => r.StartsWith("errors:", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, r => r.StartsWith("warnings:", StringComparison.Ordinal));
    }

    /// <summary>
    /// The form is opened through the SAME request as auto-connect
    /// (<c>rtl/ui/open</c>), so the client needs no new form path: it forwards the
    /// kind and the node description and renders whatever rows come back.
    /// </summary>
    [Fact]
    public void UiOpen_ServesThePropertyFormForANode()
    {
        LspHandler handler = new(new InMemorySystemVerilogCore());

        JsonElement opened = Request(handler, "rtl/ui/open", new
        {
            kind = NodePropertyFormBuilder.FormKind,
            nodeKind = "file",
            label = "top.sv",
            relativePath = "src/rtl/top.sv",
            fsPath = System.IO.Path.Combine("root", "src", "rtl", "top.sv"),
        });

        Assert.False(string.IsNullOrEmpty(opened.GetProperty("panelId").GetString()));
        Assert.Contains("top.sv", opened.GetProperty("title").GetString());
        Assert.Equal("stack", opened.GetProperty("tree").GetProperty("type").GetString());

        // The rows are the node's facts, rendered by the shared renderer.
        string tree = opened.GetProperty("tree").GetRawText();
        Assert.Contains("kind: file", tree);
        Assert.Contains("top.sv", tree);
    }

    /// <summary>
    /// The menu row echoes the node back, so the client can open the form for
    /// exactly the node it invoked the row on.
    /// </summary>
    [Fact]
    public void HierarchyMenuInvoke_EchoesTheNodeForTheForm()
    {
        LspHandler handler = new(new InMemorySystemVerilogCore());

        JsonElement result = Request(handler, "rtl/hierarchyMenuInvoke", new
        {
            id = HierarchyMenuCatalog.MenuId.ShowProperty,
            kind = "file",
            label = "top.sv",
            relativePath = "src/rtl/top.sv",
            fsPath = System.IO.Path.Combine("root", "src", "rtl", "top.sv"),
        });

        Assert.Equal(NodePropertyFormBuilder.FormKind, result.GetProperty("formKind").GetString());

        JsonElement node = result.GetProperty("node");
        Assert.Equal("file", node.GetProperty("nodeKind").GetString());
        Assert.Equal("top.sv", node.GetProperty("label").GetString());
        Assert.Equal("src/rtl/top.sv", node.GetProperty("relativePath").GetString());
    }

    /// <summary>
    /// A row that answers with text does NOT carry a node: the client must not be
    /// able to confuse the two shapes.
    /// </summary>
    [Fact]
    public void HierarchyMenuInvoke_TextRowsCarryNoFormKind()
    {
        LspHandler handler = new(new InMemorySystemVerilogCore());

        JsonElement result = Request(handler, "rtl/hierarchyMenuInvoke", new
        {
            id = HierarchyMenuCatalog.MenuId.CopyPath,
            kind = "file",
            label = "top.sv",
            relativePath = "src/rtl/top.sv",
        });

        Assert.Equal(JsonValueKind.Null, result.GetProperty("formKind").ValueKind);
        Assert.Equal(JsonValueKind.Null, result.GetProperty("node").ValueKind);
        Assert.Equal("src/rtl/top.sv", result.GetProperty("clipboardText").GetString());
    }

    /// <summary>Escape closes the form without asking the client to do anything else.</summary>
    [Fact]
    public void Form_ClosesOnEscape()
    {
        UiSelectionFormController controller = new(NodePropertyFormBuilder.Describe(FileContext()));

        UiActionResult result = controller.Handle(new UiEvent { Kind = "key", Key = "Escape" });

        Assert.Contains(result.HostActions, a => a.Kind == "closePanel");
        Assert.DoesNotContain(result.HostActions, a => a.Kind == "applyTextEdits");
    }

    private static JsonElement Request(LspHandler handler, string method, object parameters)
    {
        string json = JsonSerializer.Serialize(parameters);
        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.True(handler.TryHandleRequest(method, doc.RootElement, default, out object? result),
            method + " was not handled");
        return JsonDocument.Parse(JsonSerializer.Serialize(result)).RootElement.Clone();
    }
}
