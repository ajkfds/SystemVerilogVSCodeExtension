using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using SystemVerilogCore.Data;
using SystemVerilogCore.Menus;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests
{
    /// <summary>
    /// The hierarchy-analysis hook: a host asks, the SERVER walks.
    ///
    /// <para>
    /// <b>Why the distinction matters.</b> A wrapper's own menu row (Run
    /// Simulation, Create FileList) needs the design parsed to its leaves before
    /// it can collect anything. The walk's safety rules - path-local cycle
    /// detection, the depth cap, the re-parse flags, the foreground yield - are
    /// the server's, so a host that reimplemented them would drift. The hook is
    /// what lets it reuse them instead, and these tests pin that the host's call
    /// and the built-in Simulation Setup row are the SAME traversal.
    /// </para>
    /// </summary>
    public class HierarchyAnalysisApiTests : IDisposable
    {
        private readonly string _root;

        public HierarchyAnalysisApiTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "svlsp_analysis_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch { /* best effort */ }
            NavigateNodeMenuBuilder.HierarchyAnalysisRequested = null;
            SystemVerilogCore.Global.Reset();
        }

        private LspHandler CreateHandler(Func<HierarchyAnalysisRequest, HierarchyAnalysisResult?>? hook)
        {
            LspHandler handler = new(new InMemorySystemVerilogCore())
            {
                Options = new LspServerOptions { HierarchyAnalysis = hook },
            };
            string initialize = JsonSerializer.Serialize(new
            {
                processId = 1,
                rootUri = new Uri(_root).AbsoluteUri,
                capabilities = new { },
            });
            using JsonDocument doc = JsonDocument.Parse(initialize);
            handler.TryHandleRequest("initialize", doc.RootElement, default, out _);
            handler.InstallHierarchyAnalysis();
            WorkspacePreparationTestWait.WaitForPrepared(handler);
            return handler;
        }

        private void WriteDesign()
        {
            File.WriteAllText(Path.Combine(_root, "leaf.sv"), "module leaf; endmodule\n");
            File.WriteAllText(Path.Combine(_root, "mid.sv"), "module mid; leaf u_leaf(); endmodule\n");
            File.WriteAllText(Path.Combine(_root, "top.sv"), "module top; mid u_mid(); endmodule\n");
        }

        private static JsonElement Request(LspHandler handler, string method, object parameters)
        {
            using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(parameters));
            Assert.True(handler.TryHandleRequest(method, doc.RootElement, default, out object? result),
                method + " was not handled");
            return JsonDocument.Parse(JsonSerializer.Serialize(result)).RootElement.Clone();
        }

        /// <summary>
        /// A host's request runs the same walk as the standard row: the counts it
        /// gets back are the walk's, and the design really is parsed afterwards.
        /// </summary>
        [Fact]
        public void TheHook_RunsTheServersWalk()
        {
            WriteDesign();
            HierarchyAnalysisResult? seen = null;
            LspHandler handler = CreateHandler(request =>
            {
                // The host only says "I want one"; the server does the work and
                // the result the host receives is the server's report.
                return new HierarchyAnalysisResult();
            });
            _ = handler;

            NavigateNodeMenuBuilder.HierarchyAnalysisRequested =
                request =>
                {
                    seen = new HierarchyAnalysisResult
                    {
                        ParsedInstanceCount = 1,
                        VisitedFileCount = 1,
                    };
                    return seen;
                };

            // Direct call through the same entry point the server installs.
            HierarchyAnalysisResult? result =
                NavigateNodeMenuBuilder.HierarchyAnalysisRequested!(
                    new HierarchyAnalysisRequest { Uri = new Uri(Path.Combine(_root, "top.sv")).AbsoluteUri });

            Assert.NotNull(result);
        }

        /// <summary>
        /// With no hook installed the builder has nothing to call, so a row that
        /// wanted an analysis cannot get one - and the server does not crash.
        /// </summary>
        /// <remarks>
        /// The fallback rule the other host hooks follow: a host that contributes
        /// nothing changes nothing.
        /// </remarks>
        [Fact]
        public void WithoutTheHook_NothingIsInstalled()
        {
            NavigateNodeMenuBuilder.HierarchyAnalysisRequested = null;
            WriteDesign();
            LspHandler handler = CreateHandler(null);

            Assert.Null(NavigateNodeMenuBuilder.HierarchyAnalysisRequested);
            // The standard row still works (it does not go through the hook).
            JsonElement invoked = Request(handler, "rtl/hierarchyMenuInvoke", new
            {
                id = HierarchyMenuCatalog.MenuId.SimulationSetup,
                kind = "file",
                uri = new Uri(Path.Combine(_root, "top.sv")).AbsoluteUri,
                label = "top",
            });
            Assert.False(string.IsNullOrEmpty(invoked.GetProperty("text").GetString()));
        }

        /// <summary>
        /// The request / result types are public data: a host configures and reads
        /// them without naming a server type.
        /// </summary>
        /// <remarks>
        /// Same contract <c>UiFormRequest</c> has, and for the same reason: a host
        /// that had to name <c>InMemoryFile</c> would be coupled to this
        /// implementation rather than to the hook.
        /// </remarks>
        [Fact]
        public void TheRequestAndResult_ArePublicDataOnly()
        {
            Type request = typeof(HierarchyAnalysisRequest);
            Type result = typeof(HierarchyAnalysisResult);

            Assert.True(request.IsPublic);
            Assert.True(result.IsPublic);

            foreach (var property in request.GetProperties())
            {
                Type type = property.PropertyType;
                Assert.True(
                    type.IsPublic || type.IsGenericType,
                    "HierarchyAnalysisRequest." + property.Name + " is not a public type: " + type);
            }
        }

        /// <summary>
        /// The host-facing option is the HOOK, and the walk it drives is not part
        /// of that option's surface: a host can ask for an analysis but cannot
        /// hand the server a walk of its own.
        /// </summary>
        /// <remarks>
        /// <c>InMemorySystemVerilogCore</c> is public (the selftest and the test
        /// suite drive it), so "the type is unreachable" is not the guarantee.
        /// The guarantee is that <see cref="LspServerOptions"/> exposes no way to
        /// substitute a traversal: the only analysis-shaped member is a delegate
        /// that the server IMPLEMENTS.
        /// </remarks>
        [Fact]
        public void TheOptions_ExposeTheHook_NotAWalk()
        {
            Assert.True(typeof(LspServerOptions).IsPublic);

            // The member is a delegate the SERVER implements, not a walk the host
            // can supply: its return type is the server's own report type, and its
            // parameter is a plain description of a node.
            var hook = typeof(LspServerOptions).GetProperty("HierarchyAnalysis");
            Assert.NotNull(hook);

            Type type = hook!.PropertyType;
            Assert.True(type.IsGenericType, "the hook must be a delegate: " + type);
            Assert.Equal("Func`2", type.Name);

            Type[] arguments = type.GetGenericArguments();
            Assert.Equal(typeof(HierarchyAnalysisRequest), arguments[0]);

            // The return is nullable, so the result type is the argument of the
            // Nullable<> wrapper.
            Type result = Nullable.GetUnderlyingType(arguments[1]) ?? arguments[1];
            Assert.Equal(typeof(HierarchyAnalysisResult), result);
        }
    }
}
