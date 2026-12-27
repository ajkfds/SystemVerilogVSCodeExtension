using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using SystemVerilogCore;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// A typedef is a type ALIAS, not a compilation unit: the simulation setup must
/// not report one as an unresolved module.
/// </summary>
/// <remarks>
/// <para>
/// <b>The reported symptom.</b> "Simulation Setup (files)" listed typedef'd type
/// names under <c>unresolved</c> - e.g. <c>top.sv:payload_t</c> for
/// <c>typedef struct { ... } payload_t;</c>.
/// </para>
/// <para>
/// <b>Why it happened.</b> <c>SimulationSetup</c> treats a declaration whose type
/// is a <c>UserDefinedType</c> as a class dependency and asks
/// <c>UnitNameSpace</c> for the file that declares the name. That table only
/// holds <b>compilation-unit-scope</b> declarations, so a typedef declared
/// inside a module was never there - and the lookup failure was reported as a
/// missing module. Worse, a typedef of a plain data type (<c>struct</c>,
/// <c>enum</c>, a vector) never names a compilation unit at all: the alias
/// lives in the file being compiled, so there is nothing to collect and nothing
/// to report.
/// </para>
/// </remarks>
public class SimulationSetupTypedefTests : IDisposable
{
    private readonly string _root;

    public SimulationSetupTypedefTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_typedef_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
    }

    // ---- harness ------------------------------------------------------

    private InMemoryProject CreateProject(out InMemorySystemVerilogCore core)
    {
        core = new InMemorySystemVerilogCore();
        InMemoryProject project = (InMemoryProject)core.GetOrCreateProjectPublic("probe");
        project.SetPluginRootPath(_root);
        return project;
    }

    private InMemoryFile Add(InMemoryProject project, string name, string text)
    {
        string path = Path.Combine(_root, name);
        File.WriteAllText(path, text);
        project.AddOrUpdateFile(new Uri(path).AbsoluteUri, path, text, true);
        return (InMemoryFile)project.FindFile(new Uri(path).AbsoluteUri)!;
    }

    /// <summary>Builds the setup the way the menu row does.</summary>
    private static SystemVerilogCore.Data.SimulationSetup Collect(
        InMemorySystemVerilogCore core, InMemoryProject project, InMemoryFile top)
    {
        LspHandler.IndexFilesForTest(new[] { top }, CancellationToken.None);
        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, top, CancellationToken.None);

        SystemVerilogCore.Data.SimulationSetup? setup =
            SystemVerilogCore.Data.SimulationSetup.Create(top, "top");
        Assert.NotNull(setup);
        return setup!;
    }

    // ---- the reported defect ------------------------------------------

    /// <summary>
    /// A <c>struct</c> typedef declared inside the module that uses it must not
    /// appear under <c>unresolved</c>.
    /// </summary>
    [Fact]
    public void AModuleScopeStructTypedef_IsNotReportedAsUnresolved()
    {
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        InMemoryFile top = Add(project, "top.sv",
            "module top;\n"
            + "  typedef struct packed { logic a; } payload_t;\n"
            + "  payload_t payload;\n"
            + "endmodule\n");

        SystemVerilogCore.Data.SimulationSetup setup = Collect(core, project, top);

        Assert.Empty(setup.UnfoundModules);
    }

    /// <summary>
    /// A typedef of a plain vector is a type alias too: no file to collect, and
    /// nothing to report.
    /// </summary>
    [Fact]
    public void AModuleScopeVectorTypedef_IsNotReportedAsUnresolved()
    {
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        InMemoryFile top = Add(project, "top.sv",
            "module top;\n"
            + "  typedef logic [7:0] byte_t;\n"
            + "  byte_t data;\n"
            + "endmodule\n");

        SystemVerilogCore.Data.SimulationSetup setup = Collect(core, project, top);

        Assert.Empty(setup.UnfoundModules);
    }

    /// <summary>
    /// A typedef of a nested typedef chain is still only an alias.
    /// </summary>
    [Fact]
    public void AChainedTypedef_IsNotReportedAsUnresolved()
    {
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        InMemoryFile top = Add(project, "top.sv",
            "module top;\n"
            + "  typedef logic [7:0] byte_t;\n"
            + "  typedef byte_t word_t;\n"
            + "  word_t word;\n"
            + "endmodule\n");

        SystemVerilogCore.Data.SimulationSetup setup = Collect(core, project, top);

        Assert.Empty(setup.UnfoundModules);
    }

    // ---- the direction the fix must not break -------------------------

    /// <summary>
    /// A variable whose type is a CLASS still pulls that class's file into the
    /// compile list - the reason the class walk exists.
    /// </summary>
    [Fact]
    public void AClassTypedVariable_StillCollectsTheClassFile()
    {
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        Add(project, "cls.sv", "class c;\nendclass\n");
        InMemoryFile top = Add(project, "top.sv",
            "module top;\n"
            + "  c obj;\n"
            + "endmodule\n");

        SystemVerilogCore.Data.SimulationSetup setup = Collect(core, project, top);

        Assert.Empty(setup.UnfoundModules);
        Assert.Contains(setup.Files,
            f => f.FileRelativePath.EndsWith("cls.sv", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A typedef that aliases a class still collects that class's file: the
    /// alias is not a compilation unit, but the type behind it is.
    /// </summary>
    [Fact]
    public void AClassTypedef_StillCollectsTheClassFile()
    {
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        Add(project, "cls.sv", "class c;\nendclass\n");
        InMemoryFile top = Add(project, "top.sv",
            "module top;\n"
            + "  typedef c c_alias_t;\n"
            + "  c_alias_t obj;\n"
            + "endmodule\n");

        SystemVerilogCore.Data.SimulationSetup setup = Collect(core, project, top);

        Assert.Empty(setup.UnfoundModules);
        Assert.Contains(setup.Files,
            f => f.FileRelativePath.EndsWith("cls.sv", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A genuinely missing module is still reported: the fix must not silence
    /// the report it exists for.
    /// </summary>
    [Fact]
    public void AReallyMissingModule_IsStillReported()
    {
        InMemoryProject project = CreateProject(out InMemorySystemVerilogCore core);
        InMemoryFile top = Add(project, "top.sv",
            "module top;\n"
            + "  typedef struct packed { logic a; } payload_t;\n"
            + "  payload_t payload;\n"
            + "  nowhere u_missing();\n"
            + "endmodule\n");

        SystemVerilogCore.Data.SimulationSetup setup = Collect(core, project, top);

        Assert.Contains(setup.UnfoundModules, entry => entry.Contains("nowhere"));
        Assert.DoesNotContain(setup.UnfoundModules, entry => entry.Contains("payload_t"));
    }
}
