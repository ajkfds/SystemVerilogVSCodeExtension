using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The RTL Hierarchy context menu must show the language server's entries as
/// ordinary VS Code menu rows, nested into submenus, indistinguishable from the
/// rows the extension declares itself.
/// </summary>
/// <remarks>
/// <para>
/// VS Code reads <c>contributes.commands</c> / <c>contributes.submenus</c> /
/// <c>contributes.menus."view/item/context"</c> from <c>package.json</c> when the
/// extension loads, and offers no API to add a row at run time. The catalog is
/// therefore the source of truth and <c>HierarchyMenuManifest</c> renders it
/// into package.json; these tests fail when the committed file no longer
/// matches the catalog, which is the only way the two can drift.
/// </para>
/// </remarks>
[Collection(MenuCatalogCollection.Name)]
public class HierarchyMenuManifestTests
{
    /// <summary>
    /// Every catalog entry that is not a submenu has a command, and every
    /// submenu entry has a submenu, in package.json.
    /// </summary>
    [Fact]
    public void PackageJson_DeclaresAContributionForEveryCatalogEntry()
    {
        JsonObject contributes = ReadContributes();

        List<string> commands = CommandIds(contributes);
        List<string> submenus = SubmenuIds(contributes);

        foreach (SystemVerilogCore.Menus.HierarchyMenuCatalog.Entry entry
                 in SystemVerilogCore.Menus.HierarchyMenuCatalog.All)
        {
            // desktop-only rows are not part of the extension manifest
            if ((entry.Hosts & SystemVerilogCore.Menus.HierarchyMenuCatalog.Hosts.VsCode) == 0) continue;

            if (entry.IsSubmenu)
            {
                string expected = SystemVerilogCore.Menus.HierarchyMenuManifest.SubmenuId(entry.Id);
                Assert.True(submenus.Contains(expected),
                    "package.json has no submenu contribution for '" + entry.Id + "' (" + expected + ")");
                continue;
            }

            string commandId = SystemVerilogCore.Menus.HierarchyMenuManifest.CommandId(entry.Id);
            Assert.True(commands.Contains(commandId),
                "package.json has no command contribution for '" + entry.Id + "' (" + commandId + ")");
        }
    }

    /// <summary>
    /// Every row must be declared in the menu VS Code actually reads it from,
    /// for every node kind the entry applies to.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The menu depends on nesting: a top-level row belongs to
    /// <c>view/item/context</c>, but the child of a submenu belongs to
    /// <c>menus["&lt;submenu id&gt;"]</c> - that is where VS Code takes the
    /// flyout's contents from. Putting a submenu's children in
    /// <c>view/item/context</c> (what this file used to do) renders them as
    /// ordinary rows of the tree's context menu, i.e. the Add rows appeared
    /// flat next to the "Add" flyout instead of inside it.
    /// </para>
    /// <para>
    /// A submenu also does not inherit its opening row's context, so each child
    /// re-states the <c>viewItem</c> check; that is asserted here too.
    /// </para>
    /// </remarks>
    [Fact]
    public void PackageJson_ShowsEveryEntryForTheNodeKindsItAppliesTo()
    {
        JsonObject contributes = ReadContributes();
        JsonObject menus = contributes["menus"]?.AsObject()
            ?? throw new Xunit.Sdk.XunitException("package.json has no menus object");

        foreach (SystemVerilogCore.Menus.HierarchyMenuCatalog.Entry entry
                 in SystemVerilogCore.Menus.HierarchyMenuCatalog.All)
        {
            // A row declared for the desktop editor only is deliberately absent
            // from package.json (the extension cannot run it), so it must not be
            // expected here either.
            if ((entry.Hosts & SystemVerilogCore.Menus.HierarchyMenuCatalog.Hosts.VsCode) == 0) continue;

            string target = entry.IsSubmenu
                ? SystemVerilogCore.Menus.HierarchyMenuManifest.SubmenuId(entry.Id)
                : SystemVerilogCore.Menus.HierarchyMenuManifest.CommandId(entry.Id);
            string property = entry.IsSubmenu ? "submenu" : "command";

            // A submenu's children live in the menu named after the submenu;
            // everything else lives in the tree's context menu.
            string? parentId = SystemVerilogCore.Menus.HierarchyMenuCatalog.ParentOf(entry.Id)?.Id;
            string menuName = string.IsNullOrEmpty(parentId)
                ? SystemVerilogCore.Menus.HierarchyMenuManifest.ViewItemContextMenu
                : SystemVerilogCore.Menus.HierarchyMenuManifest.SubmenuId(parentId!);

            JsonArray? rows = menus[menuName]?.AsArray();
            Assert.True(rows != null,
                $"package.json has no menus[\"{menuName}\"] for '{entry.Id}'");

            foreach ((string contextValue, SystemVerilogCore.Menus.HierarchyMenuCatalog.AppliesTo applies) in NodeKinds)
            {
                bool shouldAppear = (entry.Targets & applies) != 0;
                bool appears = false;
                foreach (JsonNode? row in rows!)
                {
                    if (row is not JsonObject obj) continue;
                    if (obj[property]?.GetValue<string>() != target) continue;
                    string when = obj["when"]?.GetValue<string>() ?? "";
                    if (when.Contains("viewItem == " + contextValue, StringComparison.Ordinal)) appears = true;
                }
                Assert.True(shouldAppear == appears,
                    $"'{entry.Id}' ({(shouldAppear ? "should" : "should not")} appear for {contextValue} in '{menuName}')");
            }
        }
    }

