using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace SystemVerilogLanguageServer.Tests
{
    /// <summary>
    /// Regression tests for <c>pluginVerilog.Data.SimulationSetup</c>.
    ///
    /// The NavigatePanel (VerilogCommon.Updater) and SimulationSetup walk the
    /// same instance hierarchy, but through different data:
    ///   - Updater uses BuildingBlock.GetBuildingBlockInstantiations() and
    ///     builds one instance per building block when a file declares several.
    ///   - SimulationSetup used to look the child instance up in file.Items,
    ///     which only holds the internal instantiations when the file declares
    ///     exactly ONE building block.
    /// A file with several building blocks therefore lost its whole subtree in
    /// the setup even though the NavigatePanel could expand it.
    /// </summary>
    public class SimulationSetupTests : IDisposable
    {
        private readonly string _root;

        public SimulationSetupTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "svlsp_simsetup_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch { /* best effort */ }
        }

        private static void EnsurePluginRegistered()
        {
            if (CodeEditor2.Global.FileTypes.Count == 0)
            {
                new pluginVerilog.Plugin().Register();
            }
        }

        private class TestProject : CodeEditor2.Data.Project
        {
            [System.Diagnostics.CodeAnalysis.SetsRequiredMembers]
            public TestProject(string name, string path) : base(name, path, "") { }
        }

        /// <summary>
        /// Builds a VerilogFile backed by a real file on disk and parses it with
        /// the real (UI-free) parser.
        /// </summary>
        private static async Task<pluginVerilog.Data.VerilogFile> CreateParsedFile(
            CodeEditor2.Data.Project project, string relativePath, string text)
        {
            string absolute = project.GetAbsolutePath(relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(absolute)!);
            File.WriteAllText(absolute, text);

            pluginVerilog.Data.VerilogFile file = new pluginVerilog.Data.VerilogFile()
            {
                Name = Path.GetFileName(relativePath),
                Project = project,
                RelativePath = relativePath
            };
            file.SystemVerilog = true;

            SystemVerilogCore.Verilog.ParsedDocument? parsed =
                await pluginVerilog.CoreBridge.ParseEngine.ParseSystemVerilogAsync(text, file);
            Assert.NotNull(parsed);
            return file;
        }

        private static CodeEditor2.Data.Project CreateProject(string name, string root)
        {
            TestProject project = new TestProject(name, root);
            project.ProjectProperties.Add(
                pluginVerilog.Plugin.StaticID,
                new pluginVerilog.ProjectProperty(project, new pluginVerilog.ProjectProperty.Setup()));
            return project;
        }

        /// <summary>
        /// A file that declares several building blocks (here: a package plus
        /// the top module) must still contribute the modules instantiated by
        /// the top module to the setup. file.Items holds one instance per
        /// building block in that case, so the old file.Items lookup missed
        /// the child module entirely.
        /// </summary>
        [Fact]
        public async Task MultiBuildingBlockFile_CollectsInstantiatedModule()
        {
            EnsurePluginRegistered();

            CodeEditor2.Data.Project project = CreateProject("simsetup_multi", _root);

            // leaf module in its own file
            await CreateParsedFile(project, "leaf.sv",
                """
                module leaf;
                endmodule
                """);

            // top file declares a package AND the top module that instances leaf
            pluginVerilog.Data.VerilogFile top = await CreateParsedFile(project, "top.sv",
                """
                package pkg;
                endpackage

                module top;
                    leaf u_leaf();
                endmodule
                """);

            SystemVerilogCore.Data.SimulationSetup? setup = SystemVerilogCore.Data.SimulationSetup.Create(top);
            Assert.NotNull(setup);

            // the instantiated leaf module's source file must be collected
            Assert.Contains(setup!.Files, f => f.FileRelativePath.EndsWith("leaf.sv", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// A stale "unfound module" entry (recorded by an earlier parse pass and
        /// never cleared) must not drop the whole subtree of the file. The
        /// NavigatePanel expands the resolved instances of that same file, so
        /// the setup has to collect them too.
        /// </summary>
        [Fact]
        public async Task StaleUnfoundEntry_DoesNotDropTheSubtree()
        {
            EnsurePluginRegistered();

            CodeEditor2.Data.Project project = CreateProject("simsetup_unfound", _root);

            await CreateParsedFile(project, "leaf.sv",
                """
                module leaf;
                endmodule
                """);

            pluginVerilog.Data.VerilogFile top = await CreateParsedFile(project, "top.sv",
                """
                module top;
                    leaf u_leaf();
                endmodule
                """);

            // simulate a stale unfound entry left over from an earlier pass
            top.VerilogParsedDocument!.UnfoundModules.Add("some_removed_module");

            SystemVerilogCore.Data.SimulationSetup? setup = SystemVerilogCore.Data.SimulationSetup.Create(top);
            Assert.NotNull(setup);

            // the resolved leaf instance must still be collected
            Assert.Contains(setup!.Files, f => f.FileRelativePath.EndsWith("leaf.sv", StringComparison.OrdinalIgnoreCase));
            // and the stale entry is surfaced instead of silently ignored
            Assert.Contains(setup.UnfoundModules, m => m.Contains("some_removed_module", StringComparison.Ordinal));
        }

        /// <summary>
        /// The top file itself is a compile unit: the simulator has to be given
        /// it. Nothing else adds it (the traversal only records the files it
        /// reaches through references).
        /// </summary>
        [Fact]
        public async Task TopFile_IsIncludedInFiles()
        {
            EnsurePluginRegistered();

            CodeEditor2.Data.Project project = CreateProject("simsetup_top", _root);

            pluginVerilog.Data.VerilogFile top = await CreateParsedFile(project, "top.sv",
                """
                module top;
                endmodule
                """);

            SystemVerilogCore.Data.SimulationSetup? setup = SystemVerilogCore.Data.SimulationSetup.Create(top);
            Assert.NotNull(setup);

            Assert.Contains(setup!.Files, f => f.FileRelativePath.EndsWith("top.sv", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(setup.GetAllFiles(), f => f.FileRelativePath.EndsWith("top.sv", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// An imported package and a class used by a variable declaration are
        /// compile units of the setup as well (they used to be skipped because
        /// the corresponding branches were left as TODO).
        /// </summary>
        [Fact]
        public async Task ImportedPackageAndClass_AreCollected()
        {
            EnsurePluginRegistered();

            CodeEditor2.Data.Project project = CreateProject("simsetup_pkg", _root);

            await CreateParsedFile(project, "mypkg.sv",
                """
                package mypkg;
                  localparam int W = 4;
                endpackage
                """);
            await CreateParsedFile(project, "packet.sv",
                """
                class Packet;
                  int v;
                endclass
                """);

            pluginVerilog.Data.VerilogFile top = await CreateParsedFile(project, "top.sv",
                """
                module top;
                  import mypkg::*;
                  Packet p;
                endmodule
                """);

            SystemVerilogCore.Data.SimulationSetup? setup = SystemVerilogCore.Data.SimulationSetup.Create(top);
            Assert.NotNull(setup);

            Assert.Contains(setup!.Files, f => f.FileRelativePath.EndsWith("mypkg.sv", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(setup.Files, f => f.FileRelativePath.EndsWith("packet.sv", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(setup.ImportFiles, f => f.FileRelativePath.EndsWith("mypkg.sv", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(setup.ClassFiles, f => f.FileRelativePath.EndsWith("packet.sv", StringComparison.OrdinalIgnoreCase));
            // the definition files must reach the compile list of the backend
            Assert.Contains(setup.GetAllFiles(), f => f.FileRelativePath.EndsWith("mypkg.sv", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(setup.GetAllFiles(), f => f.FileRelativePath.EndsWith("packet.sv", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// A file that declares several building blocks must be able to start
        /// the traversal from the requested one: Create(file, name) selects the
        /// block by name instead of taking the first non-class block.
        /// </summary>
        [Fact]
        public async Task CreateByName_SelectsTheRequestedBuildingBlock()
        {
            EnsurePluginRegistered();

            CodeEditor2.Data.Project project = CreateProject("simsetup_byname", _root);

            await CreateParsedFile(project, "leaf.sv",
                """
                module leaf;
                endmodule
                """);

            pluginVerilog.Data.VerilogFile top = await CreateParsedFile(project, "top.sv",
                """
                module first;
                endmodule

                module second;
                  leaf u_leaf();
                endmodule
                """);

            // "first" has no dependencies, "second" instances leaf
            SystemVerilogCore.Data.SimulationSetup? first =
                SystemVerilogCore.Data.SimulationSetup.Create(top, "first");
            Assert.NotNull(first);
            Assert.Equal("first", first!.TopName);
            Assert.DoesNotContain(first.Files, f => f.FileRelativePath.EndsWith("leaf.sv", StringComparison.OrdinalIgnoreCase));

            SystemVerilogCore.Data.SimulationSetup? second =
                SystemVerilogCore.Data.SimulationSetup.Create(top, "second");
            Assert.NotNull(second);
            Assert.Equal("second", second!.TopName);
            Assert.Contains(second.Files, f => f.FileRelativePath.EndsWith("leaf.sv", StringComparison.OrdinalIgnoreCase));

            // an unknown building block is refused instead of silently walking
            // the first block
            Assert.Null(SystemVerilogCore.Data.SimulationSetup.Create(top, "does_not_exist"));
        }
    }
}
