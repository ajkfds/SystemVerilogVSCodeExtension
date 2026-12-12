using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The extension's hover grammar must be exactly what
/// <see cref="SystemVerilogCore.Documents.HoverGrammar"/> generates, must be
/// contributed by the manifest, and must use the parser's palette.
///
/// <para>
/// A hover cannot be coloured any other way (VS Code's markdown sanitizer keeps
/// no <c>style</c> / <c>class</c> attribute), so the grammar <em>is</em> the
/// hover's colour. A stale copy would silently paint hover code blocks in an
/// old palette, and a grammar contributed for the editor's own language would
/// replace the semantic-token colouring instead. Both failure modes are
/// invisible in C#, so they are checked mechanically here.
/// </para>
/// </summary>
public class HoverGrammarTests
{
    /// <summary>The committed grammar must match the generator.</summary>
    [Fact]
    public void CommittedGrammar_IsUpToDate()
    {
        string root = FindExtensionRoot();

        SystemVerilogCore.Documents.HoverGrammarResult result =
            SystemVerilogCore.Documents.HoverGrammar.Write(root, write: false);

        Assert.False(result.Failed,
            result.Message + ". Run: dotnet SystemVerilogLanguageServer.dll " +
            "--write-hover-grammar " + root);
    }

    /// <summary>
    /// A port declaration label must have its port NAME coloured, not just the
    /// direction keyword and the width.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The popup already renders <c>Port.GetLabel()</c>, whose runs carry the
    /// parser's palette indices (<c>Keyword</c> for the direction,
    /// <c>Number</c> for the width, <c>Net</c> / <c>Register</c> for the name).
    /// Those indices cannot cross the wire - VS Code's markdown sanitizer keeps
    /// no style / class - so the label is sent as a fenced block and the grammar
    /// re-derives the colours from the text.
    /// </para>
    /// <para>
    /// The direction and the width are recognisable from the text, but the NAME
    /// is not: <c>AAA</c> could be a net, a register or a variable, and its
    /// colour depends on which. Only its POSITION (last identifier of a
    /// declaration) identifies it, so the grammar needs a rule that matches the
    /// declaration shape and colours the trailing identifier through a capture.
    /// Without it the port name was the one part of the popup with no colour.
    /// </para>
    /// </remarks>
    [Fact]
    public void PortLabel_ColoursThePortName()
    {
        string grammar = SystemVerilogCore.Documents.HoverGrammar.Build();

        Assert.Contains("variable.other.port.systemverilog", grammar);

        // The capture must be reachable: the pattern has to be included in the
        // top-level pattern list, otherwise it never runs.
        using JsonDocument doc = JsonDocument.Parse(grammar);
        JsonElement patterns = doc.RootElement.GetProperty("patterns");
        bool included = false;
        foreach (JsonElement p in patterns.EnumerateArray())
        {
            if (p.TryGetProperty("include", out JsonElement inc)
                && inc.GetString() == "#port-label")
            {
                included = true;
            }
        }
        Assert.True(included, "#port-label must be included in patterns");

        // ...and the scope it emits must have a colour, or it silently inherits.
        bool coloured = false;
        foreach (JsonElement setting in doc.RootElement.GetProperty("settings").EnumerateArray())
        {
            if (setting.GetProperty("scope").GetString() == "variable.other.port.systemverilog")
            {
                Assert.True(setting.GetProperty("settings").TryGetProperty("foreground", out _));
                coloured = true;
            }
        }
        Assert.True(coloured, "the port-name scope needs a colour rule");
    }

    /// <summary>
    /// The port-label pattern must match the declaration labels the parser
    /// emits and must not match an ordinary declaration line.
    /// </summary>
    [Fact]
    public void PortLabel_PatternMatchesDeclarationLabelsOnly()
    {
        using JsonDocument doc = JsonDocument.Parse(
            SystemVerilogCore.Documents.HoverGrammar.Build());
        // The GENERAL rule (the last one). The specific "reg" variant comes
        // first for match ordering; this test is about the general shape.
        JsonElement rules = doc.RootElement
            .GetProperty("repository").GetProperty("port-label")
            .GetProperty("patterns");
        string pattern = rules[rules.GetArrayLength() - 1]
            .GetProperty("match").GetString()!;

        Regex re = new(pattern);

        // Labels the parser actually produces (Port.GetLabel()).
        foreach (string label in new[]
        {
            "input [7:0] AAA",
            "input logic [7:0] AAA",
            "output reg CCC",
            "inout wire [3:0] DIO",
            "ref int RR",
            "input [7:0] AAA // @sync:clk",
        })
        {
            Match m = re.Match(label);
            Assert.True(m.Success, "should match: " + label);
            // Capture 3 is the port name - the part that had no colour.
            Assert.False(string.IsNullOrEmpty(m.Groups[3].Value),
                "no port name captured from: " + label);
        }

        // A plain declaration is not a port label: it has no direction, and its
        // colour comes from the data-object rules instead.
        Assert.False(re.IsMatch("logic [7:0] BBB"));
    }