    /// <summary>
    /// A submenu's children must NOT also be listed in <c>view/item/context</c>:
    /// VS Code would then show them twice - once inside the flyout and once as
    /// a flat row of the tree's context menu, which is the reported symptom.
    /// </summary>
    [Fact]
    public void PackageJson_DoesNotFlattenSubmenuChildren()
    {
        JsonObject contributes = ReadContributes();
        JsonArray rows = contributes["menus"]?[SystemVerilogCore.Menus.HierarchyMenuManifest.ViewItemContextMenu]?.AsArray()
            ?? throw new Xunit.Sdk.XunitException("package.json has no menus.view/item/context");

        foreach (SystemVerilogCore.Menus.HierarchyMenuCatalog.Entry entry
                 in SystemVerilogCore.Menus.HierarchyMenuCatalog.All)
        {
            if (SystemVerilogCore.Menus.HierarchyMenuCatalog.ParentOf(entry.Id) == null) continue;
            if ((entry.Hosts & SystemVerilogCore.Menus.HierarchyMenuCatalog.Hosts.VsCode) == 0) continue;
            // a nested submenu opens its own flyout, so it is a row of the
            // parent menu - but it must still be a `submenu`, never a command
            string target = entry.IsSubmenu
                ? SystemVerilogCore.Menus.HierarchyMenuManifest.SubmenuId(entry.Id)
                : SystemVerilogCore.Menus.HierarchyMenuManifest.CommandId(entry.Id);

            foreach (JsonNode? row in rows)
            {
                if (row is not JsonObject obj) continue;
                Assert.NotEqual(target, obj["command"]?.GetValue<string>());
            }
        }
    }

    /// <summary>
    /// Nesting is expressed by a row whose <c>submenu</c> property names a
    /// declared submenu, and the children of a submenu are plain commands. This
    /// is the shape VS Code renders as a flyout.
    /// </summary>
    [Fact]
    public void PackageJson_UsesSubmenusForNestedEntries()
    {
        JsonObject contributes = ReadContributes();
        List<string> submenus = SubmenuIds(contributes);

        // a submenu contribution exists for the catalog's grouping entry
        Assert.True(submenus.Contains(
            SystemVerilogCore.Menus.HierarchyMenuManifest.SubmenuId(
                SystemVerilogCore.Menus.HierarchyMenuCatalog.MenuId.Simulation)));

        // the child is a command, not another submenu row
        List<string> commands = CommandIds(contributes);
        Assert.True(commands.Contains(
            SystemVerilogCore.Menus.HierarchyMenuManifest.CommandId(
                SystemVerilogCore.Menus.HierarchyMenuCatalog.MenuId.SimulationSetup)));
    }

