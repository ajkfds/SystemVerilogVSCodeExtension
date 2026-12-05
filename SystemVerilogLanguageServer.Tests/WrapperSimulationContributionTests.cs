using System;
using System.Collections.Generic;
using System.Linq;
using SystemVerilogCore.Menus;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The wrapper's Simulation submenu: five rows under the server's existing
/// "Simulation" flyout, whose bodies are stubs.
///
/// <para>
/// The rows themselves are real - they are registered into
/// <see cref="HierarchyMenuCatalog"/>, so <c>rtl/hierarchyMenu</c> serves them and
/// the generated <c>package.json</c> declares them - which is what these tests
/// pin. What they deliberately do <b>not</b> pin is any simulator behaviour: the
/// bodies are empty on purpose, so the only thing worth asserting is that they
/// report themselves instead of pretending to have run something.
/// </para>
///
/// <para>
/// The catalog is process-wide, so these tests are in the menu-catalog collection
/// (they register rows and remove them again).
/// </para>
/// </summary>
[Collection(MenuCatalogCollection.Name)]
public class WrapperSimulationContributionTests : IDisposable
{
    public WrapperSimulationContributionTests()
    {
        SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.RegisterRows();
    }

    public void Dispose()
    {
        SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.UnregisterRows();
    }

    /// <summary>
    /// The five rows exist in the flyout, in the order the user listed them.
    /// </summary>
    /// <remarks>
    /// The flyout also holds the server's own "Simulation Setup" row, so this
    /// asserts the RELATIVE order of the wrapper's rows rather than the whole
    /// list: the built-in row stays first (it is the one that shows what would be
    /// compiled), and the stubs follow in the requested order.
    /// </remarks>
    [Fact]
    public void RegisterRows_AddsTheFiveRowsInMenuOrder()
    {
        HierarchyMenuCatalog.Entry? submenu = HierarchyMenuCatalog.Find(
            SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.SubmenuId);
        Assert.NotNull(submenu);
        Assert.True(submenu!.IsSubmenu);

        List<string> ours = HierarchyMenuCatalog.Children(submenu)
            .Select(c => c.Id)
            .Where(id => SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.RowIds.Contains(id))
            .ToList();

        Assert.Equal(
            new[]
            {
                SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.RunSimulationId,
                SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.CreateFileListId,
                SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.ShowWaveViewId,
                SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.OpenSimulationFolderId,
                SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.TerminalOnSimulationFolderId,
            },
            ours);

        // The built-in setup row is still in the flyout, ahead of the stubs.
        List<string> all = HierarchyMenuCatalog.Children(submenu).Select(c => c.Id).ToList();
        int setup = all.IndexOf(HierarchyMenuCatalog.MenuId.SimulationSetup);
        int firstStub = all.IndexOf(SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.RunSimulationId);
        Assert.True(setup >= 0, "the built-in Simulation Setup row must stay in the flyout");
        Assert.True(setup < firstStub, "the setup row stays first");
    }

    /// <summary>
    /// The labels are the ones the user asked for, verbatim.
    /// </summary>
    [Fact]
    public void RegisterRows_UsesTheRequestedLabels()
    {
        Assert.Equal("Run Simulation", LabelOf(
            SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.RunSimulationId));
        Assert.Equal("Create FileList", LabelOf(
            SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.CreateFileListId));
        Assert.Equal("Show WaveView", LabelOf(
            SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.ShowWaveViewId));
        Assert.Equal("Open Simulation Folder", LabelOf(
            SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.OpenSimulationFolderId));
        Assert.Equal("Terminal on Simulation Folder", LabelOf(
            SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.TerminalOnSimulationFolderId));
    }

    /// <summary>
    /// They live in the SAME "Simulation" flyout the server already declares, so
    /// the user sees one submenu instead of two with the same label.
    /// </summary>
    [Fact]
    public void RegisterRows_UsesTheServersSimulationSubmenu()
    {
        Assert.Equal(
            HierarchyMenuCatalog.MenuId.Simulation,
            SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.SubmenuId);

        // The built-in setup row is still there: the wrapper added to the flyout,
        // it did not replace it.
        Assert.NotNull(HierarchyMenuCatalog.Find(HierarchyMenuCatalog.MenuId.SimulationSetup));

        foreach (string id in SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.RowIds)
        {
            Assert.Equal(
                HierarchyMenuCatalog.MenuId.Simulation,
                HierarchyMenuCatalog.ParentOf(id)?.Id);
        }
    }

