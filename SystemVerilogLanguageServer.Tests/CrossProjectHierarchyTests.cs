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
        => CreateHandler(new LspServerOptions());

    /// <summary>
    /// Initializes a handler with BOTH workspace folders open and
    /// <paramref name="options"/> applied.
    ///
    /// <para>
    /// The options matter for the index-only case: a workspace at or below
    /// <see cref="LspServerOptions.MaxEagerParseFiles"/> is fully parsed during
    /// <c>initialize</c>, so every dependency is already built before any edit
    /// arrives. Only above that threshold is a dependency left index-only - the
    /// state in which resolving it is what parses it.
    /// </para>
    /// </summary>
    private LspHandler CreateHandler(LspServerOptions options)
    {
        LspHandler handler = new(new InMemorySystemVerilogCore()) { Options = options };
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
        // The scan / index / parse run in the background now, so a test that
        // asked for the tree right away would be asserting on an unread
        // workspace. See WorkspacePreparationTestWait.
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
    /// Saving a file that instantiates a cross-project module must NOT drop the
    /// child node, not even for a moment.
    ///
    /// <para>
    /// The reported symptom was that Ctrl+S made the child of a
    /// <c>// @project</c> instantiation vanish from the RTL Hierarchy and then
    /// come back. A save re-parses the file (<c>didSave</c> →
    /// <c>Rebuild</c>), and the re-parse has to leave the cross-project
    /// resolution exactly as it was: the instantiated module lives in ANOTHER
    /// project's definition name space, so anything the re-parse does to that
    /// table (or to the target file's parse result) makes the node unresolvable
    /// and the tree builder skips it.
    /// </para>
    /// </summary>
    [Fact]
    public void SavingTheFile_KeepsTheCrossProjectChild()
    {
        File.WriteAllText(Path.Combine(_rootB, "borrowed.sv"), "module borrowed; endmodule\n");
        string topPath = Path.Combine(_rootA, "top.sv");
        File.WriteAllText(topPath, CrossProjectTopText);

        LspHandler handler = CreateHandler();
        DidOpen(handler, topPath, CrossProjectTopText);

        // The node is there before the save.
        FindNode(ExpandFile(handler, topPath), "u_borrowed");

        // Ctrl+S: the client sends didSave with the current text.
        string uri = new Uri(topPath).AbsoluteUri;
        SendNotification(handler, "textDocument/didSave", new
        {
            textDocument = new { uri },
            text = CrossProjectTopText,
        });

        // ... and it must still be there afterwards.
        JsonElement after = ExpandFile(handler, topPath);
        FindNode(after, "u_borrowed");
        Assert.Equal("crossProject",
            FindNode(after, "u_borrowed").GetProperty("labelStyle").GetString());
    }

    /// <summary>
    /// The re-parse must never publish an empty parse result.
    ///
    /// <para>
    /// This is the invariant behind the reported bug: the tree is redrawn from
    /// another thread while the save re-parses, and a reader that observes the
    /// moment when the old result has been dropped but the new one has not
    /// landed yet sees "this file has no parse result" - so
    /// <c>HasHierarchyChildren</c> answers false and the children vanish.
    /// </para>
    ///
    /// <para>
    /// The check is deterministic rather than a race: it asserts the invariant
    /// the fix establishes (the previous result stays readable until the new one
    /// replaces it), which a timing-dependent test could never pin down.
    /// </para>
    /// </summary>
    [Fact]
    public void ReplacingTheText_KeepsThePreviousParseResultReadable()
    {
        File.WriteAllText(Path.Combine(_rootB, "borrowed.sv"), "module borrowed; endmodule\n");
        string topPath = Path.Combine(_rootA, "top.sv");
        File.WriteAllText(topPath, CrossProjectTopText);

        LspHandler handler = CreateHandler();
        DidOpen(handler, topPath, CrossProjectTopText);

        string uri = new Uri(topPath).AbsoluteUri;
        InMemoryProject project = (InMemoryProject)typeof(LspHandler)
            .GetMethod("GetOrCreateProjectForUri",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(handler, new object[] { uri })!;
        InMemoryFile file = (InMemoryFile)project.FindFile(uri)!;

        Assert.True(file.HasHierarchyChildren(), "the file must be expandable before the edit");

        // Replace the buffer text WITHOUT re-parsing, i.e. the state a save is in
        // between "the new text is in the buffer" and "the new parse landed".
        // The folder listing (HasHierarchyChildren) and a name-space lookup both
        // read the parse result in that window, and dropping it there is what
        // made the cross-project child vanish until the next redraw.
        file.SetText(CrossProjectTopText + "\n");

        Assert.NotNull(file.ParsedDocument);
        Assert.True(file.HasHierarchyChildren(),
            "replacing the text must not make the file look unparsed");
    }

    /// <summary>
    /// The realistic save sequence: open, edit (didChange), save (didSave).
    ///
    /// <para>
    /// An edit is what makes the server re-parse the buffer, and a save makes it
    /// re-parse again. If either pass loses the cross-project resolution, the
    /// child is gone until the next expansion re-resolves it - which is the
    /// reported "disappears once and comes back".
    /// </para>
    /// </summary>
    [Fact]
    public void EditingThenSaving_KeepsTheCrossProjectChild()
    {
        File.WriteAllText(Path.Combine(_rootB, "borrowed.sv"), "module borrowed; endmodule\n");
        string topPath = Path.Combine(_rootA, "top.sv");
        File.WriteAllText(topPath, CrossProjectTopText);

        LspHandler handler = CreateHandler();
        DidOpen(handler, topPath, CrossProjectTopText);
        string uri = new Uri(topPath).AbsoluteUri;

        // type a blank line, then save
        const string edited = CrossProjectTopText + "\n";
        SendNotification(handler, "textDocument/didChange", new
        {
            textDocument = new { uri, version = 2 },
            contentChanges = new[] { new { text = edited } },
        });
        FindNode(ExpandFile(handler, topPath), "u_borrowed");

        SendNotification(handler, "textDocument/didSave", new
        {
            textDocument = new { uri },
            text = edited,
        });
        FindNode(ExpandFile(handler, topPath), "u_borrowed");
    }

    /// <summary>
    /// The FILE node must keep advertising the expansion arrow across a save.
    ///
    /// <para>
    /// The folder listing derives <c>hasChildren</c> from
    /// <c>InMemoryFile.HasHierarchyChildren()</c>, which reads the parse result
    /// directly. A save re-parses the buffer; if the listing can observe the
    /// moment before the new result is stored, the arrow vanishes and the client
    /// collapses the node - which also looks like "the children disappeared".
    /// </para>
    /// </summary>
    [Fact]
    public void SavingTheFile_KeepsTheFileNodeExpandable()
    {
        File.WriteAllText(Path.Combine(_rootB, "borrowed.sv"), "module borrowed; endmodule\n");
        string topPath = Path.Combine(_rootA, "top.sv");
        File.WriteAllText(topPath, CrossProjectTopText);

        LspHandler handler = CreateHandler();
        DidOpen(handler, topPath, CrossProjectTopText);
        string uri = new Uri(topPath).AbsoluteUri;

        Assert.True(FileNodeHasChildren(handler, "top.sv"));

        SendNotification(handler, "textDocument/didSave", new
        {
            textDocument = new { uri },
            text = CrossProjectTopText,
        });

        Assert.True(FileNodeHasChildren(handler, "top.sv"),
            "the saved file must still advertise its instance children");
    }

    /// <summary>
    /// The folder listing's <c>hasChildren</c> for one file.
    /// </summary>
    /// <remarks>
    /// The workspace root is always a PROJECT node now (one per root, even when
    /// only one root is open), so the file is one level below it. The descent
    /// goes through the token the server issued, exactly like the client.
    /// </remarks>
    private bool FileNodeHasChildren(LspHandler handler, string fileName)
    {
        JsonElement top = Request(handler, "rtl/hierarchy", new { }).GetProperty("nodes");
        foreach (JsonElement root in top.EnumerateArray())
        {
            if (root.GetProperty("icon").GetString() != "project") continue;
            JsonElement result = Request(handler, "rtl/hierarchy", new
            {
                expandToken = root.GetProperty("expandToken").GetString(),
            });
            foreach (JsonElement node in result.GetProperty("nodes").EnumerateArray())
            {
                if (node.GetProperty("label").GetString() != fileName) continue;
                return node.GetProperty("hasChildren").GetBoolean();
            }
        }
        throw new Xunit.Sdk.XunitException("file node '" + fileName + "' not listed");
    }

    /// <summary>Sends one LSP notification.</summary>
    private static void SendNotification(LspHandler handler, string method, object parameters)
    {
        string json = JsonSerializer.Serialize(parameters);
        using JsonDocument doc = JsonDocument.Parse(json);
        handler.TryHandleNotification(method, doc.RootElement, default);
    }

    /// <summary>
    /// The style must be a NAME, never a colour: a host maps it onto its own
    /// palette, which is what keeps the tree theme-aware.
    /// </summary>
    /// <summary>
    /// Editing a file that instantiates a cross-project module must keep BOTH
    /// its colours and its hierarchy children, <b>without a click first</b>.
    ///
    /// <para>
    /// This is the reported symptom, and the difference from
    /// <see cref="EditingThenSaving_KeepsTheCrossProjectChild"/> is the ORDER:
    /// there the node is expanded before the edit, so the dependency was already
    /// parsed when the edit arrived. Here the edit is the FIRST thing that
    /// happens, so resolving <c>borrowed // @project projB</c> is what parses
    /// projB - from inside the name-space lookup.
    /// </para>
    ///
    /// <para>
    /// <b>Why that used to break everything at once.</b> The lookup held the
    /// name space's read lock while asking the declaring file for its element,
    /// and that read is a parse; the parse registers its declarations back into
    /// the same name space, i.e. asks for the write lock. With
    /// <c>NoRecursion</c> that throws <c>LockRecursionException</c>, aborting
    /// the parse half-way. <c>Rebuild</c> has already cleared the symbol tables
    /// by then, so every later reader sees an empty file: no semantic tokens
    /// (the colours vanish) and no instance children (the tree node empties).
    /// A click did not hit it because the click path parses one file without
    /// holding a name-space lock.
    /// </para>
    /// </summary>
    [Fact]
    public void EditingWithoutAClickFirst_KeepsColoursAndChildren()
    {
        File.WriteAllText(Path.Combine(_rootB, "borrowed.sv"), "module borrowed; endmodule\n");
        string topPath = Path.Combine(_rootA, "top.sv");
        File.WriteAllText(topPath, CrossProjectTopText);

        LspHandler handler = CreateHandler(new LspServerOptions { MaxEagerParseFiles = 0 });
        DidOpen(handler, topPath, CrossProjectTopText);
        string uri = new Uri(topPath).AbsoluteUri;

        // Make the dependency genuinely UNBUILT. With the default threshold a
        // 2-file workspace is fully parsed during initialize (and even with the
        // threshold at 0 the background parse usually wins the race), so the
        // lookup below would read an existing result and never parse anything.
        // Setting the text drops the symbol tables and marks the file unbuilt -
        // exactly the state a lazily-indexed workspace is in - which makes the
        // lookup the thing that parses it.
        InMemoryProject projectB = (InMemoryProject)typeof(LspHandler)
            .GetMethod("GetOrCreateProjectForUri",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(handler, new object[] { new Uri(Path.Combine(_rootB, "borrowed.sv")).AbsoluteUri })!;
        InMemoryFile borrowed = (InMemoryFile)projectB.FindFile(
            new Uri(Path.Combine(_rootB, "borrowed.sv")).AbsoluteUri)!;
        borrowed.SetText("module borrowed; endmodule\n");

        // The edit comes FIRST: nothing has expanded the tree yet, so projB is
        // still unparsed and the lookup below is what parses it.
        const string edited = CrossProjectTopText + "\n";
        SendNotification(handler, "textDocument/didChange", new
        {
            textDocument = new { uri, version = 2 },
            contentChanges = new[] { new { text = edited } },
        });

        // The colours are still there...
        JsonElement tokens = Request(handler, "textDocument/semanticTokens/full",
            new { textDocument = new { uri } });
        Assert.True(tokens.GetProperty("data").GetArrayLength() > 0,
            "an edit must not leave the file without semantic tokens");

        // ...and so is the cross-project child.
        FindNode(ExpandFile(handler, topPath), "u_borrowed");
    }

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