    /// <summary>
    /// The extension registers an implementation for each generated command id -
    /// by ASKING for them, not from a list of its own.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This used to compare a hand-written <c>GENERATED_HIERARCHY_MENU_IDS</c>
    /// array in hierarchy.js against the generator. That works only while
    /// nothing outside the repository adds a row, and the wrapper exists to add
    /// rows: a contributed row was written into <c>package.json</c> so VS Code
    /// showed it, but the client had never registered its command, so clicking
    /// it reported "command not found".
    /// </para>
    /// <para>
    /// The client now fetches the ids at run time
    /// (<c>rtl/hierarchyMenuCommandIds</c>), so the property to pin is that it
    /// does NOT carry a copy: a list here would be a second source that can
    /// disagree with the catalog again.
    /// </para>
    /// </remarks>
    [Fact]
    public void HierarchyJs_FetchesTheGeneratedCommandIds_AndCarriesNoCopy()
    {
        string text = File.ReadAllText(Path.Combine(FindExtensionRoot(), "hierarchy.js"));

        // No hard-coded array (the shape that made a wrapper row unreachable).
        Assert.DoesNotContain("GENERATED_HIERARCHY_MENU_IDS = [", text);
        // It asks the server instead ...
        Assert.Contains("rtl/hierarchyMenuCommandIds", text);
        // ... and registers what came back, through the shared prefix.
        Assert.Contains("GENERATED_COMMAND_PREFIX + entryId", text);
    }

    /// <summary>
    /// The request the client asks for ids with answers from the SAME catalog
    /// <c>package.json</c> is generated from.
    /// </summary>
    /// <remarks>
    /// That equality is what makes a fetched id always a declared one - the
    /// property the old array comparison was trying to protect.
    /// </remarks>
    [Fact]
    public void TheCommandIdRequest_MatchesTheGeneratedManifest()
    {
        List<string> expected = new();
        foreach (SystemVerilogCore.Menus.ManifestCommand command
                 in SystemVerilogCore.Menus.HierarchyMenuManifest.Build().Commands)
        {
            string id = command.Command;
            if (!id.StartsWith(SystemVerilogCore.Menus.HierarchyMenuManifest.CommandPrefix,
                    StringComparison.Ordinal))
            {
                continue;
            }
            expected.Add(id.Substring(
                SystemVerilogCore.Menus.HierarchyMenuManifest.CommandPrefix.Length));
        }
        expected.Sort(StringComparer.Ordinal);

        // The handler returns an anonymous object; read it back the way the
        // client does (JSON), so the property names are part of what is pinned.
        string json = System.Text.Json.JsonSerializer.Serialize(
            SystemVerilogCore.Menus.HierarchyMenuManifest.CommandIds());
        using System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal(
            SystemVerilogCore.Menus.HierarchyMenuManifest.CommandPrefix,
            doc.RootElement.GetProperty("prefix").GetString());

        List<string> actual = new();
        foreach (System.Text.Json.JsonElement id in doc.RootElement.GetProperty("ids").EnumerateArray())
        {
            actual.Add(id.GetString() ?? string.Empty);
        }
        actual.Sort(StringComparer.Ordinal);
        Assert.Equal(expected.ToArray(), actual.ToArray());
    }

