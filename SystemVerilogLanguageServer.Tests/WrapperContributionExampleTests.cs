using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using SystemVerilogCore.Menus;
using SystemVerilogCore.Snippets;
using SystemVerilogLanguageServer.Server;
using SystemVerilogLanguageServerWrapper;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The wrapper's two worked examples: a menu row and a snippet that need
/// <b>code</b>, because a settings file can only name an existing action or
/// carry literal text.
///
/// <para>
/// These tests pin the parts a user copies when writing their own:
/// </para>
/// <list type="bullet">
/// <item>a host-run row must be marked <c>ContributedByHost</c>, or the server
/// tries to run it and answers <c>no handler for menu entry</c>;</item>
/// <item>an id that is not the host's must fall through (return null), so the
/// server keeps its own behaviour - a host can add rows, never redefine them;</item>
/// <item>a contributed snippet is asked only AFTER the built-in ones, so a
/// settings id can never shadow <c>alwaysFF</c>.</item>
/// </list>
/// </summary>
[Collection(MenuCatalogCollection.Name)]
public sealed class WrapperContributionExampleTests
{
    // ------------------------------------------------------------------
    // the example menu row
    // ------------------------------------------------------------------

    /// <summary>
    /// The example rows are registered as host-run rows: that flag is what makes
    /// the server hand them back instead of running them itself.
    /// </summary>
    [Fact]
    public void RegisterRows_MarksTheExampleRowAsContributed()
    {
        WrapperExampleContribution.RegisterRows();
        try
        {
            HierarchyMenuCatalog.Entry? menuRow =
                HierarchyMenuCatalog.Find(WrapperExampleContribution.ModuleSummaryMenuId);
            Assert.NotNull(menuRow);
            Assert.True(menuRow!.ContributedByHost);
            // VS Code only: the wrapper is the VS Code binary, so the desktop
            // editor has nothing to run it with.
            Assert.Equal(HierarchyMenuCatalog.Hosts.VsCode, menuRow.Hosts);
            // a row with no ActionKind has no built-in meaning
            Assert.Equal(HierarchyMenuCatalog.ActionKind.None, menuRow.Action);

            ToolMenuCatalog.Entry? toolRow =
                ToolMenuCatalog.Find(WrapperExampleContribution.PortListSnippetName);
            Assert.NotNull(toolRow);
            Assert.True(toolRow!.ContributedByHost);
        }
        finally
        {
            WrapperExampleContribution.UnregisterRows();
        }
    }

    /// <summary>
    /// An id the example does not own must fall through to the server. Returning
    /// a result here would shadow every built-in row.
    /// </summary>
    [Fact]
    public void Example_LeavesForeignIdsToTheServer()
    {
        Assert.Null(WrapperExampleContribution.GetDisabledReason(
            "notAnExampleRow", new NavigateNodeMenuContext()));
        Assert.Null(WrapperExampleContribution.Invoke(
            "notAnExampleRow", new NavigateNodeMenuContext(), null));
        Assert.Null(WrapperExampleContribution.BuildSnippet(
            null!, null!, 0, "notAnExampleSnippet", null, 0, 0));
    }

    /// <summary>
    /// The row is unavailable when there is no parse result, so it is greyed out
    /// with a reason instead of failing on click.
    /// </summary>
    [Fact]
    public void ExampleRow_IsDisabledWithoutAParseResult()
    {
        string? reason = WrapperExampleContribution.GetDisabledReason(
            WrapperExampleContribution.ModuleSummaryMenuId,
            new NavigateNodeMenuContext { Kind = HierarchyMenuCatalog.AppliesTo.File });

        Assert.False(string.IsNullOrEmpty(reason));
        Assert.Contains("resolved", reason!);
    }

    // ------------------------------------------------------------------
    // the example snippet
    // ------------------------------------------------------------------

