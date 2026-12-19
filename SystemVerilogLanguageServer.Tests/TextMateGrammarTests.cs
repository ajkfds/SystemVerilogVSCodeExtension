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