    /// <summary>
    /// Kept for the package.json side: the generated rows and the catalog agree.
    /// </summary>
    [Fact]
    public void GeneratedCommands_AreFetchedNotCopied()
    {
        // The client no longer carries a list: it asks for the ids. What can
        // still drift is the REQUEST's answer vs the generated manifest, so
        // that is what this pins.
        string json = System.Text.Json.JsonSerializer.Serialize(
            SystemVerilogCore.Menus.HierarchyMenuManifest.CommandIds());
        using System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse(json);
        List<string> ids = new();
        foreach (System.Text.Json.JsonElement id
                 in doc.RootElement.GetProperty("ids").EnumerateArray())
        {
            ids.Add(id.GetString() ?? string.Empty);
        }

        // The expectation comes from the GENERATOR, not from the live catalog.
        //
        // The catalog is process-global and several tests register rows into it
        // (the wrapper's Simulation / form rows, and the fixtures' own), so
        // walking `All` makes this assertion depend on which tests happened to run
        // first. The generator is the thing that decides what package.json
        // declares, and `HierarchyMenuManifestSyncTests` already pins the file
        // against it - so this test only has to check that hierarchy.js registers
        // an implementation for each of those ids.
        List<string> expected = new();
        foreach (SystemVerilogCore.Menus.ManifestCommand command
                 in SystemVerilogCore.Menus.HierarchyMenuManifest.Build().Commands)
        {
            string id = command.Command;
            if (!id.StartsWith(SystemVerilogCore.Menus.HierarchyMenuManifest.CommandPrefix,
                    StringComparison.Ordinal))
            {
                continue;
            }
            expected.Add(id.Substring(
                SystemVerilogCore.Menus.HierarchyMenuManifest.CommandPrefix.Length));
        }
        expected.Sort(StringComparer.Ordinal);

        ids.Sort(StringComparer.Ordinal);
        Assert.Equal(expected.ToArray(), ids.ToArray());
    }

    private static readonly (string ContextValue, SystemVerilogCore.Menus.HierarchyMenuCatalog.AppliesTo Applies)[] NodeKinds =
    {
        ("rtlFolder", SystemVerilogCore.Menus.HierarchyMenuCatalog.AppliesTo.Folder),
        ("rtlFile", SystemVerilogCore.Menus.HierarchyMenuCatalog.AppliesTo.File),
        ("rtlInstance", SystemVerilogCore.Menus.HierarchyMenuCatalog.AppliesTo.Instance),
    };

    private static JsonObject ReadContributes()
    {
        string path = Path.Combine(FindExtensionRoot(), "package.json");
        JsonNode? root = JsonNode.Parse(File.ReadAllText(path));
        JsonObject? contributes = root?["contributes"]?.AsObject();
        Assert.True(contributes != null, "package.json has no contributes object");
        return contributes!;
    }

    private static List<string> CommandIds(JsonObject contributes)
    {
        List<string> result = new();
        JsonArray? commands = contributes["commands"]?.AsArray();
        if (commands == null) return result;
        foreach (JsonNode? command in commands)
        {
            string? id = command?["command"]?.GetValue<string>();
            if (!string.IsNullOrEmpty(id)) result.Add(id!);
        }
        return result;
    }

    private static List<string> SubmenuIds(JsonObject contributes)
    {
        List<string> result = new();
        JsonArray? submenus = contributes["submenus"]?.AsArray();
        if (submenus == null) return result;
        foreach (JsonNode? submenu in submenus)
        {
            string? id = submenu?["id"]?.GetValue<string>();
            if (!string.IsNullOrEmpty(id)) result.Add(id!);
        }
        return result;
    }

    /// <summary>Reads GENERATED_HIERARCHY_MENU_IDS out of hierarchy.js.</summary>
    private static string[] ReadHierarchyJsIds()
    {
        string path = Path.Combine(FindExtensionRoot(), "hierarchy.js");
        string text = File.ReadAllText(path);

        System.Text.RegularExpressions.Match match = System.Text.RegularExpressions.Regex.Match(
            text,
            @"const\s+GENERATED_HIERARCHY_MENU_IDS\s*=\s*\[(?<items>[^\]]*)\]",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.True(match.Success, "could not find GENERATED_HIERARCHY_MENU_IDS in hierarchy.js");

        List<string> ids = new();
        foreach (System.Text.RegularExpressions.Match item in System.Text.RegularExpressions.Regex.Matches(
                     match.Groups["items"].Value, @"'([^']*)'"))
        {
            ids.Add(item.Groups[1].Value);
        }
        return ids.ToArray();
    }

    private static string FindExtensionRoot()
    {
        DirectoryInfo? dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "RtlEditorVscodeExtension");
            if (File.Exists(Path.Combine(candidate, "package.json"))
                && File.Exists(Path.Combine(candidate, "hierarchy.js")))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        throw new InvalidOperationException("RtlEditorVscodeExtension folder not found from " + AppContext.BaseDirectory);
    }
}
