using System;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The rescan's removal must run in the SAME critical section as the open-URI
/// test, not merely re-check it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a structural test and not a race test.</b> The bug is a TOCTOU: the
/// scan tests "is this URI open?", releases the lock, and then removes. The
/// window is a few instructions wide, so a test that starts a rescan and a
/// <c>didOpen</c> concurrently passes with the bug present - measured, an
/// interleaving test of exactly that shape did not catch it.
/// </para>
/// <para>
/// What actually closes it is that the test and the removal are ONE critical
/// section on the lock <c>didOpen</c> takes. That is a property of the code, so
/// it is pinned as one: the removal loop must be inside the helper that takes
/// the lock, and the prune must not call <c>RemoveFile</c> outside it.
/// </para>
/// </remarks>
public class PruneUnderTheOpenLockTests
{
    private static string ReadHandler()
    {
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8 && dir != null; i++)
        {
            string candidate = Path.Combine(
                dir, "SystemVerilogLanguageServer", "Server", "LspHandler.cs");
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
            dir = Path.GetDirectoryName(dir);
        }
        throw new InvalidOperationException("LspHandler.cs not found");
    }

    /// <summary>
    /// The helper that removes must take <c>_openUrisLock</c> and test
    /// membership inside it, before calling the removal callback.
    /// </summary>
    [Fact]
    public void TheRemoval_IsInsideTheOpenUriLock()
    {
        string text = ReadHandler();

        int method = text.IndexOf("private int RemoveUnlessOpen(", StringComparison.Ordinal);
        Assert.True(method >= 0, "RemoveUnlessOpen is missing");

        // Up to the next member declaration, so the window cannot bleed out.
        int end = text.IndexOf("/// <summary>", method + 10, StringComparison.Ordinal);
        Assert.True(end > method, "could not delimit RemoveUnlessOpen");
        string body = text.Substring(method, end - method);

        // The lock, the test and the removal must all be present ...
        Assert.Contains("lock (_openUrisLock)", body);
        Assert.Contains("_openUris.Contains(uri)", body);
        Assert.Contains("remove(uri)", body);

        // ... and the test must come BEFORE the removal: a removal first, then a
        // membership check, would be the bug in a different order.
        int test = body.IndexOf("_openUris.Contains(uri)", StringComparison.Ordinal);
        int removal = body.IndexOf("remove(uri)", StringComparison.Ordinal);
        Assert.True(test >= 0 && removal > test,
            "the open-URI test must run before the removal, inside the same lock");
    }

    /// <summary>
    /// The prune must go through that helper: a direct <c>RemoveFile</c> loop is
    /// exactly the code that could not see a concurrent <c>didOpen</c>.
    /// </summary>
    [Fact]
    public void ThePrune_RemovesThroughTheGuardedHelper()
    {
        string text = ReadHandler();

        int method = text.IndexOf("private void PruneDeletedWorkspaceFiles(", StringComparison.Ordinal);
        Assert.True(method >= 0, "PruneDeletedWorkspaceFiles is missing");
        int end = text.IndexOf("/// <summary>", method + 10, StringComparison.Ordinal);
        Assert.True(end > method, "could not delimit PruneDeletedWorkspaceFiles");
        string body = text.Substring(method, end - method);

        Assert.Contains("RemoveUnlessOpen(", body);
        Assert.DoesNotContain("project.RemoveFile(", body);
    }
}