    /// <summary>
    /// A REGISTER port must get the Register colour, and the rule that does it
    /// must come FIRST.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>Port.GetLabel</c> writes <c>reg </c> before the dimensions only when
    /// the data object is a Reg, so the text does identify the kind - the grammar
    /// just has to look for that word. The general port rule also matches the
    /// same label, and TextMate takes the first matching rule, so the specific
    /// one has to be listed before it. (It was the other way round at first,
    /// which silently left every reg port painted with the Net colour.)
    /// </para>
    /// </remarks>
    [Fact]
    public void PortLabel_RegisterVariantWinsTheMatch()
    {
        using JsonDocument doc = JsonDocument.Parse(
            SystemVerilogCore.Documents.HoverGrammar.Build());
        JsonElement rules = doc.RootElement
            .GetProperty("repository").GetProperty("port-label")
            .GetProperty("patterns");

        // Walk the rules in order and stop at the first that matches, exactly as
        // TextMate does.
        string ScopeFor(string label)
        {
            foreach (JsonElement rule in rules.EnumerateArray())
            {
                Regex re = new(rule.GetProperty("match").GetString()!);
                Match m = re.Match(label);
                if (!m.Success) continue;
                return rule.GetProperty("captures").GetProperty("3")
                    .GetProperty("name").GetString()!;
            }
            return "";
        }

        Assert.Equal("variable.other.port-register.systemverilog",
            ScopeFor("output reg [3:0] CCC"));
        Assert.Equal("variable.other.port.systemverilog",
            ScopeFor("input [7:0] AAA"));

        // Both scopes must have a colour rule, or the name silently inherits.
        System.Collections.Generic.HashSet<string> coloured = new(StringComparer.Ordinal);
        foreach (JsonElement setting in doc.RootElement.GetProperty("settings").EnumerateArray())
        {
            coloured.Add(setting.GetProperty("scope").GetString()!);
        }
        Assert.Contains("variable.other.port-register.systemverilog", coloured);
        Assert.Contains("variable.other.port.systemverilog", coloured);
    }

