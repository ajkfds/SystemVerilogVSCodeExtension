using System;
using System.IO;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The <c>--selftest</c> entry point must run the configuration a real session
/// runs.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this matters.</b> The self test exists to prove the exact bytes that
/// ship can answer LSP requests. A wrapper's project settings (annotation
/// separators, system task names) change how files parse, so a self test that
/// skipped them could pass while the shipped server fails on the very same
/// input - the packaging scripts would report success for a broken build.
/// </para>
/// <para>
/// <b>Pinned on the source.</b> <c>RunAsync</c> writes to <see cref="Console.Out"/>
/// and builds a whole core, so calling it from a unit test would fight the test
/// host's console and duplicate what the packaging script already does. The
/// invariant is "the hook is installed before the handler can parse", which is a
/// one-line structural fact.
/// </para>
/// </remarks>
public class SelfTestConfigurationTests
{
    private static string? FindSelfTestSource()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory != null)
        {
            string candidate = Path.Combine(
                directory.FullName, "SystemVerilogLanguageServer", "Server", "LspServerSelfTest.cs");
            if (File.Exists(candidate)) return candidate;
            directory = directory.Parent;
        }
        return null;
    }

    private static string ReadSourceOrSkip(out bool skip)
    {
        string? path = FindSelfTestSource();
        if (path == null)
        {
            skip = true;
            return string.Empty;
        }
        skip = false;
        return File.ReadAllText(path);
    }

    /// <summary>
    /// The project-settings hook is installed on the core, before the handler is
    /// constructed.
    /// </summary>
    /// <remarks>
    /// <b>The order is the point.</b> The hook is consulted when a project's
    /// settings are created, which happens on the first parse; installing it after
    /// the handler exists would leave the first project configured without it.
    /// </remarks>
    [Fact]
    public void TheSelfTest_InstallsTheHostsProjectSettingsHook()
    {
        string source = ReadSourceOrSkip(out bool skip);
        if (skip) return;

        int hook = source.IndexOf(
            "core.ConfigureProjectSettings = options.ConfigureProjectSettings",
            StringComparison.Ordinal);
        Assert.True(hook >= 0,
            "the self test must install the same project-settings hook a session does");

        int handler = source.IndexOf("LspHandler handler = new(core)", StringComparison.Ordinal);
        Assert.True(handler >= 0, "the self test must construct a handler");
        Assert.True(hook < handler,
            "the hook has to be installed BEFORE the handler can parse anything");
    }

    /// <summary>
    /// The session loop installs the same hook, so the two paths cannot drift.
    /// </summary>
    [Fact]
    public void TheSessionLoop_InstallsTheSameHook()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        string? path = null;
        while (directory != null)
        {
            string candidate = Path.Combine(
                directory.FullName, "SystemVerilogLanguageServer", "Server", "LspServerHost.cs");
            if (File.Exists(candidate)) { path = candidate; break; }
            directory = directory.Parent;
        }
        if (path == null) return;

        string source = File.ReadAllText(path);
        Assert.Contains(
            "core.ConfigureProjectSettings = options.ConfigureProjectSettings",
            source,
            StringComparison.Ordinal);
    }
}
