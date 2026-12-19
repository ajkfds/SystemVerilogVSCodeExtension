using System;
using System.Collections.Generic;
using System.Linq;
using SystemVerilogCore.Menus;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The <b>Remove from Workspace</b> row: take a workspace folder out of the
/// window without deleting anything.
/// </summary>
/// <remarks>
/// <para>
/// The tree's top level is the set of projects, and a user who opened a folder by
/// mistake had no way to take it out short of editing the workspace file by hand.
/// </para>
/// <para>
/// The row only ever <b>answers with a client operation</b>: only the host knows
/// which folders it opened, so the server cannot perform the removal. That is the
/// same split the create / delete rows use.
/// </para>
/// </remarks>
[Collection(MenuCatalogCollection.Name)]
public class RemoveFromWorkspaceTests
{
    private static NavigateNodeMenuContext ProjectContext(string fsPath)
        => new()
        {
            Kind = HierarchyMenuCatalog.AppliesTo.Project,
            NodeLabel = "proj",
            FsPath = fsPath,
            DirPath = fsPath,
        };

    /// <summary>The row is offered for a project node, and only there.</summary>
    /// <remarks>
    /// A sub-folder or a file belongs to the workspace through its root, so
    /// "remove" on those would be ambiguous - and Delete already covers deleting.
    /// </remarks>
    [Fact]
    public void TheRow_IsOfferedForAProjectOnly()
    {
        HierarchyMenuCatalog.Entry? entry =
            HierarchyMenuCatalog.Find(HierarchyMenuCatalog.MenuId.RemoveFromWorkspace);
        Assert.NotNull(entry);

        Assert.True((entry!.Targets & HierarchyMenuCatalog.AppliesTo.Project) != 0);
        Assert.True((entry.Targets & HierarchyMenuCatalog.AppliesTo.Folder) == 0);
        Assert.True((entry.Targets & HierarchyMenuCatalog.AppliesTo.File) == 0);
        Assert.True((entry.Targets & HierarchyMenuCatalog.AppliesTo.Instance) == 0);

        Assert.Equal(HierarchyMenuCatalog.ActionKind.RemoveFromWorkspace, entry.Action);
    }

    /// <summary>Invoking it returns a client operation, and touches nothing else.</summary>
    [Fact]
    public void InvokingIt_ReturnsAClientOperation()
    {
        NavigateNodeMenuBuilder.InvokeResult result =
            NavigateNodeMenuBuilder.Invoke(
                HierarchyMenuCatalog.MenuId.RemoveFromWorkspace,
                ProjectContext("/work/rtl"),
                null);

        Assert.NotNull(result.Operation);
        Assert.Equal("removeWorkspaceFolder", result.Operation!.Kind);
        Assert.Equal("/work/rtl", result.Operation.Path);

        // NOT a delete: nothing on disk is touched, which is the whole point.
        Assert.NotEqual("delete", result.Operation.Kind);
        Assert.Null(result.Operation.Content);
    }

    /// <summary>
    /// A node with no folder path is refused rather than removing "nothing".
    /// </summary>
    [Fact]
    public void AProjectWithoutAPath_IsRefused()
    {
        NavigateNodeMenuBuilder.InvokeResult result =
            NavigateNodeMenuBuilder.Invoke(
                HierarchyMenuCatalog.MenuId.RemoveFromWorkspace,
                ProjectContext(string.Empty),
                null);

        Assert.Null(result.Operation);
        Assert.False(string.IsNullOrEmpty(result.Message));
    }