    /// <summary>
    /// Every row is a host-contributed row for VS Code, so the server hands it
    /// back to the wrapper instead of reporting "no handler".
    /// </summary>
    [Fact]
    public void RegisterRows_MarksTheRowsAsContributedAndVsCodeOnly()
    {
        foreach (string id in SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.RowIds)
        {
            HierarchyMenuCatalog.Entry entry = HierarchyMenuCatalog.Find(id)!;
            Assert.True(entry.ContributedByHost);
            Assert.Equal(HierarchyMenuCatalog.Hosts.VsCode, entry.Hosts);
            // A stub has no built-in meaning: the host runs it.
            Assert.Equal(HierarchyMenuCatalog.ActionKind.None, entry.Action);
            // A file or an instance is what has a simulation to run.
            Assert.True((entry.Targets & HierarchyMenuCatalog.AppliesTo.File) != 0);
            Assert.True((entry.Targets & HierarchyMenuCatalog.AppliesTo.Instance) != 0);
        }
    }

    /// <summary>
    /// They appear in the RTL Hierarchy menu for a file, next to the built-in
    /// simulation setup row.
    /// </summary>
    [Fact]
    public void Menu_ListsTheRowsForAFile()
    {
        NavigateNodeMenuContext context = new()
        {
            Kind = HierarchyMenuCatalog.AppliesTo.File,
            NodeLabel = "top.sv",
            WorkspaceRelativePath = "src/top.sv",
            FsPath = "/tmp/src/top.sv",
            DirPath = "/tmp/src",
        };

        NavigateNodeMenuBuilder.MenuResult menu =
            NavigateNodeMenuBuilder.Build(context, HierarchyMenuCatalog.Hosts.VsCode);

        List<string> ids = menu.Entries.Select(e => e.Id).ToList();
        Assert.Contains(HierarchyMenuCatalog.MenuId.Simulation, ids);

        foreach (string id in SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.RowIds)
        {
            Assert.Contains(id, ids);
        }
    }

    /// <summary>
    /// Running a stub row reports what it would do and where, and does nothing
    /// else: no simulator, no file-system operation, no message.
    /// </summary>
    [Theory]
    [InlineData(SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.RunSimulationId, "Run Simulation")]
    [InlineData(SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.CreateFileListId, "Create FileList")]
    [InlineData(SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.ShowWaveViewId, "Show WaveView")]
    [InlineData(SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.OpenSimulationFolderId, "Open Simulation Folder")]
    [InlineData(SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.TerminalOnSimulationFolderId, "Terminal on Simulation Folder")]
    public void Invoke_ReportsTheStubWithoutDoingAnything(string id, string title)
    {
        NavigateNodeMenuContext context = new()
        {
            Kind = HierarchyMenuCatalog.AppliesTo.File,
            NodeLabel = "top.sv",
            WorkspaceRelativePath = "src/top.sv",
            FsPath = "/tmp/src/top.sv",
            DirPath = "/tmp/src",
        };

        NavigateNodeMenuBuilder.InvokeResult? result =
            SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.Invoke(id, context, null);

        Assert.NotNull(result);
        Assert.Equal(title, result!.Title);
        Assert.Contains("(stub)", result.Text);
        Assert.Contains("top.sv", result.Text);
        // A stub must not claim to have done anything: no operation, no message.
        Assert.Null(result.Operation);
        Assert.Null(result.Message);
        Assert.Null(result.ClipboardText);
        Assert.Null(result.Prompt);
    }

    /// <summary>
    /// A row id that is not one of ours is left to the server, so a wrapper can
    /// add rows but never shadow the built-in ones.
    /// </summary>
    [Fact]
    public void UnknownIds_AreLeftToTheServer()
    {
        Assert.Null(SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.GetDisabledReason(
            "notASimulationRow", new NavigateNodeMenuContext()));
        Assert.Null(SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.Invoke(
            "notASimulationRow", new NavigateNodeMenuContext(), null));

        // ... and a built-in row still answers with its own handling.
        Assert.Null(SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.Invoke(
            HierarchyMenuCatalog.MenuId.CopyPath, new NavigateNodeMenuContext(), null));
    }

    /// <summary>Re-registering must not duplicate the rows.</summary>
    [Fact]
    public void RegisterRows_IsIdempotent()
    {
        SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.RegisterRows();
        SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.RegisterRows();

        HierarchyMenuCatalog.Entry submenu =
            HierarchyMenuCatalog.Find(SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.SubmenuId)!;

        int simulationRows = HierarchyMenuCatalog.Children(submenu)
            .Count(c => c.Id.StartsWith("wrapperSimulation.", StringComparison.Ordinal));
        Assert.Equal(
            SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.RowIds.Count,
            simulationRows);
    }

    /// <summary>
    /// Unregistering removes them again, so a host that stops offering the
    /// feature leaves no dead rows behind.
    /// </summary>
    [Fact]
    public void UnregisterRows_RemovesThem()
    {
        SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.UnregisterRows();

        foreach (string id in SystemVerilogLanguageServerWrapper.WrapperSimulationContribution.RowIds)
        {
            Assert.Null(HierarchyMenuCatalog.Find(id));
        }
    }

    private static string LabelOf(string id)
    {
        HierarchyMenuCatalog.Entry? entry = HierarchyMenuCatalog.Find(id);
        Assert.NotNull(entry);
        return entry!.Label;
    }
}
