using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using SystemVerilogCore.Ui;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// A host can add a form of its own through
/// <see cref="LspServerOptions.FormFactory"/>, and the server routes it through
/// the same session / event / close plumbing as its built-in forms.
/// </summary>
/// <remarks>
/// <para>
/// <b>What was missing.</b> <c>rtl/ui/open</c> was a fixed switch over four form
/// names, so a host that wanted its own screen had to patch the server. The
/// vocabulary was also display-only, so even a host that got a form open could
/// not let the user type anything into it.
/// </para>
/// <para>
/// <b>What these tests pin.</b>
/// </para>
/// <list type="number">
/// <item>An unknown form name reaches the host's factory.</item>
/// <item>A built-in name does NOT - a host can add a form, never shadow one.</item>
/// <item>The controller the host returns is registered, so
/// <c>rtl/ui/event</c> reaches it and <c>rtl/ui/close</c> drops it.</item>
/// <item>A form opens on a FOLDER with no document behind it.</item>
/// <item>The target (directory / project root / arguments) reaches the host as
/// public types.</item>
/// </list>
/// </remarks>
public class ContributedFormTests : IDisposable
{
    private readonly string _root;

    public ContributedFormTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_form_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
    }

    private LspHandler CreateHandler(Func<UiFormRequest, IUiController?>? factory)
    {
        LspHandler handler = new(new InMemorySystemVerilogCore())
        {
            Options = new LspServerOptions { FormFactory = factory },
        };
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

    private static JsonElement Request(LspHandler handler, string method, object parameters)
    {
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(parameters));
        Assert.True(handler.TryHandleRequest(method, doc.RootElement, default, out object? result),
            method + " was not handled");
        return JsonDocument.Parse(JsonSerializer.Serialize(result)).RootElement.Clone();
    }

    /// <summary>Every node in the tree, depth first.</summary>
    private static List<UiNode> Flatten(UiNode? node)
    {
        List<UiNode> all = new();
        if (node == null) return all;
        all.Add(node);
        if (node is UiStack stack)
        {
            foreach (UiNode child in stack.Children) all.AddRange(Flatten(child));
        }
        return all;
    }

    /// <summary>
    /// A name none of the built-in forms claims reaches the host's factory, and
    /// the form it returns is what the client is told to render.
    /// </summary>
    [Fact]
    public void AnUnknownFormName_ReachesTheHostFactory()
    {
        string? seenName = null;
        LspHandler handler = CreateHandler(request =>
        {
            seenName = request.FormName;
            UiForm form = new() { Title = "Host Form" };
            form.Add(new UiLabel { Text = "from the host" });
            return form;
        });

        JsonElement opened = Request(handler, "rtl/ui/open", new { kind = "hostForm" });

        Assert.Equal("hostForm", seenName);
        Assert.False(string.IsNullOrEmpty(opened.GetProperty("panelId").GetString()));

        // Asserted on the WIRE text, which is what the client actually receives:
        // re-deserialising into UiNode would test the serialiser's round trip
        // rather than "did the host's content reach the client".
        string tree = opened.GetProperty("tree").GetRawText();
        Assert.Contains("from the host", tree);
        Assert.Contains("Host Form", tree);
    }

    /// <summary>
    /// A host cannot shadow a built-in form: the factory is not even asked.
    /// </summary>
    /// <remarks>
    /// Same rule <see cref="IMenuContribution"/> follows for menu rows. Without
    /// it a wrapper could replace <c>autoConnect</c> - or break it - just by
    /// answering a name it does not own.
    /// </remarks>
    [Fact]
    public void ABuiltInFormName_DoesNotReachTheHostFactory()
    {
        bool asked = false;
        LspHandler handler = CreateHandler(_ =>
        {
            asked = true;
            return new UiForm();
        });

        // "messages" needs no document, so it is a built-in that really opens.
        JsonElement opened = Request(handler, "rtl/ui/open", new { kind = "messages" });

        Assert.False(asked, "the host must not be asked for a built-in form name");
        Assert.False(string.IsNullOrEmpty(opened.GetProperty("panelId").GetString()));
    }

    /// <summary>
    /// A factory that does not own the name (returns null) yields the server's
    /// own "unknown form kind" answer, not an empty panel.
    /// </summary>
    [Fact]
    public void AFactoryThatDeclines_YieldsTheServersUnknownKindMessage()
    {
        LspHandler handler = CreateHandler(_ => null);

        JsonElement opened = Request(handler, "rtl/ui/open", new { kind = "notMine" });

        Assert.Equal(JsonValueKind.Null, opened.GetProperty("panelId").ValueKind);
        Assert.Contains("unknown form kind", opened.GetProperty("message").GetString());
    }

    /// <summary>
    /// With no factory installed the server behaves exactly as before.
    /// </summary>
    /// <remarks>
    /// The standalone server (and every host that adds nothing) passes no
    /// factory, so this is the "nothing changed" guarantee.
    /// </remarks>
    [Fact]
    public void WithNoFactory_AnUnknownNameIsStillRejected()
    {
        LspHandler handler = CreateHandler(null);

        JsonElement opened = Request(handler, "rtl/ui/open", new { kind = "hostForm" });

        Assert.Contains("unknown form kind", opened.GetProperty("message").GetString());
    }

    /// <summary>
    /// The host's controller is registered in the open-form session, so an event
    /// reaches it - and typing updates the value the form holds.
    /// </summary>
    /// <remarks>
    /// This is what "register it into the existing session / event / close
    /// plumbing" means: the server does not wrap the controller, so anything the
    /// host's <c>Handle</c> decides is what the client gets back.
    /// </remarks>
    [Fact]
    public void TheHostsController_ReceivesEventsThroughTheNormalSession()
    {
        UiInputItem? field = null;
        LspHandler handler = CreateHandler(_ =>
        {
            UiForm form = new();
            field = form.Add(new UiInputItem { Id = "cmd", Value = "before" });
            return form;
        });

        JsonElement opened = Request(handler, "rtl/ui/open", new { kind = "hostForm" });
        string panelId = opened.GetProperty("panelId").GetString()!;

        JsonElement result = Request(handler, "rtl/ui/event", new
        {
            panelId,
            nodeId = "cmd",
            kind = "input",
            value = "after",
        });

        Assert.NotNull(field);
        Assert.Equal("after", field!.Value);
        // The answer carries the re-rendered tree, which is how the client sees
        // the server's state.
        Assert.Equal(JsonValueKind.Object, result.GetProperty("tree").ValueKind);
    }

    /// <summary>
    /// Closing the panel drops the session, so a later event is reported as stale
    /// instead of reaching a form nobody is looking at.
    /// </summary>
    [Fact]
    public void ClosingThePanel_DropsTheSession()
    {
        LspHandler handler = CreateHandler(_ => new UiForm());

        JsonElement opened = Request(handler, "rtl/ui/open", new { kind = "hostForm" });
        string panelId = opened.GetProperty("panelId").GetString()!;

        Request(handler, "rtl/ui/close", new { panelId });

        JsonElement stale = Request(handler, "rtl/ui/event", new
        {
            panelId,
            nodeId = "x",
            kind = "click",
        });
        string[] actions = stale.GetProperty("hostActions").EnumerateArray()
            .Select(a => a.GetProperty("kind").GetString() ?? "").ToArray();
        Assert.Contains("closePanel", actions);
    }

    /// <summary>
    /// A form opens on a FOLDER: no document is required, and the directory /
    /// project root reach the host so it knows where it is.
    /// </summary>
    /// <remarks>
    /// The reported requirement. Every built-in form is about a source file, so
    /// the request had no way to say "this is a folder" - a settings form could
    /// not open from the RTL Hierarchy at all.
    /// </remarks>
    [Fact]
    public void AFormOpensOnAFolder_WithoutADocument()
    {
        UiFormRequest? seen = null;
        LspHandler handler = CreateHandler(request =>
        {
            seen = request;
            return new UiForm();
        });

        JsonElement opened = Request(handler, "rtl/ui/open", new
        {
            kind = "hostForm",
            nodeKind = "folder",
            fsPath = _root,
            label = "src",
        });

        Assert.NotNull(seen);
        Assert.Null(seen!.File);
        Assert.Equal("folder", seen.NodeKind);
        // A folder node acts on ITSELF, not on its parent - the same rule the
        // node menu's Add rows follow.
        Assert.Equal(_root, seen.DirectoryPath);
        Assert.Equal(_root, seen.ProjectRoot);
        Assert.False(string.IsNullOrEmpty(opened.GetProperty("panelId").GetString()));
    }

    /// <summary>
    /// A form opened on a FILE gets the file AND its directory, and the directory
    /// is the file's PARENT (a file cannot contain anything).
    /// </summary>
    [Fact]
    public void AFormOpenedOnAFile_GetsTheFileAndItsParentDirectory()
    {
        string path = Path.Combine(_root, "top.sv");
        File.WriteAllText(path, "module top; endmodule\n");

        UiFormRequest? seen = null;
        LspHandler handler = CreateHandler(request =>
        {
            seen = request;
            return new UiForm();
        });

        Request(handler, "rtl/ui/open", new
        {
            kind = "hostForm",
            nodeKind = "file",
            uri = new Uri(path).AbsoluteUri,
            fsPath = path,
            label = "top.sv",
        });

        Assert.NotNull(seen);
        Assert.NotNull(seen!.File);
        Assert.EndsWith("top.sv", seen.FsPath);
        Assert.Equal(_root, seen.DirectoryPath);
    }

    /// <summary>
    /// Free-form arguments reach the host, so one form name can serve several
    /// entry points without a name per entry point.
    /// </summary>
    [Fact]
    public void Arguments_ReachTheHost()
    {
        UiFormRequest? seen = null;
        LspHandler handler = CreateHandler(request =>
        {
            seen = request;
            return new UiForm();
        });

        Request(handler, "rtl/ui/open", new
        {
            kind = "hostForm",
            arguments = new { section = "simulation", commandLine = "xrun -f f.f" },
        });

        Assert.NotNull(seen);
        Assert.Equal("simulation", seen!.Arguments["section"]);
        Assert.Equal("xrun -f f.f", seen.Arguments["commandLine"]);
    }

    /// <summary>
    /// A factory that throws must not take the server down: the client is told
    /// why and the session stays usable.
    /// </summary>
    [Fact]
    public void AThrowingFactory_IsReportedInsteadOfCrashing()
    {
        LspHandler handler = CreateHandler(_ => throw new InvalidOperationException("boom"));

        JsonElement opened = Request(handler, "rtl/ui/open", new { kind = "hostForm" });

        Assert.Equal(JsonValueKind.Null, opened.GetProperty("panelId").ValueKind);
        Assert.Contains("boom", opened.GetProperty("message").GetString());

        // ... and the server still answers the next request.
        JsonElement again = Request(handler, "rtl/ui/open", new { kind = "messages" });
        Assert.False(string.IsNullOrEmpty(again.GetProperty("panelId").GetString()));
    }
}
