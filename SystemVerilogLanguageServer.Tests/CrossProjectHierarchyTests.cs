using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// A hierarchy node whose instantiation resolves into <b>another project</b>
/// (<c>// @project &lt;name&gt;</c>) must be visually distinguishable: the
/// desktop editor's NavigatePanel draws its label red, and the VS Code tree has
/// to do the same.
///
/// <para>
/// The colour itself must never cross the wire. VS Code follows the user's theme
/// through a <c>ThemeColor</c> id and the desktop editor through a brush, so the
/// server reports a <b>semantic</b> name (<c>crossProject</c>) and each host maps
/// it. That is the same rule the server-described forms follow
/// (<c>UiStyle</c>), and it is what these tests pin: the decision (is this node
/// cross-project?) is made once, in C#, and only its meaning is sent.
/// </para>
///
/// <para>
/// The tree is the case that matters because it is the only place the boundary is
/// visible: a cross-project instantiation points at a module that is not part of
/// this project's compile set, and a user who cannot see that reads the
/// hierarchy as one design.
/// </para>
/// </summary>
public class CrossProjectHierarchyTests : IDisposable
{
    private readonly string _rootA;
    private readonly string _rootB;

    /// <summary>
    /// The cross-project source. The annotation is written AFTER the instantiated
    /// module name (<c>borrowed // @project projB</c>), because that is the
    /// comment the parser reads: <c>WordScanner.GetNextComment()</c> returns the
    /// comment that follows the identifier. A comment on the line ABOVE the
    /// statement is not seen at all, so writing it there silently produces a
    /// local (and failing) instantiation.
    /// </summary>
    private const string CrossProjectTopText =
        "module top;\n" +
        "  borrowed // @project projB\n" +
        "  u_borrowed();\n" +
        "endmodule\n";

    public CrossProjectHierarchyTests()
    {
        // Two workspace folders = two projects (the namespace unit). A module in
        // B is only reachable from A through `// @project <folder name>`.
        string parent = Path.Combine(Path.GetTempPath(), "svlsp_xproj_" + Guid.NewGuid().ToString("N"));
        _rootA = Path.Combine(parent, "projA");
        _rootB = Path.Combine(parent, "projB");
        Directory.CreateDirectory(_rootA);
        Directory.CreateDirectory(_rootB);
    }

    public void Dispose()
    {
        try { Directory.Delete(Path.GetDirectoryName(_rootA)!, true); } catch { /* best effort */ }
    }

    /// <summary>Initializes a handler with BOTH workspace folders open.</summary>
    private LspHandler CreateHandler()
    {
        LspHandler handler = new(new InMemorySystemVerilogCore());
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

    private static JsonElement Request(LspHandler handler, string method, object parameters)
    {
        string json = JsonSerializer.Serialize(parameters);
        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.True(handler.TryHandleRequest(method, doc.RootElement, default, out object? result),
            method + " was not handled");
        return JsonDocument.Parse(JsonSerializer.Serialize(result)).RootElement.Clone();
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

    private static JsonElement FindNode(JsonElement result, string label)
    {
        foreach (JsonElement node in result.GetProperty("nodes").EnumerateArray())
        {
            if (node.GetProperty("label").GetString() == label) return node;
        }
        throw new Xunit.Sdk.XunitException(
            "node '" + label + "' not found; got: "
            + string.Join(", ", result.GetProperty("nodes").EnumerateArray()
                .Select(n => n.GetProperty("label").GetString())));
    }

    /// <summary>
    /// True when the node carries a label style at all (a JSON string). A null /
    /// absent property means "the normal foreground".
    /// </summary>
    private static bool HasLabelStyle(JsonElement node)
        => node.TryGetProperty("labelStyle", out JsonElement style)
           && style.ValueKind == JsonValueKind.String;

    /// <summary>
    /// A local instantiation must NOT be marked: the label colour is the signal
    /// that something points outside the project, so a false positive would make
    /// the marking meaningless.
    /// </summary>
    [Fact]
    public void LocalInstance_HasNoLabelStyle()
    {
        File.WriteAllText(Path.Combine(_rootA, "leaf.sv"), "module leaf; endmodule\n");
        string topPath = Path.Combine(_rootA, "top.sv");
        const string topText = "module top; leaf u_leaf(); endmodule\n";
        File.WriteAllText(topPath, topText);

        LspHandler handler = CreateHandler();
        DidOpen(handler, topPath, topText);

        JsonElement node = FindNode(ExpandFile(handler, topPath), "u_leaf");
        Assert.False(HasLabelStyle(node),
            "a local instance must not be marked as cross-project");
    }

    /// <summary>
    /// An instantiation that names another project must carry the semantic
    /// <c>crossProject</c> style, so both hosts can colour its label.
    /// </summary>
    [Fact]
    public void CrossProjectInstance_CarriesTheCrossProjectLabelStyle()
    {
        File.WriteAllText(Path.Combine(_rootB, "borrowed.sv"), "module borrowed; endmodule\n");
        string topPath = Path.Combine(_rootA, "top.sv");
        File.WriteAllText(topPath, CrossProjectTopText);

        LspHandler handler = CreateHandler();
        DidOpen(handler, topPath, CrossProjectTopText);

        JsonElement node = FindNode(ExpandFile(handler, topPath), "u_borrowed");
        Assert.Equal("crossProject", node.GetProperty("labelStyle").GetString());
    }

    /// <summary>
    /// The two kinds must be distinguishable in ONE response: a file that
    /// instantiates one local and one cross-project module marks only the second.
    /// </summary>
    [Fact]
    public void MixedInstances_MarkOnlyTheCrossProjectOne()
    {
        File.WriteAllText(Path.Combine(_rootA, "local_mod.sv"), "module local_mod; endmodule\n");
        File.WriteAllText(Path.Combine(_rootB, "borrowed.sv"), "module borrowed; endmodule\n");
        string topPath = Path.Combine(_rootA, "top.sv");
        const string topText =
            "module top;\n" +
            "  local_mod u_local();\n" +
            "  borrowed // @project projB\n" +
            "  u_borrowed();\n" +
            "endmodule\n";
        File.WriteAllText(topPath, topText);

        LspHandler handler = CreateHandler();
        DidOpen(handler, topPath, topText);

        JsonElement result = ExpandFile(handler, topPath);
        JsonElement local = FindNode(result, "u_local");
        JsonElement borrowed = FindNode(result, "u_borrowed");

        Assert.False(HasLabelStyle(local), "the local instance must stay unmarked");
        Assert.Equal("crossProject", borrowed.GetProperty("labelStyle").GetString());
    }

    /// <summary>
    /// The style must be a NAME, never a colour: a host maps it onto its own
    /// palette, which is what keeps the tree theme-aware.
    /// </summary>
    [Fact]
    public void LabelStyle_IsSemantic_NotAColour()
    {
        File.WriteAllText(Path.Combine(_rootB, "borrowed.sv"), "module borrowed; endmodule\n");
        string topPath = Path.Combine(_rootA, "top.sv");
        File.WriteAllText(topPath, CrossProjectTopText);

        LspHandler handler = CreateHandler();
        DidOpen(handler, topPath, CrossProjectTopText);

        string style = FindNode(ExpandFile(handler, topPath), "u_borrowed")
            .GetProperty("labelStyle").GetString()!;

        Assert.Equal("crossProject", style);
        // no "#RRGGBB" and no "rgb(...)": a colour must not leak through
        Assert.DoesNotContain("#", style);
        Assert.DoesNotContain("(", style);
    }
}
