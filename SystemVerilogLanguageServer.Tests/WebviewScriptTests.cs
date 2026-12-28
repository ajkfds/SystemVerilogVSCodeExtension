using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// Static checks for the webview scripts.
///
/// <c>node --check</c> is not available in this environment, so the scripts are
/// validated structurally instead: balanced brackets (regex literals and
/// template literals accounted for), no leftover references to removed modules,
/// and the vocabulary in <c>uiRenderer.js</c> matching
/// <see cref="SystemVerilogCore.Ui"/>.
///
/// These are cheap and catch the mistakes that actually happen: an unbalanced
/// brace after an edit, or a rename that missed one call site. Both make the
/// whole extension fail to activate.
/// </summary>
public class WebviewScriptTests
{
    private static string ExtensionRoot()
    {
        // Walk up from the test binary until the extension folder is found.
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && dir != null; i++)
        {
            string candidate = Path.Combine(dir, "RtlEditorVscodeExtension");
            if (Directory.Exists(candidate)) return candidate;
            string local = Path.Combine(dir, "uiRenderer.js");
            if (File.Exists(local)) return dir;
            dir = Path.GetDirectoryName(dir);
        }
        // Fall back to the repository layout relative to the test project.
        string fallback = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "RtlEditorVscodeExtension"));
        return fallback;
    }

    private static string ReadScript(string name)
    {
        string path = Path.Combine(ExtensionRoot(), name);
        Assert.True(File.Exists(path), "missing script: " + path);
        return File.ReadAllText(path);
    }

    /// <summary>
    /// Every script must have balanced brackets. An unbalanced brace is the most
    /// common edit mistake and it prevents the extension from activating at all.
    /// </summary>
    [Theory]
    [InlineData("extension.js")]
    [InlineData("hierarchy.js")]
    [InlineData("uiView.js")]
    [InlineData("uiRenderer.js")]
    [InlineData("messageView.js")]
    [InlineData("parseLogView.js")]
    public void Scripts_HaveBalancedBrackets(string name)
    {
        string text = ReadScript(name);
        (int braces, int parens, int brackets) = CountBrackets(text);

        Assert.True(braces == 0, name + ": unbalanced braces (" + braces + ")");
        Assert.True(parens == 0, name + ": unbalanced parentheses (" + parens + ")");
        Assert.True(brackets == 0, name + ": unbalanced square brackets (" + brackets + ")");
    }

    /// <summary>
    /// The renderer's own SOURCE TEXT must not contain a backtick, and must
    /// actually parse as the JS it will be embedded as.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This is the bug that made the Messages pane impossible to fix.</b>
    /// <c>uiRenderer.js</c> builds the renderer's source inside a template
    /// literal. Its comments used bare backticks around identifiers
    /// (<c>// `multiLine` is the only difference ...</c>). Those did not merely
    /// "unbalance" anything - there were six of them, an even number - they
    /// CLOSED the enclosing literal early and reopened it later, so the file
    /// compiled into something completely different. Node reported:
    /// </para>
    /// <code>
    /// uiRenderer.js:120
    ///   // `multiLine` is the only difference between the two shapes; ...
    /// SyntaxError: Unexpected identifier 'multiLine'
    /// </code>
    /// <para>
    /// The consequence was silent and enormous: <c>messageView.js</c> and
    /// <c>uiView.js</c> both <c>require('./uiRenderer')</c>, so BOTH failed to
    /// load. The extension logged "Message view disabled" and "auto-connect
    /// command NOT registered" and carried on - so the Messages pane could not
    /// paint no matter what the pane's own code did, which is why several
    /// rounds of fixing the pane's ordering changed nothing.
    /// </para>
    /// <para>
    /// Counting backticks cannot detect this (six is even). What detects it is
    /// checking the GENERATED source: every backtick in it is a syntax error,
    /// because the generated source is plain JS, not a template.
    /// </para>
    /// </remarks>
    [Fact]
    public void TheGeneratedRendererScript_ContainsNoBacktick()
    {
        string text = ReadScript("uiRenderer.js");

        // The generated script is the body of the template literal that
        // buildRendererScript returns. Isolate it by taking everything between
        // the `return \`` that starts it and the closing backtick.
        int start = text.IndexOf("return `", StringComparison.Ordinal);
        Assert.True(start >= 0, "uiRenderer.js must return a template literal");
        start += "return `".Length;

        // The literal ends at the FIRST `\n`;` after it. (The file also contains
        // RENDERER_CSS, another template literal ending the same way, so taking
        // the LAST one would slice past this literal into that one.)
        int end = text.IndexOf("\n`;", start, StringComparison.Ordinal);
        Assert.True(end > start, "the renderer template literal must be closed by `;");

        string generated = text.Substring(start, end - start);

        Assert.DoesNotContain("`", generated);
    }

    /// <summary>
    /// The generated renderer source must be syntactically valid JavaScript.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The backtick check above catches the specific regression, but the real
    /// requirement is "this text is valid JS". <c>node</c> is not available in
    /// this environment, so the check is structural: balanced brackets in the
    /// GENERATED text (not the enclosing file), which is where an early literal
    /// close shows up as a stray brace or paren.
    /// </para>
    /// <para>
    /// This is what the earlier bracket check missed: it ran over the FILE, and
    /// the file's own template literal swallowed the breakage.
    /// </para>
    /// </remarks>
    [Fact]
    public void TheGeneratedRendererScript_HasBalancedBrackets()
    {
        string text = ReadScript("uiRenderer.js");

        int start = text.IndexOf("return `", StringComparison.Ordinal) + "return `".Length;
        int end = text.IndexOf("\n`;", start, StringComparison.Ordinal);
        string generated = text.Substring(start, end - start);

        (int braces, int parens, int brackets) = CountBrackets(generated);

        Assert.True(braces == 0, "generated renderer: unbalanced braces (" + braces + ")");
        Assert.True(parens == 0, "generated renderer: unbalanced parentheses (" + parens + ")");
        Assert.True(brackets == 0, "generated renderer: unbalanced square brackets (" + brackets + ")");
    }



    /// <summary>
    /// The removed module must not be referenced anywhere: a stale
    /// <c>require('./autoConnectView')</c> would throw during activation.
    /// </summary>
    [Theory]
    [InlineData("extension.js")]
    [InlineData("messageView.js")]
    [InlineData("uiView.js")]
    public void Scripts_DoNotReferenceTheRemovedAutoConnectView(string name)
    {
        string text = ReadScript(name);
        Assert.DoesNotContain("autoConnectView", text);
    }

    /// <summary>
    /// The parse-log channel must exist from ACTIVATION, not from the first
    /// appended line.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The reported symptom.</b> "SystemVerilog Parse Log" was missing from
    /// the Output dropdown while "SystemVerilog LSP" was there. The channel was
    /// created lazily (<c>createOutputChannel</c> ran on the first append, and
    /// nothing was appended until the user ran the command) - and VS Code only
    /// lists an output channel once it EXISTS, so the feature looked absent.
    /// </para>
    /// <para>
    /// <b>What this pins.</b> <c>activateCore</c> calls <c>start()</c>, and
    /// <c>start()</c> creates the channel without touching the client - so the
    /// entry is in the dropdown before anything is logged, and activation still
    /// does not force an LSP session into existence.
    /// </para>
    /// </remarks>
    [Fact]
    public void ParseLog_ChannelIsCreatedAtActivation()
    {
        string extension = StripComments(ReadScript("extension.js"));
        string view = StripComments(ReadScript("parseLogView.js"));

        // The channel is created by start(), and start() runs during activation.
        Assert.Contains("parseLogViewRef.start()", extension);

        // start() must only create the channel: it must not go through the
        // client, or activation would force an LSP session into existence.
        int startIndex = view.IndexOf("function start()", StringComparison.Ordinal);
        Assert.True(startIndex >= 0, "parseLogView.js must expose start()");
        int startEnd = view.IndexOf("function onClientReady()", startIndex, StringComparison.Ordinal);
        Assert.True(startEnd > startIndex, "onClientReady() must follow start()");
        string startBody = view.Substring(startIndex, startEnd - startIndex);

        Assert.Contains("ensureChannel()", startBody);
        Assert.DoesNotContain("ensureClient", startBody);
        Assert.DoesNotContain("setServerEnabled", startBody);

        // And appending must not be the thing that creates it any more.
        int handleIndex = view.IndexOf("function handleNotification(", StringComparison.Ordinal);
        Assert.True(handleIndex >= 0);
        int handleEnd = view.IndexOf("function show()", handleIndex, StringComparison.Ordinal);
        Assert.True(handleEnd > handleIndex);
        string handleBody = view.Substring(handleIndex, handleEnd - handleIndex);
        Assert.DoesNotContain("if (!channel) return;", handleBody);
    }

    /// <summary>
    /// The parse log must be a <b>LogOutputChannel</b>, and must not write ANSI
    /// escape codes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The reported symptom.</b> The log was not coloured and the escape
    /// sequences appeared verbatim (<c>?[38;5;203m</c>). A plain
    /// <c>createOutputChannel</c> does not interpret SGR codes at all - it prints
    /// the characters. Only <c>createOutputChannel(name, { log: true })</c>
    /// (a <c>LogOutputChannel</c>) is coloured, and it colours by SEVERITY.
    /// </para>
    /// <para>
    /// <b>What this pins.</b> The channel is created with <c>{ log: true }</c>,
    /// lines go through the severity method, and no <c>\u001b</c> is written -
    /// so a future edit cannot reintroduce the escape codes.
    /// </para>
    /// </remarks>
    [Fact]
    public void ParseLog_IsALogChannelAndWritesNoEscapeCodes()
    {
        string text = StripComments(ReadScript("parseLogView.js"));

        // A LogOutputChannel: this is what makes VS Code colour the lines.
        Assert.Contains("createOutputChannel('SystemVerilog Parse Log', { log: true })", text);

        // Lines go through the severity method (error / warn / info / debug),
        // because a LogOutputChannel has no appendLine.
        Assert.Contains("const LEVEL", text);
        Assert.Contains("target[level](text)", text);

        // No ANSI escape codes anywhere: they would print verbatim.
        Assert.DoesNotContain("\\u001b", text);
        Assert.DoesNotContain("38;5;", text);
    }

    /// <summary>
    /// The renderer must build DOM safely: <c>innerHTML</c> would let a port name
    /// or a parser message inject markup.
    /// </summary>
    [Fact]
    public void Renderer_BuildsDomWithoutInnerHtml()
    {
        // Only real assignments matter; the header comment mentions innerHTML
        // precisely to explain why it is not used.
        string text = StripComments(ReadScript("uiRenderer.js"));
        Assert.DoesNotContain("innerHTML", text);
        Assert.Contains("createElement", text);
        Assert.Contains("textContent", text);
    }

    /// <summary>
    /// A text run's <c>tone</c> must be painted from the palette the SERVER
    /// ships, not from a copy inside the webview.
    /// </summary>
    /// <remarks>
    /// The webview cannot read <c>editor.semanticTokenColorCustomizations</c>, so
    /// the tone table travels with the form (<c>rtl/ui/open</c>'s
    /// <c>tones</c>). Keeping the colours server-side is the point: a hard-coded
    /// palette here would recolour the editor without recolouring the form the
    /// first time the palette changed.
    /// </remarks>
    [Fact]
    public void Renderer_PaintsTheToneFromTheServerTable()
    {
        string text = StripComments(ReadScript("uiRenderer.js"));

        // The table is embedded with the page and merged on re-render (the
        // Messages pane posts new trees without reloading).
        Assert.Contains("TONE_TABLE", text);
        Assert.Contains("options.tones", text);
        Assert.Contains("mergeTones", text);

        // ...and a run's tone is applied as a colour from that table.
        Assert.Contains("applyTone", text);
        Assert.Contains("node.tone", text);

        // No literal palette in the client: a hex colour here would be the
        // second copy this design exists to avoid.
        Assert.DoesNotContain("#569CD6", text);
        Assert.DoesNotContain("#FFC8C8", text);
    }

    /// <summary>
    /// The renderer's vocabulary must match <see cref="SystemVerilogCore.Ui"/>:
    /// a node type the client does not know renders as nothing, so a mismatch
    /// silently empties the form.
    /// </summary>
    [Fact]
    public void Renderer_KnowsEveryUiNodeType()
    {
        string text = ReadScript("uiRenderer.js");

        foreach (string nodeType in new[] { "stack", "text", "button", "divider", "input" })
        {
            Assert.Contains("case '" + nodeType + "'", text);
        }
    }

    /// <summary>
    /// A text field renders as a real editable element and reports typing as an
    /// <c>input</c> event carrying the new value.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This is the other half of adding <see cref="SystemVerilogCore.Ui.UiInput"/>.</b>
    /// A node type the client cannot draw is worse than not having it: the server
    /// would offer a form the user cannot fill in. So the renderer must
    /// </para>
    /// <list type="bullet">
    /// <item>create an actual <c>input</c> / <c>textarea</c> element (not a
    /// styled <c>span</c>), so the caret, selection and IME work;</item>
    /// <item>honour <c>multiLine</c> by choosing the element, which is the only
    /// difference between the two shapes;</item>
    /// <item>use <c>readOnly</c> (not <c>disabled</c>) for a value that must stay
    /// selectable and copyable;</item>
    /// <item>listen to <c>input</c> (not <c>change</c>, which only fires on blur)
    /// and send <c>kind: 'input'</c> with the field's text;</item>
    /// <item>stop keydown from reaching the form's keyboard model, because
    /// typing Enter in a field is not "activate the row".</item>
    /// </list>
    /// </remarks>
    [Fact]
    public void Renderer_DrawsAnEditableFieldAndReportsTyping()
    {
        string text = ReadScript("uiRenderer.js");

        // a real editable element, chosen by multiLine
        Assert.Contains("renderInput", text);
        Assert.Contains("node.multiLine ? 'textarea' : 'input'", text);

        // read-only must stay selectable, so it is readOnly and not disabled
        Assert.Contains("field.readOnly", text);
        Assert.Contains("node.readOnly", text);
        Assert.Contains("field.disabled", text);

        // typing is reported as an input event with the new value
        Assert.Contains("'input', { value: field.value }", text);

        // typing must not navigate the form
        Assert.Contains("stopPropagation", text);
    }

    /// <summary>
    /// A reply the user has already typed past must not roll the field back.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The reported symptom.</b> The field jumped back (and the caret flew to
    /// the end) while typing into a form.
    /// </para>
    /// <para>
    /// <b>Why.</b> Every keystroke sends a request and the answers are not
    /// guaranteed to arrive in order. The renderer rebuilt the DOM from each
    /// answer and wrote the server's value into the field, so a reply produced
    /// BEFORE the last keypress put the older text back.
    /// </para>
    /// <para>
    /// <b>What must hold.</b> The user's unconfirmed text outranks the server's
    /// value; the caret / selection survive the rebuild; the field that had the
    /// focus gets it back; and a reply tagged older than the tree on screen is
    /// dropped rather than painted.
    /// </para>
    /// </remarks>
    [Fact]
    public void Renderer_KeepsTheTypedTextAndCaret_WhenAStaleReplyArrives()
    {
        string text = StripComments(ReadScript("uiRenderer.js"));

        // The unconfirmed input is remembered per node ...
        Assert.Contains("PENDING_INPUT", text);
        // ... recorded on every keystroke, with the selection ...
        Assert.Contains("selectionStart", text);
        Assert.Contains("selectionEnd", text);
        // ... and it WINS over the server's value when the field is built.
        Assert.Contains("pending ? pending.value : serverValue", text);

        // The focus is remembered before the rebuild and restored after it,
        // otherwise the next keystroke goes to the keyboard model.
        Assert.Contains("FOCUSED_INPUT", text);
        Assert.Contains(".focus()", text);

        // An out-of-order reply is dropped, not painted.
        Assert.Contains("RENDER_SEQ", text);
        Assert.Contains("message.seq < RENDER_SEQ", text);
    }

    /// <summary>
    /// The form's title travels with every entry point.
    /// </summary>
    /// <remarks>
    /// It used to be forwarded only in the "no node, no document" branch, so a
    /// form opened from a menu row or from an editor lost the title the server
    /// had decided and the panel fell back to a generic one.
    /// </remarks>
    [Fact]
    public void UiView_ForwardsTheTitleFromEveryEntryPoint()
    {
        string text = StripComments(ReadScript("uiView.js"));

        // Set on the params object BEFORE the branch, so no path can miss it.
        int title = text.IndexOf("params.title = options.title", StringComparison.Ordinal);
        Assert.True(title >= 0, "uiView.js must forward the form title");

        int nodeBranch = text.IndexOf("if (options.node)", StringComparison.Ordinal);
        Assert.True(nodeBranch >= 0, "the node branch is missing");
        Assert.True(title < nodeBranch,
            "the title must be forwarded before the entry-point branches, not inside one");
    }

    /// <summary>
    /// The style / state names the server serialises must be the ones the
    /// renderer's CSS keys on. The converter emits camelCase, and the CSS uses
    /// kebab-case class suffixes, so both spellings are checked.
    /// </summary>
    [Fact]
    public void Renderer_KnowsEveryUiStateAndStyle()
    {
        string text = ReadScript("uiRenderer.js");

        foreach (string state in Enum.GetNames<SystemVerilogCore.Ui.UiState>())
        {
            if (state == "None") continue;
            string kebab = char.ToLowerInvariant(state[0]) + state.Substring(1);
            Assert.Contains("state-" + kebab, text);
        }

        Assert.Contains("'muted'", text);
        Assert.Contains("'selected'", text);
        Assert.Contains("'primary'", text);
        // UiStyle.Emphasis is the bold "this row has candidates" mark.
        Assert.Contains("'emphasis'", text);
        Assert.Contains(".emphasis", text);
    }

    /// <summary>
    /// The form must read like the EDITOR: the editor's font, size and
    /// foreground, and de-emphasis by colour rather than opacity.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The reported symptom.</b> The items of the snippet / auto-connect form
    /// looked semi-transparent, so the parser's colours came out as pastels.
    /// </para>
    /// <para>
    /// <b>Why.</b> De-emphasis was <c>opacity</c> (<c>.text.muted</c> 0.7,
    /// <c>.state-empty</c> 0.5, <c>.state-kept</c> 0.6). Opacity applies to the
    /// whole SUBTREE, so it dimmed the toned runs inside the row as well - and
    /// the state classes sit on the row, which is the ancestor of every run.
    /// </para>
    /// <para>
    /// A colour cannot do that: <c>color</c> is inherited and a run's own
    /// <c>style.color</c> (set from the tone table) still wins.
    /// </para>
    /// </remarks>
    [Fact]
    public void Renderer_UsesTheEditorFontAndNeverDimsARow()
    {
        string text = ReadScript("uiRenderer.js");

        // The editor's font / size / foreground, not the workbench UI font.
        Assert.Contains("--vscode-editor-font-family", text);
        Assert.Contains("--vscode-editor-font-size", text);
        Assert.Contains("--vscode-editor-foreground", text);

        // De-emphasis is a colour.
        Assert.Contains(".text.muted { color:", text);

        // No row-level dimming anywhere: a `.state-*` / `.text` / `.row` rule
        // that carried an opacity would wash out the tones inside it. Buttons and
        // fields may still dim themselves (they hold no toned runs).
        foreach (string rule in CssRules(text))
        {
            if (!rule.Contains("opacity", StringComparison.Ordinal)) continue;
            Assert.DoesNotContain(".state-", rule);
            Assert.DoesNotContain(".text", rule);
            Assert.DoesNotContain(".row", rule);
        }
    }

    /// <summary>
    /// The rules of the shared stylesheet, one per entry, so a test can look at
    /// what a selector actually declares.
    /// </summary>
    private static List<string> CssRules(string text)
    {
        int start = text.IndexOf("const RENDERER_CSS = `", StringComparison.Ordinal);
        Assert.True(start >= 0, "uiRenderer.js must export RENDERER_CSS");
        start += "const RENDERER_CSS = `".Length;
        int end = text.IndexOf("\n`;", start, StringComparison.Ordinal);
        Assert.True(end > start, "the stylesheet literal must be closed");

        // Comments carry prose (and the words ".text" / "opacity"), so they are
        // removed before a rule is inspected.
        string css = System.Text.RegularExpressions.Regex.Replace(
            text.Substring(start, end - start), "/\\*.*?\\*/", string.Empty,
            System.Text.RegularExpressions.RegexOptions.Singleline);

        List<string> rules = new();
        foreach (string block in css.Split('}'))
        {
            if (block.Contains('{')) rules.Add(block);
        }
        return rules;
    }

    /// <summary>
    /// A text the server marks <c>noWrap</c> must be rendered so it does not
    /// break, and the Messages pane must scroll sideways for it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The flag is orthogonal to <c>kind</c> (a warning line can also be one
    /// line), so the renderer keys on the property, not on a kind name.
    /// </para>
    /// <para>
    /// The scrollbar has to be on ONE element. A row that overflowed on its own
    /// would give every message its own scrollbar, which is worse than wrapping.
    /// </para>
    /// </remarks>
    [Fact]
    public void Renderer_HonoursTheNoWrapFlag()
    {
        string renderer = StripComments(ReadScript("uiRenderer.js"));
        Assert.Contains("node.noWrap", renderer);
        Assert.Contains(".text.nowrap", renderer);
        Assert.Contains("white-space: pre;", renderer);

        string pane = StripComments(ReadScript("messageView.js"));
        // The pane passes its layout rules through buildDocument.
        Assert.Contains("extraCss", pane);
        // ...and those rules put the horizontal scrollbar on ONE element, which
        // must be the viewport (body): on #root the bar would sit below the last
        // message and be unreachable without scrolling the list to the bottom.
        Assert.Contains("overflow-x: auto", pane);
        Assert.Contains("body { overflow-x: auto; }", pane);
    }

    /// <summary>
    /// The UI scripts must not contain the domain rules that moved to C#: their
    /// reappearance would mean the duplication came back.
    /// </summary>
    [Fact]
    public void UiScripts_ContainNoDomainRules()
    {
        foreach (string name in new[] { "uiView.js", "messageView.js" })
        {
            string text = ReadScript(name);
            // Candidate selection, row states and the accept/reject model are
            // server-side now.
            Assert.DoesNotContain("candidates[0]", text);
            Assert.DoesNotContain("keepsExisting", text);
            Assert.DoesNotContain("stateOf", text);
            Assert.DoesNotContain("results[", text);
        }
    }

    /// <summary>
    /// Both webviews must render through the shared renderer: two independent
    /// implementations is exactly the duplication this refactor removed.
    /// </summary>
    [Theory]
    [InlineData("uiView.js")]
    [InlineData("messageView.js")]
    public void Webviews_UseTheSharedRenderer(string name)
    {
        string text = ReadScript(name);
        Assert.Contains("require('./uiRenderer')", text);
        Assert.Contains("uiRenderer.buildDocument", text);
    }

    /// <summary>
    /// The Messages container must be contributed under a key VS Code accepts.
    ///
    /// <para>
    /// The manifest key for the right-hand side bar is
    /// <c>viewsContainers.secondarySidebar</c>. The internal part id is still
    /// <c>workbench.parts.auxiliarybar</c>, so "auxiliarybar" reads as correct,
    /// but the schema is <c>additionalProperties: false</c> and the parser's
    /// switch only handles <c>activitybar</c> / <c>panel</c> /
    /// <c>secondarySidebar</c>. A wrong key is dropped silently and the view
    /// falls back to the Explorer with
    /// <c>View container '...' does not exist ...</c>.
    /// </para>
    /// </summary>
    [Fact]
    public void PackageJson_ContributesTheMessagesContainerToTheSecondarySideBar()
    {
        string text = ReadScript("package.json");
        using System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(text);
        System.Text.Json.JsonElement contributes = doc.RootElement.GetProperty("contributes");
        System.Text.Json.JsonElement containers = contributes.GetProperty("viewsContainers");

        // Only the three keys VS Code parses; a fourth would be ignored.
        List<string> keys = new();
        foreach (System.Text.Json.JsonProperty property in containers.EnumerateObject())
        {
            keys.Add(property.Name);
        }
        Assert.Equal(new[] { "secondarySidebar" }, keys);
        Assert.DoesNotContain("auxiliarybar", keys);

        // The container id must be what the views block and the activation event
        // refer to, otherwise the view lands in the Explorer.
        System.Text.Json.JsonElement container = containers.GetProperty("secondarySidebar")[0];
        string containerId = container.GetProperty("id").GetString()!;
        Assert.Matches("^[a-zA-Z0-9_-]+$", containerId);
        Assert.True(contributes.GetProperty("views").TryGetProperty(containerId, out _),
            "views must register under the container id: " + containerId);
        Assert.Equal("icons/systemverilog-document.svg", container.GetProperty("icon").GetString());
    }

    /// <summary>
    /// The minimal file-open mode is a setting, and both halves read it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Reported: every RTL Hierarchy click opened a new tab, so tabs piled up.
    /// The mode closes the previous editor instead - but closing an editor also
    /// closes its DOCUMENT, which would send <c>textDocument/didClose</c> and
    /// make the server drop the parse result, the diagnostics and the hierarchy
    /// children for a file that is still part of the design.
    /// </para>
    /// <para>
    /// So the two halves must agree: the hierarchy closes the editor, and the
    /// didClose handler suppresses the notification. Pinning only one of them
    /// would let the other silently undo it.
    /// </para>
    /// </remarks>
    [Fact]
    public void MinimalFileOpen_IsASettingThatBothHalvesRead()
    {
        // 1. The setting exists, is a boolean and is off by default: turning a
        //    tab-closing behaviour on by default would surprise existing users.
        string package = ReadScript("package.json");
        using System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(package);
        System.Text.Json.JsonElement property = doc.RootElement
            .GetProperty("contributes")
            .GetProperty("configuration")
            .GetProperty("properties")
            .GetProperty("systemverilogLsp.minimalFileOpen");
        Assert.Equal("boolean", property.GetProperty("type").GetString());
        Assert.False(property.GetProperty("default").GetBoolean());

        // 2. extension.js owns the definition (the didClose handler needs it)
        //    and suppresses didClose in this mode.
        string extension = StripComments(ReadScript("extension.js"));
        int probe = extension.IndexOf("function isMinimalFileOpen", StringComparison.Ordinal);
        Assert.True(probe >= 0, "isMinimalFileOpen must exist");
        string probeBody = extension.Substring(
            probe, extension.IndexOf("function ", probe + 10, StringComparison.Ordinal) - probe);
        Assert.Contains("minimalFileOpen", probeBody);
        Assert.Contains("getConfiguration", probeBody);

        int close = extension.IndexOf("onDidCloseTextDocument", StringComparison.Ordinal);
        Assert.True(close >= 0, "the didClose handler must exist");
        string closeBody = extension.Substring(
            close, extension.IndexOf("});", close, StringComparison.Ordinal) - close);
        Assert.Contains("isMinimalFileOpen()", closeBody);
        // The suppression must come BEFORE the didClose notification, or the
        // server would already have been told.
        int suppress = closeBody.IndexOf("isMinimalFileOpen()", StringComparison.Ordinal);
        int send = closeBody.IndexOf("textDocument/didClose", StringComparison.Ordinal);
        Assert.True(send > suppress,
            "the minimal-open guard must run before textDocument/didClose is sent");

        // 3. hierarchy.js closes the OTHER editors, and only the clean ones.
        string hierarchy = StripComments(ReadScript("hierarchy.js"));
        int closer = hierarchy.IndexOf("async function closeOtherEditors", StringComparison.Ordinal);
        Assert.True(closer >= 0, "closeOtherEditors must exist");
        string closerBody = hierarchy.Substring(
            closer, hierarchy.IndexOf("async function openAt", closer, StringComparison.Ordinal) - closer);
        Assert.Contains("tabGroups.close", closerBody);
        // An unsaved file must survive the sweep.
        Assert.Contains("isDirty", closerBody);
        // The sweep is limited to the documents this extension serves.
        Assert.Contains("systemverilog", closerBody);

        // ...and openAt consults the injected probe.
        int open = hierarchy.IndexOf("async function openAt", StringComparison.Ordinal);
        Assert.True(open >= 0, "openAt must exist");
        string openBody = hierarchy.Substring(open, hierarchy.Length - open);
        Assert.Contains("minimalOpenProbe()", openBody);
        Assert.Contains("closeOtherEditors", openBody);
    }

    /// <summary>
    /// The caret / selection and the expansion state are remembered PER ITEM, so
    /// switching to another hierarchy item and back restores where the user was.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why per item and not per file.</b> Two hierarchy nodes can open the same
    /// file (two instances of one module), and each has its own place. Keying on
    /// the file would make them share one caret.
    /// </para>
    /// <para>
    /// The key is <c>nodeKey()</c> - kind + owning file + instance path - which
    /// is the identity the tree already uses for decorations and which survives a
    /// redraw.
    /// </para>
    /// </remarks>
    [Fact]
    public void CaretAndExpansion_AreRememberedPerItem()
    {
        string hierarchy = StripComments(ReadScript("hierarchy.js"));

        // the two stores, keyed by the node's own identity
        Assert.Contains("caretByKey", hierarchy);
        Assert.Contains("expandedKeys", hierarchy);
        Assert.Contains("nodeKey(", hierarchy);

        // the caret is remembered when it moves and restored when the item opens
        Assert.Contains("rememberCaret", hierarchy);
        Assert.Contains("caretOf", hierarchy);
        Assert.Contains("onDidChangeTextEditorSelection", hierarchy);

        // The saved caret WINS over the node's declaration position.
        //
        // Checked on the DECISION (`saved ? saved.active.line : node.startLine`),
        // not on the first mention of `node.startLine`: that name also appears in
        // the log line above, which is not the decision point.
        int reveal = hierarchy.IndexOf("async function revealAndReparse", StringComparison.Ordinal);
        Assert.True(reveal >= 0);
        string revealBody = hierarchy.Substring(
            reveal, hierarchy.IndexOf("onDidChangeSelection", reveal, StringComparison.Ordinal) - reveal);
        Assert.Contains("provider.caretOf(", revealBody);
        Assert.Contains("saved ? saved.active.line : node.startLine", revealBody);

        // expansion is restored from the key, not only tracked for the refresh
        Assert.Contains("TreeItemCollapsibleState.Expanded", hierarchy);
        Assert.Contains("expandedKeys.has(nodeKey(", hierarchy);
    }

    /// <summary>
    /// The new editor is SHOWN before the old ones are closed, so nothing else is
    /// painted in between.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The reported flicker.</b> In minimal-file-open mode, clicking a new
    /// hierarchy node closed the previous editor first and only then showed the
    /// new one. VS Code falls back to some other tab for a frame when the active
    /// tab is closed, so the user saw: old file gone, an unrelated file flash up,
    /// then the new file. Reordering to "show, then close" means the new editor is
    /// already active when the sweep runs.
    /// </para>
    /// <para>
    /// The read (<c>openTextDocument</c>) still comes first, so a document that
    /// cannot be opened leaves the old tabs alone - the property the original
    /// ordering was chosen for is preserved.
    /// </para>
    /// </remarks>
    [Fact]
    public void MinimalFileOpen_ShowsTheNewEditorBeforeClosingTheOld()
    {
        string hierarchy = StripComments(ReadScript("hierarchy.js"));

        int open = hierarchy.IndexOf("async function openAt", StringComparison.Ordinal);
        Assert.True(open >= 0, "openAt must exist");
        string openBody = hierarchy.Substring(
            open, hierarchy.IndexOf("module.exports", open, StringComparison.Ordinal) - open);

        int read = openBody.IndexOf("openTextDocument", StringComparison.Ordinal);
        int show = openBody.IndexOf("showTextDocument", StringComparison.Ordinal);
        int close = openBody.IndexOf("closeOtherEditors", StringComparison.Ordinal);

        Assert.True(read >= 0 && show >= 0 && close >= 0,
            "openAt must read, show and close (read=" + read + " show=" + show + " close=" + close + ")");

        // read -> show -> close. Reading first is what keeps a failed open from
        // destroying the old tabs; showing before closing is the flicker fix.
        Assert.True(read < show, "the document must be read before it is shown");
        Assert.True(show < close,
            "the new editor must be SHOWN before the old ones are closed, "
            + "otherwise VS Code paints another tab in between (show=" + show
            + " close=" + close + ")");
    }

    /// <summary>
    /// Notifications must go through <c>send</c>: <c>RawLspClient</c> has no
    /// <c>notify</c>, and calling it threw a TypeError that surfaced as
    /// "opening the form failed" (the session was created before the throw).
    /// </summary>
    [Theory]
    [InlineData("uiView.js")]
    [InlineData("messageView.js")]
    public void Webviews_UseTheClientSendApiForNotifications(string name)
    {
        string text = StripComments(ReadScript(name));
        Assert.DoesNotContain("client.notify(", text);
        Assert.Contains("client.send('rtl/ui/close'", text);
    }

    /// <summary>
    /// A row must be wired with <c>click</c>, not <c>mousedown</c>.
    ///
    /// <para>
    /// <c>mousedown</c> fired first, the server answered with a new tree, and the
    /// button the user was pressing was destroyed before its own <c>click</c>
    /// could run. Clicking "accept" therefore only selected the row and the form
    /// never changed.
    /// </para>
    /// </summary>
    [Fact]
    public void Renderer_WiresRowsWithClickNotMouseDown()
    {
        string text = StripComments(ReadScript("uiRenderer.js"));
        Assert.DoesNotContain("addEventListener('mousedown'", text);
        Assert.Contains("addEventListener('click'", text);
    }

    /// <summary>
    /// A menu row that answers with text must SHOW it - read-only, beside the
    /// working editor, and never as an untitled document in the active column.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Two designs were tried and both were wrong, in opposite directions:
    /// </para>
    /// <list type="number">
    /// <item><c>openTextDocument({ content })</c> opened an UNTITLED document in
    /// the active column, so "Simulation Setup (files)" replaced the file the
    /// user was working in with a read-only tab;</item>
    /// <item>logging the answer to the client's OutputChannel HID it - nobody
    /// opens that channel on purpose, so the row looked like it did nothing at
    /// all (the reported "the file list is not shown any more").</item>
    /// </list>
    /// <para>
    /// The answer to a row IS the row, so it has to be readable. It is served by
    /// a content provider under its own scheme (read-only, because VS Code has no
    /// write path for a non-file scheme) and shown as a PREVIEW editor BESIDE the
    /// working one, so it neither replaces that file nor piles up tabs.
    /// </para>
    /// </remarks>
    [Fact]
    public void Hierarchy_ShowsAMenuRowsTextInAReadOnlyDocumentBesideTheEditor()
    {
        string text = StripComments(ReadScript("hierarchy.js"));

        // Not an untitled document in the active column (the "my file was
        // replaced" bug): the text is served by a content provider instead.
        Assert.DoesNotContain("openTextDocument({", text);
        Assert.Contains("registerTextDocumentContentProvider", text);

        // The answer is still logged (it belongs next to the requests that
        // produced it) ...
        Assert.Contains("provider.log((result.title", text);

        // ... and it is SHOWN, which is what the row exists for.
        Assert.Contains("await showResultText(result.title, result.text)", text);

        // Shown BESIDE and as a PREVIEW: beside keeps the working file visible,
        // preview keeps repeated invocations from piling up tabs.
        int helper = text.IndexOf("async function showResultText", StringComparison.Ordinal);
        Assert.True(helper >= 0, "showResultText must exist");
        string helperBody = text.Substring(helper,
            text.IndexOf("class HierarchyProvider", helper, StringComparison.Ordinal) - helper);
        Assert.Contains("preview: true", helperBody);
        Assert.Contains("ViewColumn.Beside", helperBody);

        // The provider has to be registered, or every result document renders
        // empty and the row silently shows nothing again.
        Assert.Contains("registerResultDocumentProvider(context)", text);
    }

    /// <summary>
    /// A form row that points at a place must OPEN it through the hierarchy, and
    /// the form must keep the keyboard.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Three behaviours, one owner.</b> Clicking a Connection Check row is
    /// supposed to feel exactly like clicking a RTL Hierarchy node: the file
    /// opens at the access, <c>minimalFileOpen</c> keeps a single editor open,
    /// and the node the access belongs to is selected in the tree. The hierarchy
    /// module already implements all of that, so the form must CALL it rather
    /// than do its own <c>showTextDocument</c> - a second open path is how
    /// "minimal file open works in the tree but not from the form" happens.
    /// </para>
    /// <para>
    /// <b>Focus.</b> Opening an editor moves the keyboard into it, so walking a
    /// list of rows would lose the list after the first click. The panel takes
    /// the focus back after the actions run.
    /// </para>
    /// </remarks>
    [Fact]
    public void Form_OpensPlacesThroughTheHierarchyAndKeepsItsFocus()
    {
        string hierarchy = StripComments(ReadScript("hierarchy.js"));
        string ui = StripComments(ReadScript("uiView.js"));

        // The hierarchy owns "open this file at this position", including the
        // minimal-file-open sweep and the re-parse. It is exposed as a command
        // so another module can reuse it instead of re-implementing it.
        Assert.Contains("registerCommand('systemverilogLsp.openAt'", hierarchy);
        Assert.Contains("await openAt(target.uri, target.line, target.character", hierarchy);

        // The form forwards to that command...
        Assert.Contains("'systemverilogLsp.openAt'", ui);
        // ... and no longer opens an editor itself. A direct showTextDocument
        // here is exactly the duplication this pins against.
        Assert.DoesNotContain("showTextDocument", ui);
        Assert.DoesNotContain("openTextDocument", ui);

        // The panel takes the focus back AFTER the actions, and only when it is
        // not closing (a disposed panel must not be revealed).
        int actions = ui.IndexOf("const actions = (result && result.hostActions)", StringComparison.Ordinal);
        int reveal = ui.IndexOf("panel.reveal(", StringComparison.Ordinal);
        int close = ui.IndexOf("if (closeRequested)", StringComparison.Ordinal);
        Assert.True(actions >= 0 && reveal >= 0 && close >= 0,
            "the action loop, the close branch and the reveal must all exist");
        Assert.True(reveal > actions, "the focus must be restored after the actions ran");
        Assert.True(close < reveal, "a closing panel must not be revealed");
    }

    /// <summary>
    /// A form row must open the text in the EDITOR column, so the side-by-side
    /// layout survives.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The reported symptom.</b> Connection Check opens as a panel beside the
    /// editor. Clicking a row opened the text in the ACTIVE column - which is the
    /// panel's own, because the panel was just revealed - so the form was
    /// replaced and the two-column layout collapsed to one.
    /// </para>
    /// <para>
    /// <b>Why not <c>ViewColumn.Beside</c>.</b> "Beside" means "next to the
    /// active column", and after a row click the active column IS the panel, so
    /// asking for Beside opens a THIRD column instead of switching the text where
    /// the editor already is. The column is therefore derived from the panel's
    /// own: the editor sits on its left.
    /// </para>
    /// </remarks>
    [Fact]
    public void Form_OpensTextInTheEditorColumn_SoTheLayoutStaysSideBySide()
    {
        string hierarchy = StripComments(ReadScript("hierarchy.js"));
        string ui = StripComments(ReadScript("uiView.js"));

        // openAt takes the column and passes it to showTextDocument...
        Assert.Contains("savedSelection, viewColumn, length)", hierarchy);
        Assert.Contains("viewColumn }", hierarchy);

        // ... and the command forwards it, so a caller can name it.
        Assert.Contains("target.viewColumn", hierarchy);

        // The form asks for the column derived from the panel, not the default.
        Assert.Contains("textColumn(panel)", ui);
        Assert.Contains("own - 1", ui);
        // A bare Beside would land in a third column (see the remarks).
        Assert.DoesNotContain("return vscode.ViewColumn.Beside;", ui);
    }

    /// <summary>
    /// A form row must SELECT the word it points at, not just place a caret.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A row names one ACCESS, and a line can hold several identifiers
    /// (<c>assign net = other;</c>). Landing a bare caret in front of one of them
    /// leaves the user unable to tell which was meant, and the next keystroke
    /// edits the wrong place.
    /// </para>
    /// <para>
    /// The length travels with the action (the parser's own reference length) and
    /// is applied as a SELECTION. It must be clamped: a position past the end of
    /// the line throws, and the form was built from an earlier parse.
    /// </para>
    /// </remarks>
    [Fact]
    public void Form_SelectsTheWordWhenOpeningAPlace()
    {
        string hierarchy = StripComments(ReadScript("hierarchy.js"));
        string ui = StripComments(ReadScript("uiView.js"));

        // openAt takes the length and turns it into a selection...
        Assert.Contains("savedSelection, viewColumn, length)", hierarchy);
        Assert.Contains("new vscode.Selection(start, end)", hierarchy);
        // ... clamped to the line, so a stale length degrades instead of throwing.
        Assert.Contains("Math.min(start.character + length, lineLength)", hierarchy);

        // The command forwards it, and the form passes it on.
        Assert.Contains("target.length", hierarchy);
        Assert.Contains("action.length", ui);
        Assert.Contains("length: length || 0", ui);
    }

    /// <summary>
    /// The webview must handle <c>selectHierarchyNode</c>, and it must do so by
    /// forwarding the (file, instance path) pair to the hierarchy module.
    ///
    /// <para>
    /// A server-described form can point at a place in the design (Connection
    /// Check). The form must not know how the tree is built - that would be a
    /// second implementation of the hierarchy - so the webview forwards the pair
    /// and the tree resolves it.
    /// </para>
    /// </summary>
    [Fact]
    public void Webview_ForwardsHierarchySelectionsToTheTree()
    {
        string ui = StripComments(ReadScript("uiView.js"));
        Assert.Contains("action.kind === 'selectHierarchyNode'", ui);
        Assert.Contains("systemverilogLsp.selectHierarchyNode", ui);
        Assert.Contains("action.instancePathSegments", ui);

        // The resolution itself lives with the tree, not in the form.
        string hierarchy = StripComments(ReadScript("hierarchy.js"));
        Assert.Contains("systemverilogLsp.selectHierarchyNode", hierarchy);
        Assert.Contains("async findNode(", hierarchy);
        Assert.Contains("view.reveal(node", hierarchy);
    }

    /// <summary>
    /// A node-menu row that answers with a form must OPEN the form, not a
    /// document.
    ///
    /// <para>
    /// The Property row used to answer with text, which the client opened as a
    /// read-only document. It now answers with a <c>formKind</c>, and the client
    /// has to forward that (plus the node the server echoed back) to
    /// <c>rtl/ui/open</c> - the same request the auto-connect snippet uses. A
    /// missing branch here would silently show nothing.
    /// </para>
    /// </summary>
    [Fact]
    public void Hierarchy_OpensAFormWhenTheRowAsksForOne()
    {
        string hierarchy = StripComments(ReadScript("hierarchy.js"));
        Assert.Contains("result.formKind", hierarchy);
        Assert.Contains("showNodeForm(", hierarchy);
        // It must run BEFORE the text branch, or the row would still be shown as
        // a document.
        int formBranch = hierarchy.IndexOf("if (result.formKind)", StringComparison.Ordinal);
        int textBranch = hierarchy.IndexOf("if (result.text)", StringComparison.Ordinal);
        Assert.True(formBranch >= 0 && textBranch >= 0);
        Assert.True(formBranch < textBranch,
            "the form branch must come before the text branch");

        // The form goes through the shared view, not a second webview.
        Assert.Contains("uiView.showUiForm(", hierarchy);
        Assert.Contains("require('./uiView')", hierarchy);

        // The node-scoped form does not need an open editor.
        string ui = StripComments(ReadScript("uiView.js"));
        Assert.Contains("nodeScoped", ui);
        Assert.Contains("params.nodeKind", ui);
    }

    /// <summary>
    /// Saving must let the SERVER decide when the tree is redrawn.
    ///
    /// <para>
    /// <c>send</c> is fire-and-forget, so a client-side redraw right after it ran
    /// the hierarchy fetch before the server had re-parsed the file. The client
    /// then rebuilt the tree from the previous parse result, and an
    /// instantiation that only resolves once the file is parsed again
    /// (<c>// @project</c>) lost its child node until the next redraw. The server
    /// pushes <c>rtl/hierarchyInvalidated</c> after <c>didSave</c>, which is the
    /// ordering guarantee; the client only redraws when the notification could
    /// not be sent.
    /// </para>
    /// </summary>
    [Fact]
    public void DidSave_DoesNotRedrawBeforeTheServerReParsed()
    {
        string text = StripComments(ReadScript("extension.js"));

        int handler = text.IndexOf("onDidSaveTextDocument", StringComparison.Ordinal);
        Assert.True(handler >= 0, "the save handler must exist");

        // The handler must not end with an unconditional redraw: the only
        // refreshTree call in it belongs to the catch (send failed).
        int end = text.IndexOf("onDidChangeWorkspaceFolders", handler, StringComparison.Ordinal);
        Assert.True(end > handler);
        string body = text.Substring(handler, end - handler);

        int refresh = body.IndexOf("refreshTree()", StringComparison.Ordinal);
        Assert.True(refresh >= 0, "the failure path still redraws");
        int catchIndex = body.IndexOf("catch", StringComparison.Ordinal);
        Assert.True(catchIndex >= 0 && catchIndex < refresh,
            "refreshTree() must only run when the didSave notification failed");
    }

    /// <summary>
    /// The client must never apply an edit whose range is missing.
    ///
    /// <para>
    /// The server used to send document offsets instead of LSP ranges, so
    /// <c>edit.range</c> was undefined; defaulting to <c>Range(0, 0, 0, 0)</c>
    /// inserted the replacement at the top of the file and looked like "accept
    /// does nothing". Skipping the edit and reporting the failure makes the
    /// mismatch visible instead.
    /// </para>
    /// </summary>
    /// <summary>
    /// The argument hint must be asked for when the caret moves into
    /// parentheses that are already written.
    /// </summary>
    /// <remarks>
    /// <para>
    /// VS Code only asks for the argument hint when a TRIGGER CHARACTER is
    /// typed, so "just typed <c>(</c>" was covered and moving the caret into an
    /// existing <c>( )</c> was not - the server was never asked, even though it
    /// answers correctly at every position inside the parentheses (pinned by
    /// <c>SignatureHelp_CaretInsideExistingParentheses_ShowsTheHint</c>).
    /// </para>
    /// <para>
    /// The hint is part of the HOVER now (the standard signature help popup is
    /// plain text and cannot be coloured), so a caret move asks for the hover
    /// and <c>wantsHoverAt</c> counts the argument list as a reason to ask. The
    /// popup's behaviour stays VS Code's - the extension runs its own
    /// <c>editor.action.showHover</c> rather than drawing anything itself.
    /// </para>
    /// </remarks>
    [Fact]
    public void TheArgumentHint_IsRequestedOnCaretMove()
    {
        string text = StripComments(ReadScript("extension.js"));

        int listener = text.IndexOf("onDidChangeTextEditorSelection", StringComparison.Ordinal);
        Assert.True(listener >= 0, "a caret-move listener must exist");

        int end = text.IndexOf("registerInlayHintsProvider", listener, StringComparison.Ordinal);
        Assert.True(end > listener, "could not bound the caret-move listener");
        string body = text.Substring(listener, end - listener);

        // The argument hint is part of the HOVER now (the standard signature
        // help popup cannot be coloured), so a caret move must ask for the
        // hover. The scheduler then asks `wantsHoverAt`, whose argument-list
        // branch is what makes it ask while the caret sits inside parentheses.
        Assert.Contains("scheduleDiagnosticHover", body);

        // The standard signatureHelp provider must be GONE: two providers would
        // mean two popups fighting over one screen area again, and the
        // signatureHelp one would be monochrome.
        Assert.DoesNotContain("registerSignatureHelpProvider", text);
        Assert.DoesNotContain("triggerParameterHints", text);

        // It must only fire for a collapsed caret: a drag-selection would
        // otherwise pop the widget up on every mouse move.
        Assert.Contains("isEmpty", body);

        // ...and the argument-list check exists and is what the scheduler
        // consults (it moved there with the merge into the hover).
        int helper = text.IndexOf("function isInsideArgumentList", StringComparison.Ordinal);
        Assert.True(helper >= 0, "the argument-list check must exist");
        int wants = text.IndexOf("function wantsHoverAt", StringComparison.Ordinal);
        Assert.True(wants >= 0, "the hover-at-position check must exist");
        string wantsBody = text.Substring(wants, text.IndexOf("function ", wants + 10, StringComparison.Ordinal) - wants);
        Assert.Contains("isInsideArgumentList", wantsBody);
    }

    /// <summary>
    /// A caret move onto a diagnostic must ask for the hover popup.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The server's <c>textDocument/hover</c> already carries the parser's
    /// messages at the position, so the content was there - but VS Code only
    /// asks for a hover on mouse-over, so a reader who moved the caret onto an
    /// error saw nothing. The extension therefore runs VS Code's own
    /// <c>editor.action.showHover</c> after the caret moves onto a published
    /// diagnostic.
    /// </para>
    /// <para>
    /// Two things matter: the trigger is the DIAGNOSTIC (so a caret move over
    /// clean code does not pop a hover up on every keystroke), and the command is
    /// VS Code's (so the popup behaves exactly like the mouse-over one - the
    /// content still comes from the server).
    /// </para>
    /// </remarks>
    [Fact]
    public void Hover_IsRequestedWhenTheCaretMovesOntoADiagnostic()
    {
        string text = StripComments(ReadScript("extension.js"));

        int listener = text.IndexOf("onDidChangeTextEditorSelection", StringComparison.Ordinal);
        Assert.True(listener >= 0, "a caret-move listener must exist");
        int end = text.IndexOf("registerInlayHintsProvider", listener, StringComparison.Ordinal);
        Assert.True(end > listener, "could not bound the caret-move listener");
        string body = text.Substring(listener, end - listener);

        // The listener delegates to the debounced scheduler instead of calling
        // showHover directly: an immediate request per move made the popup
        // blink, because VS Code closes the widget when the selection changes.
        Assert.Contains("scheduleDiagnosticHover", body);
        // Only a collapsed caret, like the signature-help request.
        Assert.Contains("isEmpty", body);

        // The scheduler owns the delay, the command and the re-checks.
        int scheduler = text.IndexOf("function scheduleDiagnosticHover", StringComparison.Ordinal);
        Assert.True(scheduler >= 0, "the debounced scheduler must exist");
        int schedulerEnd = text.IndexOf("function ", scheduler + 10, StringComparison.Ordinal);
        Assert.True(schedulerEnd > scheduler, "could not bound the scheduler");
        string schedulerBody = text.Substring(scheduler, schedulerEnd - scheduler);
        Assert.Contains("editor.action.showHover", schedulerBody);
        Assert.Contains("wantsHoverAt", schedulerBody);
        Assert.Contains("DIAGNOSTIC_HOVER_DELAY_MS", schedulerBody);
        Assert.Contains("cancelDiagnosticHover", schedulerBody);
        // Re-checked when the timer fires: the user may have moved on.
        Assert.Contains("activeTextEditor", schedulerBody);

        // `wantsHoverAt` is what decides to ask: a diagnostic, or an argument
        // list (where the parser records the port hint that the hover shows).
        int wants = text.IndexOf("function wantsHoverAt", StringComparison.Ordinal);
        Assert.True(wants >= 0, "the hover-at-position check must exist");
        string wantsBody = text.Substring(wants, text.IndexOf("function ", wants + 10, StringComparison.Ordinal) - wants);
        Assert.Contains("hasDiagnosticAt", wantsBody);
        Assert.Contains("isInsideArgumentList", wantsBody);

        // A pending request must be dropped while typing, or the popup would
        // appear over the text being edited.
        int change = text.IndexOf("onDidChangeTextDocument", StringComparison.Ordinal);
        Assert.True(change >= 0, "the didChange listener must exist");
        string changeBody = text.Substring(change, text.IndexOf("});", change, StringComparison.Ordinal) - change);
        Assert.Contains("cancelDiagnosticHover", changeBody);

        // The check reads the diagnostics the server published, so the pane /
        // editor marks and the popup cannot disagree.
        int helper = text.IndexOf("function hasDiagnosticAt", StringComparison.Ordinal);
        Assert.True(helper >= 0, "the diagnostic-at-position check must exist");
        string helperBody = text.Substring(helper, text.IndexOf("function ", helper + 10, StringComparison.Ordinal) - helper);
        Assert.Contains("getDiagnosticCollection", helperBody);
        Assert.Contains("range.contains", helperBody);
    }

    /// <summary>
    /// There must be exactly ONE popup: the argument hint is merged into the
    /// hover, not served by a second (monochrome) provider.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Reported symptom: moving the caret onto <c>aa</c> in
    /// <c>.DATA_I ( aa )</c> showed the port hint first
    /// (<c>input [7:0] DATA_I</c>) with <b>no colours</b>, then the error popup
    /// replaced it. Two providers, two widgets, one screen area - and the
    /// signature help one cannot be coloured, because the LSP's
    /// <c>SignatureInformation.label</c> is plain text.
    /// </para>
    /// <para>
    /// The server therefore puts the same hint in the hover (whose inline HTML
    /// keeps the palette runs) and the client stops registering the signature
    /// help provider. This test pins that there is one popup, not two.
    /// </para>
    /// </remarks>
    [Fact]
    public void TheArgumentHintIsServedByTheHoverOnly()
    {
        string text = StripComments(ReadScript("extension.js"));

        Assert.DoesNotContain("registerSignatureHelpProvider", text);
        Assert.DoesNotContain("triggerParameterHints", text);

        // The hover is still requested on a caret move, and the argument list
        // is one of the reasons to request it.
        int wants = text.IndexOf("function wantsHoverAt", StringComparison.Ordinal);
        Assert.True(wants >= 0, "the hover-at-position check must exist");
        string wantsBody = text.Substring(wants, text.IndexOf("function ", wants + 10, StringComparison.Ordinal) - wants);
        Assert.Contains("isInsideArgumentList", wantsBody);
    }

    [Fact]
    public void Webview_RefusesEditsWithoutARange()
    {
        string text = StripComments(ReadScript("uiView.js"));
        Assert.Contains("if (!edit || !edit.range) continue;", text);
        Assert.DoesNotContain("if (!range) return new vscode.Range(0, 0, 0, 0)", text);
        // A rejected edit must be reported, not swallowed.
        Assert.Contains("the workspace rejected the edit", text);
        Assert.Contains("no usable edit range", text);
    }

    /// <summary>
    /// Inline-coloured hovers must get <c>supportHtml</c>, and must NOT be
    /// marked trusted.
    /// </summary>
    /// <remarks>
    /// <para>
    /// VS Code's markdown sanitizer keeps <c>color</c> on a span but needs
    /// <c>supportHtml</c> for the tag to render at all. Trust is a wider surface
    /// - a hover label carries file content - and it is not needed: with valid
    /// markup, <c>supportHtml</c> alone keeps the colours (measured).
    /// </para>
    /// <para>
    /// The decision is keyed on the MARKUP the server sent, not on a setting:
    /// the server decides what it sends, and a client that flagged on a setting
    /// alone could set <c>supportHtml</c> on plain markdown.
    /// </para>
    /// </remarks>
    [Fact]
    public void Hover_SetsSupportHtmlOnlyForTheHtmlForm()
    {
        string text = StripComments(ReadScript("extension.js"));

        int helper = text.IndexOf("function isHtmlHover", StringComparison.Ordinal);
        Assert.True(helper >= 0, "the markup detector must exist");

        int hover = text.IndexOf("function provideHover", StringComparison.Ordinal);
        Assert.True(hover >= 0, "the hover provider must exist");
        int end = text.IndexOf("function provideDefinition", hover, StringComparison.Ordinal);
        Assert.True(end > hover, "could not bound the hover provider");
        string body = text.Substring(hover, end - hover);

        // The detector must gate supportHtml on the markup.
        Assert.Contains("isHtmlHover", body);
        Assert.Contains("supportHtml", body);
        Assert.Contains("isTrusted", body);

        // supportHtml is a PROPERTY. The constructor's second parameter is
        // supportThemeIcons (codicons), so passing the flag there left
        // supportHtml false and every tag escaped - the popup showed the text
        // but no colour. Measured in a live session, then fixed.
        Assert.Contains("md.supportHtml = true;", body);

        int guard = body.IndexOf("isHtmlHover", StringComparison.Ordinal);
        Assert.True(guard >= 0, "supportHtml must be conditional on the markup");
        // isTrusted must NOT be granted: with valid markup, supportHtml alone
        // renders the colours, and trusting the markdown would widen the surface
        // for nothing (a hover label carries file content). Two earlier builds
        // concluded the opposite - both had invalid markup (a semicolon-less
        // `color`, a wrapping div, a raw carriage return), so the trust flag was
        // never the cause.
        Assert.DoesNotContain("md.isTrusted = true", body);
    }

    /// <summary>
    /// A button inside a clickable row must stop propagation, otherwise one
    /// click sends two events (accept and select) and the later answer can
    /// repaint from stale state.
    /// </summary>
    [Fact]
    public void Renderer_StopsButtonClicksFromReachingTheRow()
    {
        string text = StripComments(ReadScript("uiRenderer.js"));
        Assert.Contains("stopPropagation()", text);
    }

    /// <summary>
    /// The renderer must hand focus back to <c>&lt;body&gt;</c> after a click: the
    /// body owns the keyboard model, so a focused button would swallow Enter.
    /// </summary>
    [Fact]
    public void Renderer_ReturnsFocusToTheBodyAfterAClick()
    {
        string text = StripComments(ReadScript("uiRenderer.js"));
        Assert.Contains("document.body.focus()", text);
    }

    /// <summary>
    /// The tree must colour a node's LABEL from the server's semantic style, and
    /// it must do so through a <c>FileDecoration</c>.
    ///
    /// <para>
    /// VS Code's tree API has no "set the label colour" property: a row's text is
    /// only coloured by a <c>FileDecoration.color</c>, and a decoration needs a
    /// <c>resourceUri</c>. So <c>getTreeItem</c> mints a synthetic URI for a
    /// styled node and the provider answers for it. Losing either half leaves the
    /// cross-project node indistinguishable from a local one, silently.
    /// </para>
    /// </summary>
    [Fact]
    public void Hierarchy_ColoursLabelsThroughAFileDecoration()
    {
        string text = StripComments(ReadScript("hierarchy.js"));

        // the semantic name the server sends maps onto a THEME colour id
        Assert.Contains("crossProject", text);
        Assert.Contains("errorForeground", text);

        // the item carries a synthetic resourceUri ...
        Assert.Contains("resourceUri", text);
        // ... and the provider answers for exactly that scheme
        Assert.Contains("LABEL_URI_SCHEME", text);
        Assert.Contains("registerFileDecorationProvider", text);
        Assert.Contains("new vscode.ThemeColor(", text);
    }

    /// <summary>
    /// A styled tree item's synthetic URI must be UNIQUE PER NODE.
    ///
    /// <para>
    /// VS Code derives a tree item's identity from its <c>resourceUri</c> when no
    /// explicit id is given, so one shared URI collapses every cross-project node
    /// into a single row (the view then shows one item and expands it instead of
    /// the real ones).
    /// </para>
    /// </summary>
    [Fact]
    public void Hierarchy_LabelUriIsUniquePerNode()
    {
        string text = StripComments(ReadScript("hierarchy.js"));

        // the query carries the node key
        Assert.Contains("query: nodeKey(", text);
        Assert.Contains("function nodeKey(", text);
    }

    /// <summary>
    /// The client must not send the label style to a place the server does not
    /// read, or read a field the server does not send: both sides use the same
    /// camelCase property name.
    /// </summary>
    [Fact]
    public void Hierarchy_ReadsTheLabelStyleFieldTheServerSends()
    {
        string client = StripComments(ReadScript("hierarchy.js"));

        // the server's DTO property name, verbatim
        string server = File.ReadAllText(Path.Combine(
            ExtensionRoot(), "..", "SystemVerilogLanguageServer", "RtlHierarchy.cs"));

        // the field is transported under "labelStyle" on the server ...
        Assert.Contains("JsonPropertyName(\"labelStyle\")", server);
        // ... and read under the same name on the client
        Assert.Contains("node.labelStyle", client);
    }

    /// <summary>
    /// Clicking a node re-parses its file, whether the node has children or not.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The reported difference:</b> clicking a Verilog FILE re-parsed,
    /// clicking a module INSTANCE did not. A file node is a leaf; an instance
    /// has children, so VS Code EXPANDS it on click and does not necessarily
    /// change the selection. <c>onDidChangeSelection</c> alone therefore catches
    /// the leaves and misses the instances, and <c>TreeItem.command</c> does not
    /// run for a node VS Code just toggled.
    /// </para>
    /// <para>
    /// Both paths must drive the same action, so this pins the expand listener
    /// and that the two share one implementation rather than drifting apart.
    /// </para>
    /// </remarks>
    [Fact]
    public void Hierarchy_ReparsesOnExpand_AsWellAsOnSelection()
    {
        string text = StripComments(ReadScript("hierarchy.js"));

        // The selection path (leaf nodes) ...
        Assert.Contains("onDidChangeSelection", text);
        // ... and the expand path (nodes with children), which is what a module
        // instance click goes through.
        Assert.Contains("onDidExpandElement", text);

        // Both must reach the SAME action: a second copy would drift, and the
        // original bug is exactly one path being wired and the other not.
        int calls = System.Text.RegularExpressions.Regex.Matches(
            text, @"await revealAndReparse\(").Count;
        Assert.True(calls >= 2,
            "both the selection and the expand handler must call revealAndReparse, found " + calls);

        // And that action is the one that re-parses.
        Assert.Contains("reparseAndRefresh(", text);
    }

    /// <summary>
    /// The client must NOT decide whether a click needs a parse.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The reported symptom.</b> Clicking a node in the RTL hierarchy parsed
    /// the same document over and over and the view never seemed to finish.
    /// </para>
    /// <para>
    /// <b>Why the client cannot fix that.</b> Whether a click costs a parse
    /// depends on the parse cache (<c>ParsedDocument.KeyGenerator</c>), the
    /// project's dependency generation and the document version. All three are
    /// server-side, so a client-side judgement cannot be right - and the first
    /// attempt to keep one here proved it: it coalesced the repeated requests
    /// but let a child node stay "done" after its parent's parameter override
    /// changed, and it could not see that two different nodes resolve to the
    /// same content (a diamond), so both were parsed.
    /// </para>
    /// <para>
    /// <b>The rule.</b> The client sends the click's coordinates and lets the
    /// server answer. It keeps no parse state at all: no "already parsed" mark,
    /// no in-flight map, no per-file chain. What it keeps is view state -
    /// selection, expansion, caret - which is what a UI owns.
    /// </para>
    /// </remarks>
    [Fact]
    public void HierarchyClient_SendsTheClickAndKeepsNoParseState()
    {
        string text = StripComments(ReadScript("hierarchy.js"));

        // No parse bookkeeping on the client. These were the coalescing stores;
        // their return would mean the decision drifted back across the wire.
        Assert.DoesNotContain("reparsedKeys", text);
        Assert.DoesNotContain("_reparseInFlight", text);
        Assert.DoesNotContain("_reparseChain", text);
        Assert.DoesNotContain("invalidateReparse", text);
        // ... and no "is the document still at this version" check, which is
        // the same judgement in another shape.
        Assert.DoesNotContain("_documentVersion", text);

        // The click is reported unconditionally: one request per call, with the
        // coordinates the server needs to decide for itself.
        int method = text.IndexOf("async reparseAndRefresh(", StringComparison.Ordinal);
        Assert.True(method >= 0, "reparseAndRefresh is missing");
        string body = text.Substring(method, 2000);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(
            body, @"client\.request\('rtl/reparse'").Count);
        Assert.Contains("instancePathSegments", body);
        Assert.Contains("parentUri", body);

        // An explicit re-parse is marked as such, so the server knows the user
        // is overriding "nothing changed" - it is not the client deciding.
        Assert.Contains("params.force = true", body);

        // The redraw still happens: the tree must describe the clicked node.
        Assert.Contains("this.refreshTree()", body);
    }

    /// <summary>
    /// A server-driven redraw must invalidate every EXPANDED node, not just the
    /// root.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The reported symptom.</b> After clicking a module instance and editing
    /// its source, the new child never appeared in the tree - the server had it,
    /// the view did not show it.
    /// </para>
    /// <para>
    /// <b>Why firing the root is not enough.</b>
    /// <c>onDidChangeTreeData.fire(undefined)</c> invalidates the ROOT, so VS
    /// Code re-asks <c>getChildren(undefined)</c> and every node the user has
    /// expanded keeps the children it fetched earlier. The node being edited is
    /// several levels down, so it was never re-requested. VS Code offers no
    /// "list the expanded nodes" API, so the provider has to remember them.
    /// </para>
    /// </remarks>
    [Fact]
    public void HierarchyRefresh_InvalidatesEveryExpandedNode()
    {
        string text = StripComments(ReadScript("hierarchy.js"));

        // The set of expanded nodes is kept ...
        Assert.Contains("expandedNodes", text);
        Assert.Contains("new Set()", text);

        // ... filled from the expand event and emptied on collapse ...
        Assert.Contains("expandedNodes.add(", text);
        Assert.Contains("expandedNodes.delete(", text);

        // ... and refreshTree fires each of them, not only the root.
        int refreshTreeStart = text.IndexOf("refreshTree()", StringComparison.Ordinal);
        Assert.True(refreshTreeStart >= 0, "refreshTree is missing");
        string refreshTree = text.Substring(refreshTreeStart, 700);
        Assert.Contains("_onDidChangeTreeData.fire(undefined)", refreshTree);
        Assert.Contains("for (const node of this.expandedNodes)", refreshTree);
        Assert.Contains("_onDidChangeTreeData.fire(node)", refreshTree);
    }

    // ------------------------------------------------------------------
    // bracket counting (regex / template literals aware)
    // ------------------------------------------------------------------

    /// <summary>
    /// Counts brackets outside strings, template literals, regex literals and
    /// comments. Returns the net depth of each kind; all must be zero.
    /// </summary>
    /// <summary>
    /// Removes // and /* */ comments so checks about "does this script use X"
    /// are not satisfied by prose.
    /// </summary>
    private static string StripComments(string text)
    {
        System.Text.StringBuilder sb = new(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                while (i < text.Length && text[i] != '\n') i++;
                continue;
            }
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < text.Length && !(text[i] == '*' && text[i + 1] == '/')) i++;
                i += 2;
                continue;
            }
            if (c == '\'' || c == '"' || c == '`')
            {
                char quote = c;
                sb.Append(c);
                i++;
                while (i < text.Length)
                {
                    sb.Append(text[i]);
                    if (text[i] == '\\' && i + 1 < text.Length)
                    {
                        sb.Append(text[i + 1]);
                        i += 2;
                        continue;
                    }
                    if (text[i] == quote) { i++; break; }
                    i++;
                }
                continue;
            }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    private static (int braces, int parens, int brackets) CountBrackets(string text)
    {
        int braces = 0, parens = 0, brackets = 0;
        int i = 0;
        int length = text.Length;

        // True when a '/' at this position starts a regex literal rather than a
        // division: it follows an operator, a delimiter or a keyword.
        bool RegexAllowed(int index)
        {
            int j = index - 1;
            while (j >= 0 && char.IsWhiteSpace(text[j])) j--;
            if (j < 0) return true;
            char c = text[j];
            return "([{,;:=!&|?+-*%~^<>".IndexOf(c) >= 0;
        }

        while (i < length)
        {
            char c = text[i];

            // Comments.
            if (c == '/' && i + 1 < length && text[i + 1] == '/')
            {
                while (i < length && text[i] != '\n') i++;
                continue;
            }
            if (c == '/' && i + 1 < length && text[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < length && !(text[i] == '*' && text[i + 1] == '/')) i++;
                i += 2;
                continue;
            }

            // Strings.
            if (c == '\'' || c == '"')
            {
                char quote = c;
                i++;
                while (i < length)
                {
                    if (text[i] == '\\') { i += 2; continue; }
                    if (text[i] == quote) { i++; break; }
                    i++;
                }
                continue;
            }

            // Template literals: ${ ... } inside them is real code.
            if (c == '`')
            {
                i++;
                while (i < length)
                {
                    if (text[i] == '\\') { i += 2; continue; }
                    if (text[i] == '`') { i++; break; }
                    if (text[i] == '$' && i + 1 < length && text[i + 1] == '{')
                    {
                        // Skip the interpolation, counting its brackets.
                        i += 2;
                        int depth = 1;
                        while (i < length && depth > 0)
                        {
                            char inner = text[i];
                            if (inner == '{') depth++;
                            else if (inner == '}') depth--;
                            else if (inner == '\'' || inner == '"')
                            {
                                char quote = inner;
                                i++;
                                while (i < length)
                                {
                                    if (text[i] == '\\') { i += 2; continue; }
                                    if (text[i] == quote) break;
                                    i++;
                                }
                            }
                            i++;
                        }
                        continue;
                    }
                    i++;
                }
                continue;
            }

            // Regex literal.
            if (c == '/' && RegexAllowed(i))
            {
                i++;
                bool inClass = false;
                while (i < length)
                {
                    char r = text[i];
                    if (r == '\\') { i += 2; continue; }
                    if (r == '[') inClass = true;
                    else if (r == ']') inClass = false;
                    else if (r == '/' && !inClass) { i++; break; }
                    else if (r == '\n') break;
                    i++;
                }
                // Skip flags.
                while (i < length && char.IsLetter(text[i])) i++;
                continue;
            }

            switch (c)
            {
                case '{': braces++; break;
                case '}': braces--; break;
                case '(': parens++; break;
                case ')': parens--; break;
                case '[': brackets++; break;
                case ']': brackets--; break;
            }
            i++;
        }

        return (braces, parens, brackets);
    }
}