    /// <summary>
    /// The example snippet is reached through the SAME <c>rtl/snippet</c> request
    /// as the built-in ones, and it refuses (with a message, not an exception)
    /// when the caret is not on an instantiation.
    /// </summary>
    [Fact]
    public void ExampleSnippet_WithoutAnInstantiation_ReportsAMessage()
    {
        SystemVerilogCore.Verilog.ParsedDocument parsed = EmptyParsedDocument();

        SnippetProvider.SnippetResult? result = WrapperExampleContribution.BuildSnippet(
            null!,
            parsed,
            0,
            WrapperExampleContribution.PortListSnippetName,
            null,
            0,
            0);

        Assert.NotNull(result);
        Assert.Empty(result!.Snippets);
        Assert.False(string.IsNullOrEmpty(result.Message));
    }

    /// <summary>
    /// A parse result over an empty buffer, which is what the "nothing to do
    /// here" branches of the builders need. A real parse would need the desktop
    /// plugin, and these tests must run without it.
    /// </summary>
    /// <remarks>
    /// The buffer is handed in explicitly: a <see cref="SystemVerilogCore.Verilog.ParsedDocument"/>
    /// normally reads it off the source file, and a file that only exists to be
    /// a parse owner has none.
    /// </remarks>
    private static SystemVerilogCore.Verilog.ParsedDocument EmptyParsedDocument()
    {
        SystemVerilogCore.Documents.EditableTextDocument document = new(string.Empty);
        return new SystemVerilogCore.Verilog.ParsedDocument(
            new StubSourceFile(document),
            "test",
            null,
            SystemVerilogCore.Parsing.VerilogParseMode.BackgroundParse,
            document);
    }

    /// <summary>
    /// The smallest source file a parse result can be built over: it only has to
    /// answer the identity and buffer questions the constructor asks.
    /// </summary>
    private sealed class StubSourceFile : SystemVerilogCore.Documents.IVerilogSourceFile
    {
        public StubSourceFile(SystemVerilogCore.Documents.EditableTextDocument document)
            => VerilogTextDocument = document;

        public SystemVerilogCore.Parsing.IParsedDocument? GetInstancedParsedDocument(string instanceKey) => null;

        public SystemVerilogCore.Parsing.IParsedDocument? VerilogParsedResult => null;

        public SystemVerilogCore.Documents.IVerilogTextDocument? VerilogTextDocument { get; }

        public ulong VerilogTextDocumentVersion => 1;

        public SystemVerilogCore.Verilog.VerilogProjectSettings? ProjectSettings => null;

        public SystemVerilogCore.Projects.IVerilogProject? VerilogProject => null;

        public string Id => "test://stub";

        public string FileRelativePath => "stub.sv";

        public bool IsSystemVerilog => true;

        // The write side of the parse result and the instance table: this stub
        // has no buffer to fill and no instances, so the writes are no-ops.
        public void SetVerilogParsedResult(SystemVerilogCore.Parsing.IParsedDocument parsedDocument)
        {
        }

        public void RegisterInstanceParsedDocument(
            string instanceKey, SystemVerilogCore.Parsing.IParsedDocument parsedDocument)
        {
        }

        public void ClearInstanceParsedDocuments()
        {
        }

        public object? FindInstanceItem(string name) => null;

        public void PrepareVerilogTextDocument(string text)
        {
        }

        public SystemVerilogCore.Parsing.IVerilogDocumentParser? CreateVerilogDocumentParser(
            SystemVerilogCore.Parsing.VerilogParseMode parseMode,
            System.Threading.CancellationToken? token) => null;

        public SystemVerilogCore.Parsing.IVerilogDocumentParser? CreateVerilogInstanceDocumentParser(
            string moduleName,
            System.Collections.Generic.Dictionary<string, SystemVerilogCore.Verilog.Expressions.Expression>? parameterOverrides,
            SystemVerilogCore.Parsing.VerilogParseMode parseMode,
            System.Threading.CancellationToken? token) => null;

        public System.Threading.Tasks.Task AcceptVerilogParsedDocumentAsync(
            SystemVerilogCore.Parsing.IVerilogDocumentParser parser)
            => System.Threading.Tasks.Task.CompletedTask;
    }

