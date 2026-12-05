using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using SystemVerilogCore.Menus;
using SystemVerilogCore.Snippets;
using SystemVerilogLanguageServer.Server;
using SystemVerilogLanguageServerWrapper;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The wrapper is what the VS Code extension spawns: it reads a settings file,
/// registers the rows it finds and then runs the server's own LSP loop. These
/// tests cover the part that is new (settings → catalog rows → wire answers) and
/// the guarantee that matters most: <b>a wrapper never changes what the server
/// already does</b>.
/// </summary>
[Collection(MenuCatalogCollection.Name)]
public sealed class WrapperSettingsTests
{
    // ------------------------------------------------------------------
    // parsing
    // ------------------------------------------------------------------

    [Fact]
    public void Parse_ReadsServerTuning()
    {
        WrapperSettings settings = WrapperSettingsLoader.Parse(
            "server:\n" +
            "  maxEagerParseFiles: 350\n" +
            "  name: Custom Server Name\n");

        Assert.Equal(350, settings.Server.MaxEagerParseFiles);
        Assert.Equal("Custom Server Name", settings.Server.Name);
    }

    [Fact]
    public void Parse_LeavesUnsetValuesNull()
    {
        WrapperSettings settings = WrapperSettingsLoader.Parse("server:\n  name: Only The Name\n");

        // Null means "keep the server's own default"; 0 would mean "parse
        // nothing eagerly", which is a different intent.
        Assert.Null(settings.Server.MaxEagerParseFiles);
        Assert.Equal("Only The Name", settings.Server.Name);
    }

    [Fact]
    public void Parse_ReadsMenuAndToolEntries()
    {
        WrapperSettings settings = WrapperSettingsLoader.Parse(
            "menu:\n" +
            "  entries:\n" +
            "    - id: myRow\n" +
            "      label: My Row\n" +
            "      parent: simulation\n" +
            "      targets: [file, instance]\n" +
            "      hosts: both\n" +
            "      action: showText\n" +
            "tools:\n" +
            "  entries:\n" +
            "    - id: myTool\n" +
            "      label: My Tool\n" +
            "      command: systemverilogLsp.snippet.autoFormat\n");

        Assert.Single(settings.Menu.Entries);
        Assert.Equal("myRow", settings.Menu.Entries[0].Id);
        Assert.Equal("simulation", settings.Menu.Entries[0].Parent);
        Assert.Equal(new List<string> { "file", "instance" }, settings.Menu.Entries[0].Targets);
        Assert.Equal("showText", settings.Menu.Entries[0].Action);

        Assert.Single(settings.Tools.Entries);
        Assert.Equal("systemverilogLsp.snippet.autoFormat", settings.Tools.Entries[0].Command);
    }

    [Fact]
    public void Parse_ReadsTheIconKey()
    {
        // The YAML convention only lower-cases the first letter, and unknown
        // keys are ignored, so a mismatched spelling ("vscodeIcon" vs
        // "vsCodeIcon") would be accepted and silently do nothing. This pins the
        // key the sample file and the docs use.
        WrapperSettings settings = WrapperSettingsLoader.Parse(
            "menu:\n" +
            "  entries:\n" +
            "    - id: withIcon\n" +
            "      icon: \"$(beaker)\"\n" +
            "    - id: withNamedIcon\n" +
            "      icon: verilog-document\n");

        Assert.Equal("$(beaker)", settings.Menu.Entries[0].Icon);
        Assert.Equal("verilog-document", settings.Menu.Entries[1].Icon);
    }

    [Fact]
    public void RegisterRows_CarriesTheIconIntoTheCatalog()
    {
        const string id = "testWrapperIconRow";
        WrapperSettings settings = new()
        {
            Menu = new WrapperMenuSection
            {
                Entries =
                {
                    new WrapperMenuEntry { Id = id, Label = "I", Action = "copyPath", Icon = "$(beaker)" },
                },
            },
        };

        new WrapperMenuContribution(settings).RegisterRows();
        try
        {
            Assert.Equal("$(beaker)", HierarchyMenuCatalog.Find(id)!.VsCodeIcon);
        }
        finally
        {
            HierarchyMenuCatalog.Unregister(id);
        }
    }

