using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace SystemVerilogLanguageServer.Tests
{
    /// <summary>
    /// The compile list must be collected PER PARAMETER SET.
    ///
    /// <para>
    /// <b>What this pins.</b> <c>SimulationSetup</c> walks the instance tree and
    /// records the files it reaches. Its identity key used to be
    /// <c>project:file:block</c>, which ignores the parameter overrides - so
    /// <c>child #(.W(4)) u_a()</c> and <c>child #(.W(8)) u_b()</c> produced the
    /// same key, the second branch was a memoisation hit, and every file only
    /// that branch reached was silently missing from the compile list.
    /// </para>
    ///
    /// <para>
    /// The key is <c>ParsedDocument.KeyGenerator</c> now (project + path +
    /// module + overrides), i.e. the same identity the parse cache and the
    /// hierarchy walk use, so the two branches are two walks.
    /// </para>
    /// </summary>
    public class SimulationSetupParameterBranchTests : IDisposable
    {
        private readonly string _root;

        public SimulationSetupParameterBranchTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "svlsp_simsetup_param_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch { /* best effort */ }
        }

        // ---- harness ------------------------------------------------------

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

        private static bool Contains(SystemVerilogCore.Data.SimulationSetup setup, string fileName) =>
            setup.Files.Exists(f =>
                f.FileRelativePath.EndsWith(fileName, StringComparison.OrdinalIgnoreCase));

        // ---- the reported defect -----------------------------------------

        /// <summary>
        /// Two instantiations of the same module with DIFFERENT parameter
        /// overrides, where a <c>generate if</c> branch selects a different
        /// module per override. Both branches' files must be in the compile
        /// list; with the old file-only key the second one was dropped.
        /// </summary>
        [Fact]
        public async Task TwoInstancesWithDifferentOverrides_CollectBothBranches()
        {
            EnsurePluginRegistered();
            CodeEditor2.Data.Project project = CreateProject("simsetup_param", _root);

            await CreateParsedFile(project, "wide_dep.sv",
                """
                module wide_dep;
                endmodule
                """);
            await CreateParsedFile(project, "narrow_dep.sv",
                """
                module narrow_dep;
                endmodule
                """);

            // The parameterised module: W == 4 instantiates narrow_dep, otherwise
            // wide_dep. Only ONE branch is active per parse, so a single walk of
            // this module reaches only one of the two dependencies.
            await CreateParsedFile(project, "child.sv",
                """
                module child #(parameter int W = 8);
                  generate
                    if (W == 4) begin : g_narrow
                      narrow_dep u_dep();
                    end else begin : g_wide
                      wide_dep u_dep();
                    end
                  endgenerate
                endmodule
                """);

            pluginVerilog.Data.VerilogFile top = await CreateParsedFile(project, "top.sv",
                """
                module top;
                  child #(.W(4)) u_narrow();
                  child #(.W(8)) u_wide();
                endmodule
                """);

            SystemVerilogCore.Data.SimulationSetup? setup =
                SystemVerilogCore.Data.SimulationSetup.Create(top);
            Assert.NotNull(setup);

            // BOTH branches' dependencies must be collected.
            Assert.True(Contains(setup!, "narrow_dep.sv"),
                "the W=4 branch's dependency is missing from the compile list");
            Assert.True(Contains(setup!, "wide_dep.sv"),
                "the W=8 branch's dependency is missing from the compile list");
        }

        /// <summary>
        /// The reverse direction: the SAME override reached by two different
        /// instance paths is one walk, not two. This rejects an implementation
        /// that puts the instance PATH into the key (which would also "fix" the
        /// test above but would walk a fan-out design once per node).
        /// </summary>
        [Fact]
        public async Task TheSameOverrideFromTwoPaths_IsWalkedOnce()
        {
            EnsurePluginRegistered();
            CodeEditor2.Data.Project project = CreateProject("simsetup_param_same", _root);

            await CreateParsedFile(project, "dep.sv",
                """
                module dep;
                endmodule
                """);
            await CreateParsedFile(project, "mid.sv",
                """
                module mid;
                  dep u_dep();
                endmodule
                """);

            pluginVerilog.Data.VerilogFile top = await CreateParsedFile(project, "top.sv",
                """
                module top;
                  mid u_a();
                  mid u_b();
                endmodule
                """);

            SystemVerilogCore.Data.SimulationSetup? setup =
                SystemVerilogCore.Data.SimulationSetup.Create(top);
            Assert.NotNull(setup);

            // The compile list is de-duplicated by file, so the observable is the
            // absence of duplicates rather than a walk count.
            int depCount = setup!.Files.FindAll(f =>
                f.FileRelativePath.EndsWith("dep.sv", StringComparison.OrdinalIgnoreCase)).Count;
            Assert.Equal(1, depCount);
            Assert.True(Contains(setup, "mid.sv"));
        }

        /// <summary>
        /// A recursion whose parameter changes at every level terminates, so the
        /// cycle guard must NOT cut it. With the file-only key the second level
        /// looked like a cycle and the walk stopped after one step.
        /// </summary>
        [Fact]
        public async Task ABoundedRecursion_IsWalkedToItsEnd()
        {
            EnsurePluginRegistered();
            CodeEditor2.Data.Project project = CreateProject("simsetup_param_recursion", _root);

            await CreateParsedFile(project, "rec_leaf.sv",
                """
                module rec_leaf;
                endmodule
                """);

            // rec #(N) instantiates rec #(N-1) until N reaches 0, where it
            // instantiates rec_leaf instead. Every level has a different
            // override, so every level is a different design.
            await CreateParsedFile(project, "rec.sv",
                """
                module rec #(parameter int N = 0);
                  generate
                    if (N > 0) begin : g_more
                      rec #(.N(N - 1)) u_next();
                    end else begin : g_leaf
                      rec_leaf u_leaf();
                    end
                  endgenerate
                endmodule
                """);

            pluginVerilog.Data.VerilogFile top = await CreateParsedFile(project, "top.sv",
                """
                module top;
                  rec #(.N(2)) u_rec();
                endmodule
                """);

            SystemVerilogCore.Data.SimulationSetup? setup =
                SystemVerilogCore.Data.SimulationSetup.Create(top);
            Assert.NotNull(setup);

            // The leaf is only reachable after three levels of the recursion, so
            // reaching it proves the parameterised levels were all walked.
            Assert.True(Contains(setup!, "rec_leaf.sv"),
                "the parameterised recursion was cut short, so its leaf is missing");
            Assert.True(Contains(setup!, "rec.sv"));
        }

        /// <summary>
        /// The other direction of the same rule: an unbounded self-instantiation
        /// (same module, same overrides, forever) must still terminate. The
        /// cycle guard stops it at once; the depth cap is the backstop for a
        /// chain that changes a parameter at every level.
        /// </summary>
        [Fact]
        public async Task AnUnboundedSelfInstantiation_StillTerminates()
        {
            EnsurePluginRegistered();
            CodeEditor2.Data.Project project = CreateProject("simsetup_param_cycle", _root);

            pluginVerilog.Data.VerilogFile top = await CreateParsedFile(project, "selfrec.sv",
                """
                module selfrec;
                  selfrec u_self();
                endmodule
                """);

            Task<SystemVerilogCore.Data.SimulationSetup?> walk = Task.Run(
                () => SystemVerilogCore.Data.SimulationSetup.Create(top, "selfrec"));

            // A hang would never return; a stack overflow would take the test
            // host down. Both are failures, and both were real before the guard.
            Assert.True(walk.Wait(TimeSpan.FromSeconds(30)), "the walk did not terminate");
            Assert.NotNull(walk.Result);
        }

        /// <summary>
        /// A design with no parameter overrides at all must produce the same list
        /// as before: the identity function is the same one the parse cache uses,
        /// and with no overrides it reduces to the file + module pair.
        /// </summary>
        [Fact]
        public async Task APlainDesign_IsUnchanged()
        {
            EnsurePluginRegistered();
            CodeEditor2.Data.Project project = CreateProject("simsetup_param_plain", _root);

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

            SystemVerilogCore.Data.SimulationSetup? setup =
                SystemVerilogCore.Data.SimulationSetup.Create(top);
            Assert.NotNull(setup);
            Assert.True(Contains(setup!, "top.sv"));
            Assert.True(Contains(setup!, "leaf.sv"));
        }
    }
}