    // ------------------------------------------------------------------
    // declarative snippets from the settings file
    // ------------------------------------------------------------------

    /// <summary>
    /// A settings snippet is answered by the host, and it renders the same
    /// content twice: the VS Code snippet (tab stops intact) and the plain text
    /// (defaults inlined). The desktop editor inserts the second, VS Code the
    /// first, so both hosts insert identical text.
    /// </summary>
    [Fact]
    public void SettingsSnippet_ReturnsBothRenderings()
    {
        const string id = "testSettingsSnippet";
        WrapperSettings settings = new()
        {
            Snippets = new WrapperSnippetsSection
            {
                Entries =
                {
                    new WrapperSnippetEntry
                    {
                        Id = id,
                        Label = "Header",
                        Detail = "a small block",
                        Template = "// ${1:name}\nassign ${2:sig} = ${3|a,b|};",
                    },
                },
            },
        };

        WrapperMenuContribution contribution = new(settings);
        contribution.RegisterRows();
        try
        {
            // the row is offered (no command needed: the host produces the text)
            Assert.Null(contribution.GetToolDisabledReason(id, null!, 0, 0, 0));
            Assert.NotNull(contribution.InvokeTool(id, null!, 0, 0, 0));

            SnippetProvider.SnippetResult? result = contribution.BuildSnippet(
                null!, EmptyParsedDocument(), 0, id, null, 0, 0);

            Assert.NotNull(result);
            SnippetProvider.SnippetEntry entry = Assert.Single(result!.Snippets);
            Assert.Equal("Header", entry.Label);
            // VS Code gets the tab stops
            Assert.Contains("${1:name}", entry.SnippetText);
            // a host that cannot insert a snippet gets the defaults inlined
            Assert.Equal("// name\nassign sig = a;", entry.PlainText);
        }
        finally
        {
            ToolMenuCatalog.Unregister(id);
        }
    }

    /// <summary>
    /// A settings snippet with no template is skipped with a log line: a row that
    /// inserts nothing while looking like it worked is worse than no row.
    /// </summary>
    [Fact]
    public void SettingsSnippet_WithoutATemplate_IsSkipped()
    {
        const string id = "testSettingsSnippetNoTemplate";
        WrapperSettings settings = new()
        {
            Snippets = new WrapperSnippetsSection
            {
                Entries = { new WrapperSnippetEntry { Id = id, Label = "Broken" } },
            },
        };

        List<string> log = new();
        new WrapperMenuContribution(settings, log.Add).RegisterRows();
        try
        {
            Assert.Null(ToolMenuCatalog.Find(id));
            Assert.Contains(log, line => line.Contains("no template", StringComparison.Ordinal));
        }
        finally
        {
            ToolMenuCatalog.Unregister(id);
        }
    }