    /// <summary>
    /// The manifest must contribute the grammar for a dedicated language id,
    /// and must not inject it into another scope.
    /// </summary>
    /// <remarks>
    /// Injecting into <c>source.systemverilog</c> (or contributing a grammar
    /// for the <c>systemverilog</c> language) would take syntax highlighting
    /// away from the semantic tokens, which carry the real parser's colours -
    /// the exact regression recorded in memory/state.md
    /// ("カラーリングが pluginVerilog のものではなく textmate での
    /// カラーリングになっている"). A separate id keeps TextMate confined to
    /// hover code blocks.
    /// </remarks>
    [Fact]
    public void Manifest_ContributesTheGrammarForADedicatedLanguage()
    {
        string root = FindExtensionRoot();
        using JsonDocument manifest = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(root, "package.json")));
        JsonElement contributes = manifest.RootElement.GetProperty("contributes");

        string expectedPath = "syntaxes/" + SystemVerilogCore.Documents.HoverGrammar.FileName;
        string? grammarLanguage = null;
        bool found = false;
        foreach (JsonElement grammar in contributes.GetProperty("grammars").EnumerateArray())
        {
            string path = (grammar.GetProperty("path").GetString() ?? "")
                .Replace("./", "").Replace('\\', '/');
            if (path != expectedPath) continue;

            found = true;
            grammarLanguage = grammar.GetProperty("language").GetString();
            Assert.Equal(SystemVerilogCore.Documents.HoverGrammar.ScopeName,
                grammar.GetProperty("scopeName").GetString());
            Assert.False(grammar.TryGetProperty("injectTo", out _),
                "the hover grammar must not be injected into another scope");
        }

        Assert.True(found, "package.json does not contribute " + expectedPath);
        Assert.NotNull(grammarLanguage);
        Assert.NotEqual("systemverilog", grammarLanguage);
        Assert.NotEqual("verilog", grammarLanguage);

        // The fence language needs a language contribution, otherwise VS Code
        // has no grammar to tokenise the hover block with.
        bool declared = false;
        foreach (JsonElement language in contributes.GetProperty("languages").EnumerateArray())
        {
            if (language.TryGetProperty("id", out JsonElement id) &&
                id.GetString() == grammarLanguage)
            {
                declared = true;
            }
        }
        Assert.True(declared,
            "contributes.languages does not declare '" + grammarLanguage + "'");
    }

    /// <summary>
    /// Every colour in the grammar must be a palette value, so the hover and the
    /// editor cannot drift apart.
    /// </summary>
    [Fact]
    public void Grammar_ColoursComeFromTheParserPalette()
    {
        HashSet<string> palette = new(
            SystemVerilogCore.Documents.ElementLabelReader.GetPalette().Values,
            StringComparer.OrdinalIgnoreCase);
        Assert.NotEmpty(palette);

        using JsonDocument grammar = JsonDocument.Parse(
            SystemVerilogCore.Documents.HoverGrammar.Build());

        int rules = 0;
        foreach (JsonElement setting in grammar.RootElement.GetProperty("settings").EnumerateArray())
        {
            string scope = setting.GetProperty("scope").GetString() ?? "";
            string foreground = setting.GetProperty("settings").GetProperty("foreground").GetString() ?? "";
            Assert.Matches("^#[0-9A-Fa-f]{6}$", foreground);
            Assert.True(palette.Contains(foreground),
                $"'{scope}' uses {foreground}, which is not in the parser palette");
            rules++;
        }
        Assert.True(rules > 0);
    }

    /// <summary>
    /// Every scope the grammar emits must have a colour rule: a scope without
    /// one silently inherits the default foreground, which hides a mistake.
    /// </summary>
    [Fact]
    public void Grammar_ColoursEveryScopeItEmits()
    {
        using JsonDocument grammar = JsonDocument.Parse(
            SystemVerilogCore.Documents.HoverGrammar.Build());

        HashSet<string> coloured = new(StringComparer.Ordinal);
        foreach (JsonElement setting in grammar.RootElement.GetProperty("settings").EnumerateArray())
        {
            coloured.Add(setting.GetProperty("scope").GetString() ?? "");
        }

        HashSet<string> emitted = new(StringComparer.Ordinal);
        CollectScopes(grammar.RootElement.GetProperty("repository"), emitted);
        Assert.NotEmpty(emitted);

        foreach (string scope in emitted)
        {
            Assert.True(coloured.Contains(scope), "no colour rule for scope '" + scope + "'");
        }
    }

    /// <summary>
    /// All regexes must compile: VS Code drops a rule whose pattern is invalid,
    /// and the hover would then silently lose that colour.
    /// </summary>
    [Fact]
    public void Grammar_RegexesCompile()
    {
        using JsonDocument grammar = JsonDocument.Parse(
            SystemVerilogCore.Documents.HoverGrammar.Build());

        int checkedRules = 0;
        // Walk the repository's entries (each rule), not the repository object
        // itself - it has no name / match of its own.
        foreach (JsonProperty entry in grammar.RootElement.GetProperty("repository").EnumerateObject())
        {
            foreach ((string scope, string pattern) in Patterns(entry.Value))
            {
                if (pattern.Length == 0) continue;
                _ = new Regex(pattern); // throws on an invalid pattern
                checkedRules++;
            }
        }
        Assert.True(checkedRules > 0, "no regex was found in the grammar");
    }

    private static void CollectScopes(JsonElement repository, HashSet<string> scopes)
    {
        foreach (JsonProperty entry in repository.EnumerateObject())
        {
            foreach ((string scope, string _) in Patterns(entry.Value))
            {
                if (scope.Length > 0) scopes.Add(scope);
            }
        }
    }

    private static IEnumerable<(string Scope, string Pattern)> Patterns(JsonElement node)
    {
        if (node.TryGetProperty("name", out JsonElement name) &&
            name.GetString() is string scope)
        {
            string pattern = node.TryGetProperty("match", out JsonElement match)
                ? match.GetString() ?? ""
                : "";
            yield return (scope, pattern);
        }
        if (node.TryGetProperty("patterns", out JsonElement patterns) &&
            patterns.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement child in patterns.EnumerateArray())
            {
                foreach ((string Scope, string Pattern) item in Patterns(child))
                {
                    yield return item;
                }
            }
        }
    }

    private static string FindExtensionRoot()
    {
        DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "RtlEditorVscodeExtension");
            if (File.Exists(Path.Combine(candidate, "package.json"))) return candidate;
            dir = dir.Parent;
        }
        throw new InvalidOperationException(
            "RtlEditorVscodeExtension folder not found from " + AppContext.BaseDirectory);
    }
}