    [Fact]
    public void Parse_IgnoresUnknownKeys()
    {
        // A file written by a newer wrapper must not be rejected by an older one
        // (the same rule .setup.yaml follows).
        WrapperSettings settings = WrapperSettingsLoader.Parse(
            "server:\n  name: Kept\n  somethingFromTheFuture: 42\n" +
            "anotherUnknownSection:\n  a: 1\n");

        Assert.Equal("Kept", settings.Server.Name);
    }

    [Fact]
    public void Load_WithAMissingExplicitPath_UsesDefaults()
    {
        // The caller asked for a specific file; a typo must not stop the server.
        WrapperSettings settings = WrapperSettingsLoader.Load(
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "definitely-not-here-wrapper.yaml"));

        Assert.Null(settings.SourcePath);
        Assert.Equal(200, new LspServerOptions().MaxEagerParseFiles);
    }

    [Fact]
    public void Load_WithMalformedYaml_UsesDefaults()
    {
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "wrapper-broken-" + Guid.NewGuid().ToString("N") + ".yaml");
        System.IO.File.WriteAllText(path, "server:\n  name: a: b\n");
        try
        {
            List<string> log = new();
            WrapperSettings settings = WrapperSettingsLoader.Load(path, log.Add);

            Assert.Null(settings.Server.Name);
            // The reason must be reported: silently ignoring a broken file is
            // how a user ends up wondering why their settings do nothing.
            Assert.Contains(log, line => line.Contains("could not read", StringComparison.Ordinal));
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }

    [Fact]
    public void UserConfigurationDirectory_IsPerUserAndStable()
    {
        string? directory = WrapperSettingsLoader.UserConfigurationDirectory();
        Assert.False(string.IsNullOrEmpty(directory));
        Assert.EndsWith("RtlEditor2", directory);
    }

    // ------------------------------------------------------------------
    // settings → server options
    // ------------------------------------------------------------------

    [Fact]
    public void BuildOptions_AppliesTheSettings()
    {
        WrapperSettings settings = new()
        {
            Server = new WrapperServerSection { MaxEagerParseFiles = 350, Name = "Wrapped" },
        };
        WrapperMenuContribution contribution = new(settings);

        LspServerOptions options = WrapperServerOptions.Build(settings, contribution);

        Assert.Equal(350, options.MaxEagerParseFiles);
        Assert.Equal("Wrapped", options.ServerName);
        Assert.Same(contribution, options.MenuContribution);
    }

    [Fact]
    public void BuildOptions_WithoutSettings_KeepsTheServerDefaults()
    {
        WrapperSettings settings = new();
        LspServerOptions defaults = new();

        LspServerOptions options = WrapperServerOptions.Build(settings, new WrapperMenuContribution(settings));

        // "The wrapper with an empty settings file behaves exactly like the
        // server" is the contract that makes the wrapper safe to ship.
        Assert.Equal(defaults.MaxEagerParseFiles, options.MaxEagerParseFiles);
        Assert.Equal(defaults.ServerName, options.ServerName);
        Assert.Equal(defaults.ServerVersion, options.ServerVersion);
    }

    [Fact]
    public void BuildOptions_IgnoresANonPositiveEagerThreshold()
    {
        // 0 or a negative number would mean "parse nothing eagerly", which is
        // never what a user means; the default is the better reading.
        WrapperSettings settings = new() { Server = new WrapperServerSection { MaxEagerParseFiles = 0 } };

        LspServerOptions options = WrapperServerOptions.Build(settings, new WrapperMenuContribution(settings));

        Assert.Equal(new LspServerOptions().MaxEagerParseFiles, options.MaxEagerParseFiles);
    }

    // ------------------------------------------------------------------
    // value mapping
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("showText", HierarchyMenuCatalog.ActionKind.ShowText)]
    [InlineData("showtext", HierarchyMenuCatalog.ActionKind.ShowText)]
    [InlineData("CopyPath", HierarchyMenuCatalog.ActionKind.CopyPath)]
    [InlineData("deleteNode", HierarchyMenuCatalog.ActionKind.DeleteNode)]
    public void ParseAction_IsCaseInsensitive(string text, HierarchyMenuCatalog.ActionKind expected)
        => Assert.Equal(expected, WrapperMenuContribution.ParseAction(text));

    [Fact]
    public void ParseAction_WithAnUnknownName_IsNone()
        => Assert.Equal(HierarchyMenuCatalog.ActionKind.None, WrapperMenuContribution.ParseAction("notAnAction"));

    [Fact]
    public void ParseTargets_DefaultsToTheVsCodeNodeKinds()
    {
        // A wrapper adds rows for the extension by default; the project node does
        // not exist in the VS Code tree at all.
        Assert.Equal(
            HierarchyMenuCatalog.AppliesTo.VsCodeNodes,
            WrapperMenuContribution.ParseTargets(null));
        Assert.Equal(
            HierarchyMenuCatalog.AppliesTo.VsCodeNodes,
            WrapperMenuContribution.ParseTargets(new List<string>()));
    }

    [Fact]
    public void ParseTargets_MapsEveryName()
    {
        HierarchyMenuCatalog.AppliesTo targets = WrapperMenuContribution.ParseTargets(
            new List<string> { "project", "folder", "file", "instance", "header", "package" });

        Assert.Equal(HierarchyMenuCatalog.AppliesTo.All, targets);
    }

    [Fact]
    public void ParseTargets_WithOnlyUnknownNames_FallsBackToTheDefault()
    {
        // Dropping the row silently would make a typo look like "the row does
        // not exist"; falling back keeps it visible and usable.
        Assert.Equal(
            HierarchyMenuCatalog.AppliesTo.VsCodeNodes,
            WrapperMenuContribution.ParseTargets(new List<string> { "nonsense" }));
    }

    [Theory]
    [InlineData("desktop", HierarchyMenuCatalog.Hosts.Desktop)]
    [InlineData("vscode", HierarchyMenuCatalog.Hosts.VsCode)]
    [InlineData("both", HierarchyMenuCatalog.Hosts.Both)]
    public void ParseHosts_MapsEveryName(string text, HierarchyMenuCatalog.Hosts expected)
        => Assert.Equal(expected, WrapperMenuContribution.ParseHosts(text, HierarchyMenuCatalog.Hosts.None));

    [Fact]
    public void ParseHosts_WithNoValue_UsesTheCallerFallback()
    {
        Assert.Equal(
            HierarchyMenuCatalog.Hosts.VsCode,
            WrapperMenuContribution.ParseHosts(null, HierarchyMenuCatalog.Hosts.VsCode));
        Assert.Equal(
            HierarchyMenuCatalog.Hosts.Both,
            WrapperMenuContribution.ParseHosts(null, HierarchyMenuCatalog.Hosts.Both));
    }

    // ------------------------------------------------------------------
    // registration
    // ------------------------------------------------------------------

    [Fact]
    public void RegisterRows_AddsTheConfiguredMenuAndToolRows()
    {
        const string menuId = "testWrapperMenuRow";
        const string toolId = "testWrapperToolRow";
        WrapperSettings settings = new()
        {
            Menu = new WrapperMenuSection
            {
                Entries =
                {
                    new WrapperMenuEntry
                    {
                        Id = menuId,
                        Label = "Wrapper Row",
                        Action = "showProperty",
                        Hosts = "vscode",
                    },
                },
            },
            Tools = new WrapperToolsSection
            {
                Entries =
                {
                    new WrapperToolEntry { Id = toolId, Label = "Wrapper Tool", Command = "x.y" },
                },
            },
        };

        WrapperMenuContribution contribution = new(settings);
        contribution.RegisterRows();
        try
        {
            HierarchyMenuCatalog.Entry? menuRow = HierarchyMenuCatalog.Find(menuId);
            Assert.NotNull(menuRow);
            Assert.True(menuRow!.ContributedByHost);
            Assert.Equal(HierarchyMenuCatalog.ActionKind.ShowProperty, menuRow.Action);

            ToolMenuCatalog.Entry? toolRow = ToolMenuCatalog.Find(toolId);
            Assert.NotNull(toolRow);
            Assert.True(toolRow!.ContributedByHost);
        }
        finally
        {
            HierarchyMenuCatalog.Unregister(menuId);
            ToolMenuCatalog.Unregister(toolId);
        }
    }

    [Fact]
    public void RegisterRows_SkipsARowWithAnUnknownAction()
    {
        const string id = "testWrapperUnknownAction";
        WrapperSettings settings = new()
        {
            Menu = new WrapperMenuSection
            {
                Entries = { new WrapperMenuEntry { Id = id, Label = "Broken", Action = "notAnAction" } },
            },
        };

        List<string> log = new();
        new WrapperMenuContribution(settings, log.Add).RegisterRows();
        try
        {
            // A row that would do nothing when clicked is worse than no row.
            Assert.Null(HierarchyMenuCatalog.Find(id));
            Assert.Contains(log, line => line.Contains("unknown action", StringComparison.Ordinal));
        }
        finally
        {
            HierarchyMenuCatalog.Unregister(id);
        }
    }

    [Fact]
    public void RegisterRows_CannotReplaceABuiltInRow()
    {
        // "Copy Path" is shared by both hosts. Letting a settings file redefine
        // it would make the editor and VS Code disagree about what a row with
        // the same label does.
        const string id = HierarchyMenuCatalog.MenuId.CopyPath;
        WrapperSettings settings = new()
        {
            Menu = new WrapperMenuSection
            {
                Entries = { new WrapperMenuEntry { Id = id, Label = "Hijacked", Action = "deleteNode" } },
            },
        };

        new WrapperMenuContribution(settings).RegisterRows();

        HierarchyMenuCatalog.Entry? row = HierarchyMenuCatalog.Find(id);
        Assert.NotNull(row);
        Assert.False(row!.ContributedByHost);
        Assert.Equal(HierarchyMenuCatalog.ActionKind.CopyPath, row.Action);
    }

    [Fact]
    public void RegisterRows_IsIdempotent()
    {
        const string id = "testWrapperIdempotent";
        WrapperSettings settings = new()
        {
            Menu = new WrapperMenuSection
            {
                Entries = { new WrapperMenuEntry { Id = id, Label = "Once", Action = "copyPath" } },
            },
        };

        WrapperMenuContribution contribution = new(settings);
        contribution.RegisterRows();
        contribution.RegisterRows();
        try
        {
            int count = 0;
            foreach (HierarchyMenuCatalog.Entry entry in HierarchyMenuCatalog.All)
            {
                if (entry.Id == id) count++;
            }
            // A reload re-runs registration; the menu must not grow a duplicate.
            Assert.Equal(1, count);
        }
        finally
        {
            HierarchyMenuCatalog.Unregister(id);
        }
    }

    // ------------------------------------------------------------------
    // execution (the contributed row runs through the server's own action)
    // ------------------------------------------------------------------

    [Fact]
    public void Invoke_WithAnUnknownId_ReturnsNullSoTheServerKeepsItsOwnRow()
    {
        WrapperMenuContribution contribution = new(new WrapperSettings());

        NavigateNodeMenuBuilder.InvokeResult? result =
            contribution.Invoke("notAWrapperRow", new NavigateNodeMenuContext(), null);

        // Null is the contract: "not mine", so NavigateNodeMenuBuilder runs its
        // own handling. Returning a result here would shadow every built-in row.
        Assert.Null(result);
    }

    [Fact]
    public void Invoke_RunsTheConfiguredBuiltInAction()
    {
        const string id = "testWrapperCopyRow";
        WrapperSettings settings = new()
        {
            Menu = new WrapperMenuSection
            {
                Entries = { new WrapperMenuEntry { Id = id, Label = "Copy", Action = "copyPath" } },
            },
        };
        WrapperMenuContribution contribution = new(settings);
        contribution.RegisterRows();
        try
        {
            NavigateNodeMenuContext context = new()
            {
                Kind = HierarchyMenuCatalog.AppliesTo.File,
                WorkspaceRelativePath = "src/rtl/top.sv",
                FsPath = @"D:\proj\src\rtl\top.sv",
            };

            NavigateNodeMenuBuilder.InvokeResult? result = contribution.Invoke(id, context, null);

            Assert.NotNull(result);
            Assert.Equal("src/rtl/top.sv", result!.ClipboardText);
        }
        finally
        {
            HierarchyMenuCatalog.Unregister(id);
        }
    }

    [Fact]
    public void Invoke_DoesNotRecurseWhenTheRowIsStillMarkedAsContributed()
    {
        // The contributed flag is what routes the id back to the wrapper; if the
        // built-in action were run while the flag is set, Invoke would call
        // itself forever.
        const string id = "testWrapperNoRecursion";
        WrapperSettings settings = new()
        {
            Menu = new WrapperMenuSection
            {
                Entries = { new WrapperMenuEntry { Id = id, Label = "Props", Action = "showProperty" } },
            },
        };
        WrapperMenuContribution contribution = new(settings);
        contribution.RegisterRows();
        try
        {
            NavigateNodeMenuContext context = new()
            {
                Kind = HierarchyMenuCatalog.AppliesTo.File,
                WorkspaceRelativePath = "a.sv",
            };

            NavigateNodeMenuBuilder.InvokeResult? result = contribution.Invoke(id, context, null);

            Assert.NotNull(result);
            // The row declares the server's "showProperty" action, which answers
            // with a FORM kind now (the properties are rendered by the shared form
            // machinery, not as a text dump).
            Assert.Equal(
                SystemVerilogCore.Menus.NodePropertyFormBuilder.FormKind, result!.FormKind);
            // and the marker is restored for the next menu build
            Assert.True(HierarchyMenuCatalog.Find(id)!.ContributedByHost);
        }
        finally
        {
            HierarchyMenuCatalog.Unregister(id);
        }
    }

    [Fact]
    public void GetDisabledReason_LeavesTheDecisionToTheServer()
    {
        // A settings row declares no runtime condition of its own; the server's
        // per-action checks (does the node have a path) still apply because the
        // row keeps its ActionKind.
        WrapperMenuContribution contribution = new(new WrapperSettings());
        Assert.Null(contribution.GetDisabledReason("anything", new NavigateNodeMenuContext()));
    }

    // ------------------------------------------------------------------
    // tool rows
    // ------------------------------------------------------------------

    [Fact]
    public void InvokeTool_WithACommand_IsRunByTheClient()
    {
        const string id = "testWrapperToolWithCommand";
        WrapperSettings settings = new()
        {
            Tools = new WrapperToolsSection
            {
                Entries = { new WrapperToolEntry { Id = id, Label = "T", Command = "a.b" } },
            },
        };
        WrapperMenuContribution contribution = new(settings);
        contribution.RegisterRows();
        try
        {
            ToolMenuContributionResult? result = contribution.InvokeTool(id, null!, 0, 0, 0);

            Assert.NotNull(result);
            // No text and no message: the VS Code command produces the effect.
            Assert.Null(result!.Text);
            Assert.Null(result.Message);
            Assert.Null(contribution.GetToolDisabledReason(id, null!, 0, 0, 0));
        }
        finally
        {
            ToolMenuCatalog.Unregister(id);
        }
    }

    [Fact]
    public void InvokeTool_WithoutACommand_IsReportedAsUnavailable()
    {
        const string id = "testWrapperToolWithoutCommand";
        WrapperSettings settings = new()
        {
            Tools = new WrapperToolsSection
            {
                Entries = { new WrapperToolEntry { Id = id, Label = "T" } },
            },
        };
        WrapperMenuContribution contribution = new(settings);
        contribution.RegisterRows();
        try
        {
            Assert.NotNull(contribution.GetToolDisabledReason(id, null!, 0, 0, 0));
        }
        finally
        {
            ToolMenuCatalog.Unregister(id);
        }
    }

    [Fact]
    public void ToolCommands_ExposesOnlyTheRowsThatNameACommand()
    {
        WrapperSettings settings = new()
        {
            Tools = new WrapperToolsSection
            {
                Entries =
                {
                    new WrapperToolEntry { Id = "withCommand", Command = "a.b" },
                    new WrapperToolEntry { Id = "withoutCommand" },
                },
            },
        };

        IReadOnlyDictionary<string, string> commands = new WrapperMenuContribution(settings).ToolCommands();

        Assert.Equal("a.b", commands["withCommand"]);
        Assert.False(commands.ContainsKey("withoutCommand"));
    }
}
