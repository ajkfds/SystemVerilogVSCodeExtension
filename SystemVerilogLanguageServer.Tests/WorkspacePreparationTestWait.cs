using System;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests
{
    /// <summary>
    /// Helpers for tests that drive a handler whose workspace preparation runs in
    /// the background.
    ///
    /// <para>
    /// <b>Why this exists.</b> <c>initialize</c> answers before the scan and the
    /// index pass finish (that is the whole point of the change: a large checkout
    /// must not block the handshake). A test that asks for the tree immediately
    /// after <c>initialize</c> would therefore be asserting on a workspace that has
    /// not been read yet - the same race the real client never sees, because it
    /// redraws when the server pushes <c>rtl/hierarchyInvalidated</c>.
    /// </para>
    ///
    /// <para>
    /// <b>Waiting is the test's job, not the server's.</b> The wait uses the same
    /// internal entry point a host's analysis uses
    /// (<c>LspHandler.WaitForWorkspaceReady</c>), so a test that passes here is
    /// exercising the contract the product relies on.
    /// </para>
    /// </summary>
    internal static class WorkspacePreparationTestWait
    {
        /// <summary>
        /// Waits for the handler's workspace preparation to settle, and fails the
        /// test if it does not.
        /// </summary>
        /// <remarks>
        /// A generous bound: the tests use tiny temporary workspaces, so anything
        /// approaching this is a hang (a deadlock in the preparation), and failing
        /// with that message is far more useful than a later assertion about an
        /// empty tree.
        /// </remarks>
        internal static void WaitForPrepared(LspHandler handler)
        {
            Assert.True(
                handler.WaitForWorkspaceReady(TimeSpan.FromSeconds(30), default),
                "the workspace preparation did not settle (state: " + handler.PreparationState + ")");
        }
    }
}