    /// <summary>
    /// The tab-stop renderer: <c>${1:default}</c> keeps the default,
    /// <c>${1|a,b|}</c> keeps the first choice, a bare <c>${1}</c> vanishes and an
    /// escaped character is unescaped.
    /// </summary>
    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("${1:name}", "name")]
    [InlineData("x${1}y", "xy")]
    [InlineData("${1|a,b|}", "a")]
    [InlineData("${1|only|}", "only")]
    [InlineData("cost: \\$5", "cost: $5")]
    [InlineData("a\\}b", "a}b")]
    [InlineData("${1:a} and ${2:b}", "a and b")]
    public void StripTabStops_InlinesTheDefaults(string template, string expected)
        => Assert.Equal(expected, WrapperMenuContribution.StripTabStops(template));

    /// <summary>
    /// A template that is not well-formed snippet syntax must be inserted as
    /// written, not dropped: a stray <c>${</c> in generated code is legal
    /// SystemVerilog, and losing the rest of the snippet would be worse.
    /// </summary>
    [Fact]
    public void StripTabStops_KeepsMalformedPlaceholders()
    {
        Assert.Equal("a ${1 b", WrapperMenuContribution.StripTabStops("a ${1 b"));
    }

    // ------------------------------------------------------------------
    // examples are OFF unless the settings ask for them
    // ------------------------------------------------------------------

    /// <summary>
    /// The wrapper's central promise is "an empty settings file behaves exactly
    /// like the server". Registering example rows unconditionally would break it,
    /// so <c>examples.enabled</c> is the only way in.
    /// </summary>
    [Fact]
    public void Examples_AreNotRegisteredByDefault()
    {
        new WrapperMenuContribution(new WrapperSettings()).RegisterRows();

        Assert.Null(HierarchyMenuCatalog.Find(WrapperExampleContribution.ModuleSummaryMenuId));
        Assert.Null(ToolMenuCatalog.Find(WrapperExampleContribution.PortListSnippetName));
    }

    /// <summary>
    /// ...and they ARE registered when asked for, which is what makes them
    /// discoverable at all.
    /// </summary>
    [Fact]
    public void Examples_AreRegisteredWhenEnabled()
    {
        WrapperSettings settings = new() { Examples = new WrapperExamplesSection { Enabled = true } };
        new WrapperMenuContribution(settings).RegisterRows();
        try
        {
            Assert.NotNull(HierarchyMenuCatalog.Find(WrapperExampleContribution.ModuleSummaryMenuId));
            Assert.NotNull(ToolMenuCatalog.Find(WrapperExampleContribution.PortListSnippetName));
        }
        finally
        {
            WrapperExampleContribution.UnregisterRows();
        }
    }

    /// <summary>
    /// The example sections must be readable from YAML, including the multi-line
    /// template, or the documented shape would not be the shape that loads.
    /// </summary>
    [Fact]
    public void Parse_ReadsSnippetsAndExamples()
    {
        WrapperSettings settings = WrapperSettingsLoader.Parse(
            "snippets:\n" +
            "  entries:\n" +
            "    - id: header\n" +
            "      label: Header\n" +
            "      template: |\n" +
            "        // ${1:name}\n" +
            "examples:\n" +
            "  enabled: true\n");

        Assert.Single(settings.Snippets.Entries);
        Assert.Equal("header", settings.Snippets.Entries[0].Id);
        Assert.Contains("${1:name}", settings.Snippets.Entries[0].Template);
        Assert.True(settings.Examples.Enabled);
    }

    /// <summary>
    /// The sample settings file must mention both new sections, otherwise a user
    /// has no way to discover them.
    /// </summary>
    [Fact]
    public void SampleSettings_MentionsTheNewSections()
    {
        string sample = WrapperSettingsLoader.BuildSample();

        Assert.Contains("snippets:", sample);
        Assert.Contains("template:", sample);
        Assert.Contains("examples:", sample);
        // and it must still be parseable as a settings file
        WrapperSettings parsed = WrapperSettingsLoader.Parse(sample);
        Assert.NotNull(parsed);
    }

    // ------------------------------------------------------------------
    // the server's hook
    // ------------------------------------------------------------------

    /// <summary>
    /// The server asks the host only for names it does not define itself, so a
    /// contributed snippet can never shadow a built-in tool.
    /// </summary>
    [Fact]
    public void ContributedSnippetFactory_IsNotAskedForABuiltInName()
    {
        int calls = 0;
        Func<SystemVerilogCore.Documents.IVerilogSourceFile, SystemVerilogCore.Verilog.ParsedDocument,
            int, string, string?, int, int, SnippetProvider.SnippetResult?>? previous =
            SnippetProvider.ContributedSnippetFactory;
        SnippetProvider.ContributedSnippetFactory =
            (file, parsed, index, name, argument, start, end) =>
            {
                calls++;
                return null;
            };
        try
        {
            // An unknown name DOES reach the hook (that is the feature)...
            SnippetProvider.SnippetResult result = SnippetProvider.GetSnippets(
                null!, EmptyParsedDocument(), 0,
                "someHostSnippet", null, 0, 0);
            Assert.Equal(1, calls);
            Assert.Contains("unknown snippet", result.Message);

            // ...and a built-in name does not, because the switch answers first.
            // (alwaysFF needs a parse result, so it reports its own message
            // without ever consulting the hook.)
            SnippetProvider.GetSnippets(
                null!, EmptyParsedDocument(), 0,
                SnippetProvider.SnippetName.AlwaysFF, null, 0, 0);
            Assert.Equal(1, calls);
        }
        finally
        {
            SnippetProvider.ContributedSnippetFactory = previous;
        }
    }

    /// <summary>
    /// A hook that throws must not take the snippet request down; the caller then
    /// reports the ordinary "unknown snippet" message.
    /// </summary>
    [Fact]
    public void ContributedSnippetFactory_ThatThrows_IsContained()
    {
        Func<SystemVerilogCore.Documents.IVerilogSourceFile, SystemVerilogCore.Verilog.ParsedDocument,
            int, string, string?, int, int, SnippetProvider.SnippetResult?>? previous =
            SnippetProvider.ContributedSnippetFactory;
        SnippetProvider.ContributedSnippetFactory =
            (file, parsed, index, name, argument, start, end) => throw new InvalidOperationException("boom");
        try
        {
            SnippetProvider.SnippetResult result = SnippetProvider.GetSnippets(
                null!, EmptyParsedDocument(), 0,
                "someHostSnippet", null, 0, 0);

            Assert.Contains("unknown snippet", result.Message);
        }
        finally
        {
            SnippetProvider.ContributedSnippetFactory = previous;
        }
    }

    /// <summary>
    /// The wire contract: a contributed snippet is served through
    /// <c>rtl/snippet</c> with its id as the <c>kind</c>, and the client applies
    /// the returned text with the same code path as a built-in one.
    /// </summary>
    [Fact]
    public void Server_ServesAContributedSnippetOverTheWire()
    {
        const string kind = "testContributedKind";

        LspHandler handler = new(new InMemorySystemVerilogCore())
        {
            Options = new LspServerOptions
            {
                MenuContribution = new FixedSnippetContribution(kind),
            },
        };
        handler.InstallMenuContribution();

        // The server cannot resolve a file in this test, so the contributed
        // snippet is exercised through the hook the handler installs. That is the
        // contract a host relies on: the id reaches the host's factory.
        SnippetProvider.SnippetResult? result = SnippetProvider.ContributedSnippetFactory!(
            null!, EmptyParsedDocument(), 0, kind, null, 0, 0);

        Assert.NotNull(result);
        Assert.Equal("from the host", Assert.Single(result!.Snippets).PlainText);
    }

    /// <summary>A contribution that answers exactly one snippet id.</summary>
    private sealed class FixedSnippetContribution : IMenuContribution
    {
        private readonly string _kind;

        public FixedSnippetContribution(string kind) => _kind = kind;

        public NavigateNodeMenuBuilder.InvokeResult? Invoke(
            string id, NavigateNodeMenuContext context, string? argument) => null;

        public string? GetDisabledReason(string id, NavigateNodeMenuContext context) => null;

        public ToolMenuContributionResult? InvokeTool(
            string id, SystemVerilogCore.Documents.IVerilogSourceFile file,
            int index, int selectionStart, int selectionEnd) => null;

        public string? GetToolDisabledReason(
            string id, SystemVerilogCore.Documents.IVerilogSourceFile file,
            int index, int selectionStart, int selectionEnd) => null;

        public SnippetProvider.SnippetResult? BuildSnippet(
            SystemVerilogCore.Documents.IVerilogSourceFile file,
            SystemVerilogCore.Verilog.ParsedDocument parsedDocument,
            int index, string name, string? argument, int selectionStart, int selectionEnd)
        {
            if (!string.Equals(name, _kind, StringComparison.Ordinal)) return null;

            SnippetProvider.SnippetResult result = new();
            result.Snippets.Add(new SnippetProvider.SnippetEntry
            {
                Label = "contributed",
                Kind = SnippetProvider.SnippetKind.Insert,
                Start = index,
                End = index,
                SnippetText = "from the host",
                PlainText = "from the host",
            });
            return result;
        }
    }
}
