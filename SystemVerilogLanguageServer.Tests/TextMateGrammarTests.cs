using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The extension ships a <b>lightweight TextMate grammar</b> as the FIRST layer
/// of the highlighting stack: keywords and comments are coloured the instant a
/// file opens, before the language server has answered anything.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why the first layer matters.</b> Semantic tokens need a round trip: the
/// editor opens a file, the extension asks the server, the answer comes back.
/// Until then a plain file is monochrome. A TextMate grammar needs nothing - VS
/// Code tokenises locally - so the colours are there immediately and the
/// semantic tokens take over when they arrive.
/// </para>
/// <para>
/// <b>What this layer must NOT do.</b> It cannot tell a net from a register (the
/// same word is either, depending on what the parser resolved), so it colours
/// only what the TEXT alone determines: keywords, comments, strings, numbers.
/// The tests below pin that restraint, because a grammar that guessed
/// identifiers would produce wrong colours that then change on screen.
/// </para>
/// <para>
/// <b>No scope-name collision.</b> Semantic-token types are matched by NAME
/// (<c>keyword</c>, <c>comment</c>, ...), and the extension's
/// <c>editor.semanticTokenColorCustomizations</c> rules use those names. If a
/// grammar scope were called e.g. <c>keyword.control.systemverilog</c> it would
/// inherit those rules by prefix, which is fine - but a grammar must never use a
/// bare token type as its scope name, or the two layers become
/// indistinguishable and one silently overrides the other.
/// </para>
/// </remarks>
public class TextMateGrammarTests
{
    private static string FindExtensionRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "RtlEditorVscodeExtension");
            if (File.Exists(Path.Combine(candidate, "package.json"))) return candidate;
            dir = dir.Parent;
        }
        throw new InvalidOperationException(
            "RtlEditorVscodeExtension folder not found from " + AppContext.BaseDirectory);
    }

    private static JsonElement ReadJson(string relative)
    {
        string path = Path.Combine(FindExtensionRoot(), relative);
        Assert.True(File.Exists(path), relative + " is missing");
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.Clone();
    }

    /// <summary>
    /// Both languages declare a grammar, and the file each points at exists and
    /// is valid JSON. A grammar whose path is wrong is silently ignored by VS
    /// Code, which looks exactly like "the feature was never added".
    /// </summary>
    [Theory]
    [InlineData("systemverilog", "source.systemverilog.lightweight")]
    [InlineData("verilog", "source.verilog.lightweight")]
    public void EachLanguage_DeclaresAGrammarThatExists(string language, string scopeName)
    {
        JsonElement package = ReadJson("package.json");
        JsonElement grammars = package.GetProperty("contributes").GetProperty("grammars");

        JsonElement? found = null;
        foreach (JsonElement grammar in grammars.EnumerateArray())
        {
            if (grammar.GetProperty("language").GetString() == language) found = grammar;
        }

        Assert.True(found != null, "package.json has no grammar for '" + language + "'");
        Assert.Equal(scopeName, found!.Value.GetProperty("scopeName").GetString());

        string path = found.Value.GetProperty("path").GetString() ?? "";
        Assert.EndsWith(".tmLanguage.json", path);

        // The file must exist and parse: VS Code fails silently otherwise.
        JsonElement grammarJson = ReadJson(path.TrimStart('.', '/').Replace('/', Path.DirectorySeparatorChar));
        Assert.Equal(scopeName, grammarJson.GetProperty("scopeName").GetString());
        Assert.False(string.IsNullOrEmpty(grammarJson.GetProperty("name").GetString()));
    }

    /// <summary>
    /// The grammar is the FIRST layer, and it must not pretend to be the parser:
    /// it colours keywords and comments, and leaves identifiers alone.
    /// </summary>
    /// <remarks>
    /// Pinned as a contract because "just add an identifier rule" is the obvious
    /// next step and the wrong one: an identifier pattern cannot know whether a
    /// word is a net, a register or a parameter, so it would paint a colour the
    /// parser then contradicts.
    /// </remarks>
    [Theory]
    [InlineData("systemverilog")]
    [InlineData("verilog")]
    public void TheGrammar_ColoursKeywordsAndComments_ButNotIdentifiers(string language)
    {
        string path = language == "systemverilog"
            ? "syntaxes/systemverilog.tmLanguage.json"
            : "syntaxes/verilog.tmLanguage.json";
        string text = File.ReadAllText(Path.Combine(FindExtensionRoot(), path));

        // keywords and comments are present
        Assert.Contains("keyword.", text);
        Assert.Contains("comment.line.double-slash", text);
        Assert.Contains("comment.block", text);

        // and NOT an identifier / type / port rule: those belong to the parser
        Assert.DoesNotContain("entity.name.type", text);
        Assert.DoesNotContain("variable.other", text);
        Assert.DoesNotContain("support.type", text);
    }

    /// <summary>
    /// The SystemVerilog grammar knows the SystemVerilog-only keywords, and the
    /// Verilog one deliberately does NOT.
    /// </summary>
    /// <remarks>
    /// Reusing one scope for both would colour <c>logic</c> / <c>always_ff</c> /
    /// <c>interface</c> as keywords in a Verilog-2001 file, which claims
    /// something the parser does not agree with - and the two files would then
    /// disagree about the same word.
    /// </remarks>
    [Fact]
    public void TheVerilogGrammar_DoesNotBorrowSystemVerilogKeywords()
    {
        string sv = File.ReadAllText(Path.Combine(
            FindExtensionRoot(), "syntaxes", "systemverilog.tmLanguage.json"));
        string v = File.ReadAllText(Path.Combine(
            FindExtensionRoot(), "syntaxes", "verilog.tmLanguage.json"));

        // SystemVerilog-only words: in the SV grammar, not in the Verilog one.
        foreach (string keyword in new[] { "always_ff", "always_comb", "interface", "endinterface" })
        {
            Assert.Contains(keyword, sv);
            Assert.DoesNotContain(keyword, v);
        }

        // ... and the words BOTH have stay in both.
        foreach (string keyword in new[] { "module", "endmodule", "always", "assign" })
        {
            Assert.Contains(keyword, sv);
            Assert.Contains(keyword, v);
        }
    }

    /// <summary>
    /// A grammar scope must not BE a semantic-token type name, so the two layers
    /// stay distinguishable.
    /// </summary>
    /// <remarks>
    /// The semantic-token types are matched by name in
    /// <c>editor.semanticTokenColorCustomizations</c>. A grammar that declared its
    /// scope as exactly <c>keyword</c> would be painted by the same rule as the
    /// parser's tokens, and the fact that the colour came from the fallback layer
    /// would be invisible - including when it was wrong.
    /// </remarks>
    [Fact]
    public void GrammarScopes_AreNotSemanticTokenTypeNames()
    {
        HashSet<string> tokenTypes = new(
            SystemVerilogLanguageServer.Server.LspHandler.SemanticTokenTypes,
            StringComparer.Ordinal);

        foreach (string path in new[]
                 {
                     "syntaxes/systemverilog.tmLanguage.json",
                     "syntaxes/verilog.tmLanguage.json",
                 })
        {
            JsonElement grammar = ReadJson(path);
            string scopeName = grammar.GetProperty("scopeName").GetString() ?? "";
            Assert.False(tokenTypes.Contains(scopeName),
                path + " uses a semantic-token type as its scope name: " + scopeName);
            // The layer is also marked in the name, so a theme rule can target it.
            Assert.Contains("lightweight", scopeName);
        }
    }

    /// <summary>
    /// Both languages point at a language configuration, so comments / brackets
    /// work on the same "before the server answers" layer as the grammar.
    /// </summary>
    /// <remarks>
    /// Without it VS Code has no <c>lineComment</c>, so <c>Ctrl+/</c> does nothing
    /// in a SystemVerilog file until a language server provides the information -
    /// which this server does not (it has no <c>textDocument/formatting</c>-style
    /// comment configuration).
    /// </remarks>
    [Fact]
    public void EachLanguage_DeclaresACommentConfiguration()
    {
        JsonElement package = ReadJson("package.json");
        JsonElement languages = package.GetProperty("contributes").GetProperty("languages");

        foreach (string id in new[] { "systemverilog", "verilog" })
        {
            JsonElement? found = null;
            foreach (JsonElement language in languages.EnumerateArray())
            {
                if (language.GetProperty("id").GetString() == id) found = language;
            }
            Assert.True(found != null, "package.json has no language '" + id + "'");

            string config = found!.Value.GetProperty("configuration").GetString() ?? "";
            Assert.False(string.IsNullOrEmpty(config),
                "'" + id + "' has no language configuration (Ctrl+/ would do nothing)");

            JsonElement json = ReadJson(config.TrimStart('.', '/')
                .Replace('/', Path.DirectorySeparatorChar));
            JsonElement comments = json.GetProperty("comments");
            Assert.Equal("//", comments.GetProperty("lineComment").GetString());
            Assert.Equal("/*", comments.GetProperty("blockComment")[0].GetString());
            Assert.Equal("*/", comments.GetProperty("blockComment")[1].GetString());
        }
    }

    /// <summary>
    /// The Messages pane must be told the page is ready, or it waits forever.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The reported symptom.</b> The SystemVerilog Messages pane sat on
    /// "waiting" and never listed anything.
    /// </para>
    /// <para>
    /// <b>The cause.</b> <c>messageView.js</c> builds its page with
    /// <c>tree: null</c> (there is nothing to draw until the server answers) and
    /// waits for <c>{ type: 'ready' }</c> before its first
    /// <c>rtl/ui/open</c>. <c>uiRenderer.js</c> never sent it - the message had
    /// no producer at all - so <c>refresh()</c> was never called.
    /// </para>
    /// <para>
    /// Pinned on both halves: the sender exists AND the receiver still checks for
    /// it. A form opened by a command already carries its tree, so the extra
    /// message is simply ignored there.
    /// </para>
    /// </remarks>
    [Fact]
    public void TheRenderer_AnnouncesReady_SoTheMessagesPaneCanAsk()
    {
        Assert.Contains("postMessage({ type: 'ready' })", ReadScript("uiRenderer.js"));
        Assert.Contains("message.type === 'ready'", ReadScript("messageView.js"));
    }

    /// <summary>
    /// The Messages pane must LISTEN before the page is loaded, and must hold a
    /// tree the page could not yet receive.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The reported symptom.</b> With the sender in place the pane still sat
    /// on "waiting" with an empty body, and nothing was logged - i.e. the
    /// request either never ran or its answer was thrown away.
    /// </para>
    /// <para>
    /// <b>Two causes, both ordering.</b> First, <c>webview.html</c> was assigned
    /// before <c>onDidReceiveMessage</c> was attached, so the page could load
    /// and post <c>ready</c> while no listener existed - VS Code drops a
    /// message nobody listens for, and <c>refresh()</c> never ran. Second, even
    /// once it ran, <c>webview.postMessage</c> does not QUEUE: posting to a page
    /// whose script is not up resolves to false and the message is discarded, so
    /// the answer to that first <c>rtl/ui/open</c> was lost. The pane then had
    /// no reason to ask again.
    /// </para>
    /// <para>
    /// Pinned structurally, because the failure mode is invisible: the code is
    /// valid either way and the pane simply stays blank.
    /// </para>
    /// </remarks>
    [Fact]
    public void TheMessagesPane_ListensBeforeLoadingAndBuffersAnUndeliveredTree()
    {
        string text = ReadScript("messageView.js");

        // 1. The listener is attached before the page is assigned.
        int listen = text.IndexOf("onDidReceiveMessage", StringComparison.Ordinal);
        int assign = text.IndexOf("webviewView.webview.html =", StringComparison.Ordinal);
        Assert.True(listen >= 0, "messageView.js must listen for webview messages");
        Assert.True(assign >= 0, "messageView.js must build the page");
        Assert.True(listen < assign,
            "the message listener must be attached BEFORE the page is loaded, " +
            "or the page's `ready` announcement is dropped");

        // 2. An undelivered tree is kept and flushed on `ready`.
        Assert.Contains("pendingTree", text);
        Assert.Contains("this.pageReady = true", text);
        Assert.Contains("this.post(", text);
        // ... and the post checks whether the page accepted it.
        Assert.Contains("postMessage({ type: 'render', tree, tones })", text);
    }

    /// <summary>Reads a script from the extension folder.</summary>
    private static string ReadScript(string name)
    {
        string path = Path.Combine(FindExtensionRoot(), name);
        Assert.True(File.Exists(path), name + " is missing");
        return File.ReadAllText(path);
    }

    /// <summary>
    /// The committed palette must carry a colour for EVERY semantic token type,
    /// including "inactive" - otherwise that token has no colour at all.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The reported symptom.</b> An instance click greyed NOTHING: the invalid
    /// (inactive) region kept the TextMate colours. The server was sending the
    /// grey tokens correctly - measured, the inactive span covers every
    /// non-whitespace character of the block - but the palette had no
    /// <c>inactive</c> rule, so VS Code had no colour for the token type and fell
    /// back to the theme's colour for those words.
    /// </para>
    /// <para>
    /// This is the same class of bug as a token type missing from the LEGEND: the
    /// token arrives, the client decodes it, and nothing paints it. So the check
    /// is "every advertised token type has a colour", not "inactive has one".
    /// </para>
    /// </remarks>
    [Fact]
    public void TheCommittedPalette_CoversEveryTokenType()
    {
        JsonElement rules = ReadJson("package.json")
            .GetProperty("contributes")
            .GetProperty("configurationDefaults")
            .GetProperty("editor.semanticTokenColorCustomizations")
            .GetProperty("rules");

        foreach (string tokenType in SystemVerilogLanguageServer.Server.LspHandler.SemanticTokenTypes)
        {
            Assert.True(rules.TryGetProperty(tokenType, out JsonElement colour),
                "the committed palette has no rule for '" + tokenType
                + "', so that token type is painted by the theme instead");
            Assert.Matches("^#[0-9A-Fa-f]{6}$", colour.GetString() ?? "");
        }

        // The grey must be the parser's Inactivated colour, not a guess.
        Assert.Equal(
            SystemVerilogCore.Documents.VerilogColorPalette.ToHex(
                SystemVerilogCore.Documents.VerilogColorType.Inactivated),
            rules.GetProperty("inactive").GetString());
    }

    /// <summary>
    /// The TextMate layer must paint the SAME colours as the parser, so the
    /// hand-over when semantic tokens arrive is invisible.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The reported symptom.</b> With no <c>tokenColorCustomizations</c>, the
    /// grammar's scopes were coloured by the user's THEME. A keyword was one
    /// colour while the server was answering and a different one afterwards, and
    /// - worse - the theme's keyword/comment colour was painted OVER the parser's
    /// grey "inactive" block, so the grey-out never showed.
    /// </para>
    /// <para>
    /// The rules come from <c>VerilogColorPalette</c>, which is what the semantic
    /// token rules and the hover labels already use. One source, three consumers.
    /// </para>
    /// </remarks>
    [Fact]
    public void TheTextMateRules_UseTheParsersPalette()
    {
        JsonElement defaults = ReadJson("package.json")
            .GetProperty("contributes").GetProperty("configurationDefaults");
        JsonElement rules = defaults
            .GetProperty("editor.tokenColorCustomizations")
            .GetProperty("textMateRules");

        // Collect scope -> colour.
        Dictionary<string, string> byScope = new(StringComparer.Ordinal);
        foreach (JsonElement rule in rules.EnumerateArray())
        {
            string? colour = rule.GetProperty("settings").GetProperty("foreground").GetString();
            Assert.False(string.IsNullOrEmpty(colour));
            foreach (JsonElement scope in rule.GetProperty("scope").EnumerateArray())
            {
                byScope[scope.GetString() ?? ""] = colour!;
            }
        }

        // The three colours that actually clashed: keywords, comments, numbers.
        string keyword = SystemVerilogCore.Documents.VerilogColorPalette.ToHex(
            SystemVerilogCore.Documents.VerilogColorType.Keyword);
        string comment = SystemVerilogCore.Documents.VerilogColorPalette.ToHex(
            SystemVerilogCore.Documents.VerilogColorType.Comment);
        string number = SystemVerilogCore.Documents.VerilogColorPalette.ToHex(
            SystemVerilogCore.Documents.VerilogColorType.Number);

        Assert.Equal(keyword, byScope["keyword"]);
        Assert.Equal(comment, byScope["comment"]);
        Assert.Equal(number, byScope["constant.numeric"]);

        // And no rule may paint something the parser calls Inactivated: that
        // would cover the grey-out with a grammar colour, which is exactly the
        // bug this table exists to prevent.
        string inactive = SystemVerilogCore.Documents.VerilogColorPalette.ToHex(
            SystemVerilogCore.Documents.VerilogColorType.Inactivated);
        Assert.DoesNotContain(inactive, byScope.Values);
    }
}