    /// <summary>
    /// The row is disabled (with a reason) for anything that is not a project.
    /// </summary>
    /// <remarks>
    /// The menu is built before anything runs, so an inapplicable row must be
    /// greyed out rather than fail on click.
    /// </remarks>
    [Fact]
    public void TheRow_IsDisabledForNonProjectNodes()
    {
        // Through Build, which is the public surface: the reason a row is greyed
        // out is what the menu carries, and that is what the client renders.
        NavigateNodeMenuContext file = new()
        {
            Kind = HierarchyMenuCatalog.AppliesTo.File,
            FsPath = "/work/rtl/top.sv",
            DirPath = "/work/rtl",
        };

        // The row is not OFFERED for a file at all: its Targets say Project only,
        // so the builder filters it out before the enabled check ever runs. (An
        // entry that cannot apply is absent, not greyed - that is how every other
        // node-kind row behaves.)
        NavigateNodeMenuBuilder.MenuEntry? forFile = NavigateNodeMenuBuilder
            .Build(file, HierarchyMenuCatalog.Hosts.VsCode)
            .Entries
            .FirstOrDefault(e => e.Id == HierarchyMenuCatalog.MenuId.RemoveFromWorkspace);
        Assert.Null(forFile);

        // ... and it is enabled for a project.
        NavigateNodeMenuBuilder.MenuEntry? forProject = NavigateNodeMenuBuilder
            .Build(ProjectContext("/work/rtl"), HierarchyMenuCatalog.Hosts.VsCode)
            .Entries
            .FirstOrDefault(e => e.Id == HierarchyMenuCatalog.MenuId.RemoveFromWorkspace);

        Assert.NotNull(forProject);
        Assert.True(forProject!.Enabled);
    }

    /// <summary>
    /// The client performs the removal through VS Code's own folder API.
    /// </summary>
    /// <remarks>
    /// A script assertion: the operation is plain JS in <c>hierarchy.js</c>, and
    /// the thing worth pinning is that it calls
    /// <c>workspace.updateWorkspaceFolders</c> (the API that changes the window)
    /// and not something that deletes files.
    /// </remarks>
    [Fact]
    public void TheClient_PerformsItThroughTheWorkspaceApi()
    {
        string text = ReadHierarchy();
        int at = text.IndexOf("case 'removeWorkspaceFolder'", StringComparison.Ordinal);
        Assert.True(at >= 0, "hierarchy.js does not handle removeWorkspaceFolder");

        // Up to the NEXT case, so the window cannot bleed into the delete row
        // that follows it (a fixed length did exactly that).
        int next = text.IndexOf("case '", at + 10, StringComparison.Ordinal);
        string handler = next > at ? text.Substring(at, next - at) : text.Substring(at);

        Assert.Contains("updateWorkspaceFolders", handler);
        // It must NOT delete: that is the Delete row's job.
        Assert.DoesNotContain("workspace.fs.delete", handler);
    }

    /// <summary>
    /// The top-level menu must not be split into a group per row: VS Code draws a
    /// separator between groups, so every extra group is another rule plus its
    /// padding - which is what made the menu look spread out.
    /// </summary>
    /// <remarks>
    /// Pinned as a COUNT rather than an exact numbering, so renumbering the rows
    /// stays free: what matters is how many separators the user sees, and that is
    /// the number of distinct groups the tree's top level uses.
    /// </remarks>
    [Fact]
    public void TheTopLevelMenu_UsesFewGroups()
    {
        // Built-in rows only: a host-contributed row (the wrapper's settings form,
        // group 70) is added at run time and is not part of the shape this test is
        // about - and counting it would make the assertion depend on which tests
        // registered rows first.
        List<int> groups = HierarchyMenuCatalog.Root
            .Where(e => (e.Hosts & HierarchyMenuCatalog.Hosts.VsCode) != 0)
            .Where(e => !e.ContributedByHost)
            .Select(e => e.Group)
            .Distinct()
            .ToList();

        // Was 6 groups for ~10 rows (010/015/020/040/050/060/070) before the
        // rows were consolidated; 4 is the current shape (add / design / look /
        // remove) and leaves room for one more without going back to a rule
        // between every pair of rows.
        Assert.True(groups.Count <= 4,
            "the top-level menu uses " + groups.Count + " groups ("
            + string.Join(", ", groups.OrderBy(g => g))
            + "), so VS Code draws that many separators");
    }

    private static string ReadHierarchy()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "RtlEditorVscodeExtension", "hierarchy.js");
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
            dir = dir.Parent;
        }
        throw new InvalidOperationException("hierarchy.js not found");
    }
}
