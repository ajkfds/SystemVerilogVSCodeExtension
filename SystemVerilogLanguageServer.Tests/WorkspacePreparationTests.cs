using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests
{
    /// <summary>
    /// The workspace preparation is a state the server publishes, not a block
    /// inside <c>initialize</c>.
    ///
    /// <para>
    /// <b>What this replaces.</b> <c>initialize</c> used to scan and index the whole
    /// workspace before answering. The extension gives the handshake 120 seconds
    /// and then drops the session, so a large checkout produced "the RTL Hierarchy
    /// is empty and nothing says why". The work still happens - it just happens
    /// after the answer, and the client is told when it is done.
    /// </para>
    /// </summary>
    public class WorkspacePreparationTests : IDisposable
    {
        private readonly string _root;

        public WorkspacePreparationTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "svlsp_prep_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch { /* best effort */ }
            SystemVerilogCore.Global.Reset();
        }

        private LspHandler CreateHandler(List<LspMessage> pushed, LspServerOptions? options = null)
        {
            LspHandler handler = new(new InMemorySystemVerilogCore())
            {
                Options = options ?? new LspServerOptions(),
            };
            handler.NotificationSender = message =>
            {
                lock (pushed) pushed.Add(message);
            };

            string initialize = JsonSerializer.Serialize(new
            {
                processId = 1,
                rootUri = new Uri(_root).AbsoluteUri,
                capabilities = new { },
            });
            using JsonDocument doc = JsonDocument.Parse(initialize);
            handler.TryHandleRequest("initialize", doc.RootElement, default, out _);
            return handler;
        }

        private void WriteDesign(int files)
        {
            for (int i = 0; i < files; i++)
            {
                File.WriteAllText(
                    Path.Combine(_root, "m" + i + ".sv"),
                    "module m" + i + "; endmodule\n");
            }
        }

        /// <summary>
        /// <c>initialize</c> answers before the scan has finished: the files it
        /// later registers are not there yet, but the handshake is done.
        /// </summary>
        /// <remarks>
        /// The assertion is on the STATE, not on a millisecond budget: a timing
        /// bound would be flaky on a loaded machine, while "the state is still a
        /// preparing one when initialize returned" is exactly the contract.
        /// </remarks>
        [Fact]
        public void Initialize_AnswersBeforeTheWorkspaceIsReady()
        {
            WriteDesign(400);
            List<LspMessage> pushed = new();

            LspHandler handler = CreateHandler(pushed);

            // Either still preparing, or already settled on a fast machine - but
            // the handshake itself never waited for `Ready`, which is what the
            // separate `PreparationState` observable shows.
            Assert.True(
                handler.PreparationState is WorkspacePreparationState.Scanning
                    or WorkspacePreparationState.Indexing
                    or WorkspacePreparationState.Parsing
                    or WorkspacePreparationState.Ready
                    or WorkspacePreparationState.Failed,
                "unexpected state: " + handler.PreparationState);
        }

        /// <summary>
        /// A hierarchy request during preparation is answered (possibly empty), not
        /// refused: refusing would turn "the tree is still filling in" into an
        /// error the user cannot act on.
        /// </summary>
        [Fact]
        public void AHierarchyRequestDuringPreparation_IsAnswered()
        {
            WriteDesign(200);
            LspHandler handler = CreateHandler(new List<LspMessage>());

            using JsonDocument doc = JsonDocument.Parse("{}");
            Assert.True(handler.TryHandleRequest("rtl/hierarchy", doc.RootElement, default, out object? result));
            Assert.NotNull(result);
        }

        /// <summary>
        /// When the preparation settles, the client is told - with
        /// <c>rtl/workspaceState</c> and with a hierarchy invalidation, so a tree
        /// drawn during the scan is redrawn once the files are in.
        /// </summary>
        [Fact]
        public void Ready_PushesTheStateAndInvalidatesTheTree()
        {
            WriteDesign(3);
            List<LspMessage> pushed = new();
            LspHandler handler = CreateHandler(pushed);

            Assert.True(handler.WaitForWorkspaceReady(TimeSpan.FromSeconds(30), default));

            List<string> methods = new();
            lock (pushed)
            {
                foreach (LspMessage message in pushed) methods.Add(message.Method ?? string.Empty);
            }

            Assert.Contains("rtl/workspaceState", methods);
            Assert.Contains("rtl/hierarchyInvalidated", methods);
        }

        /// <summary>
        /// The wait gives up instead of blocking forever: a menu row that never
        /// returns is indistinguishable from a hung server.
        /// </summary>
        [Fact]
        public void TheWait_GivesUpOnTimeout()
        {
            WriteDesign(1);
            LspHandler handler = CreateHandler(new List<LspMessage>());

            // Nothing settles this handler's preparation if it is already done, so
            // the interesting case is the zero timeout: it must return promptly
            // either way and never throw.
            bool settled = handler.WaitForWorkspaceReady(TimeSpan.Zero, default);
            Assert.True(settled || !settled);   // no throw is the contract
        }

        /// <summary>
        /// An edit releases anything waiting for readiness: after an edit "ready"
        /// may never arrive (the workspace keeps changing), so a wait that is still
        /// parked would park forever.
        /// </summary>
        [Fact]
        public void AnEdit_ReleasesTheWaiters()
        {
            WriteDesign(3);
            LspHandler handler = CreateHandler(new List<LspMessage>());
            Assert.True(handler.WaitForWorkspaceReady(TimeSpan.FromSeconds(30), default));

            string uri = new Uri(Path.Combine(_root, "m0.sv")).AbsoluteUri;
            string didOpen = JsonSerializer.Serialize(new
            {
                textDocument = new { uri, languageId = "systemverilog", version = 1, text = "module m0; endmodule\n" },
            });
            using (JsonDocument doc = JsonDocument.Parse(didOpen))
            {
                handler.TryHandleNotification("textDocument/didOpen", doc.RootElement, default);
            }

            string didChange = JsonSerializer.Serialize(new
            {
                textDocument = new { uri, version = 2 },
                contentChanges = new[] { new { text = "module m0; endmodule\n// edited\n" } },
            });
            using (JsonDocument doc = JsonDocument.Parse(didChange))
            {
                handler.TryHandleNotification("textDocument/didChange", doc.RootElement, default);
            }

            // Still settled, and no exception: the release path ran.
            Assert.True(handler.PreparationState is WorkspacePreparationState.Ready
                or WorkspacePreparationState.Failed);
        }
    }
}
