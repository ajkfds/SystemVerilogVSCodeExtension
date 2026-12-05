using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The "run the extension and debug the C# server at the same time" setup.
///
/// <para>
/// It is spread over four files that nothing links together: the two launch
/// configurations, the compound that joins them, the build task, and the
/// extension's connect budget. Every one of them can drift on its own, and each
/// failure mode is silent:
/// </para>
///
/// <list type="bullet">
/// <item>a launch config that points at the bare server runs code the extension
/// never uses, so a breakpoint in the wrapper is never hit;</item>
/// <item>a compound whose <c>stopAll</c> is true kills the extension host when
/// the C# session fails, which shows up as "the extension will not start" with
/// exit code 134 and no logs at all;</item>
/// <item>a build task that builds the wrong project leaves the debugger running
/// a stale assembly, so breakpoints do not match the source;</item>
/// <item>a connect budget shorter than a cold debug start makes the extension
/// silently fall back to spawning the bundled server - the session works, but
/// C# breakpoints never bind.</item>
/// </list>
///
/// <para>
/// These tests read the committed JSON/JS and check those properties, so a
/// future edit that breaks the pairing fails here instead of in a debug session.
/// </para>
/// </summary>
public sealed class DebugLaunchConfigTests
{
    /// <summary>
    /// The solution file that marks this repository's root.
    /// </summary>
    /// <remarks>
    /// The extension was split out of the desktop editor, where the solution was
    /// called <c>RtlEditor2.sln</c>. Looking for that name here finds nothing, so
    /// every test in this class failed with "RtlEditor2.sln not found" instead of
    /// reporting the property it was meant to check.
    /// </remarks>
    private const string SolutionFileName = "SystemVerilogVSCodeExtension.sln";

    /// <summary>The workspace file at the repository root.</summary>
    private const string WorkspaceFileName = "SystemVerilogVSCodeExtension.code-workspace";

    /// <summary>The repository root, found by walking up from the test assembly.</summary>
    private static string RepoRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(directory))
        {
            if (File.Exists(Path.Combine(directory, SolutionFileName))) return directory;
            directory = Path.GetDirectoryName(directory);
        }
        throw new InvalidOperationException(
            SolutionFileName + " not found above " + AppContext.BaseDirectory);
    }

    private static string ExtensionDir() => Path.Combine(RepoRoot(), "RtlEditorVscodeExtension");

    /// <summary>
    /// The ONE debug launch file: the repository root's.
    /// </summary>
    /// <remarks>
    /// The configurations used to be duplicated in three places (root,
    /// extension folder, .code-workspace). Keeping copies is how the port and the
    /// binary path drift apart, so there is exactly one debug file now and the
    /// other two are checked for the absence of a copy.
    /// </remarks>
    private static string DebugLaunchPath() => Path.Combine(RepoRoot(), ".vscode", "launch.json");

    /// <summary>The release-check launch file that ships with the extension.</summary>
    private static string ReleaseLaunchPath()
        => Path.Combine(ExtensionDir(), ".vscode", "launch.json");

    /// <summary>Every launch file in the repository (for the "no copies" checks).</summary>
    public static IEnumerable<object[]> AllLaunchFiles()
    {
        yield return new object[] { Path.Combine(RepoRoot(), ".vscode", "launch.json") };
        yield return new object[] { Path.Combine(ExtensionDir(), ".vscode", "launch.json") };
        yield return new object[] { Path.Combine(RepoRoot(), WorkspaceFileName) };
    }

    /// <summary>
    /// Parses a launch file.
    /// </summary>
    /// <remarks>
    /// The caller owns the returned document: a JsonElement is only valid while
    /// its JsonDocument is alive, so disposing it here (the obvious-looking
    /// version) made every access throw ObjectDisposedException.
    /// </remarks>
    private static JsonDocument OpenLaunch(string path, out JsonElement launch)
    {
        // The files carry comments, so strip them before parsing.
        string text = StripLineComments(File.ReadAllText(path));
        JsonDocument document = JsonDocument.Parse(text);
        launch = document.RootElement;
        return document;
    }

    private static string StripLineComments(string text)
    {
        System.Text.StringBuilder sb = new();
        bool inString = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (inString)
            {
                sb.Append(c);
                if (c == '\\' && i + 1 < text.Length) { sb.Append(text[++i]); continue; }
                if (c == '"') inString = false;
                continue;
            }
            if (c == '"') { inString = true; sb.Append(c); continue; }
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                while (i < text.Length && text[i] != '\n') i++;
                if (i < text.Length) sb.Append('\n');
                continue;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Finds a configuration by name prefix.
    /// </summary>
    /// <remarks>
    /// The connect half is named "... [compound only]" in some files and without
    /// the suffix in others (VS Code truncates nothing, so the suffix is just a
    /// hint in the dropdown). Matching on the prefix keeps the tests about the
    /// pairing rather than about that cosmetic suffix.
    /// </remarks>
    private static JsonElement FindConfiguration(JsonElement launch, string name)
    {
        foreach (JsonElement configuration in launch.GetProperty("configurations").EnumerateArray())
        {
            if (!configuration.TryGetProperty("name", out JsonElement n)) continue;
            string actual = n.GetString() ?? string.Empty;
            if (actual == name || actual.StartsWith(name, StringComparison.Ordinal))
            {
                return configuration;
            }
        }
        throw new InvalidOperationException("launch configuration not found: " + name);
    }

    private const string ServerConfig = "Launch: SystemVerilog Language Server (C#)";
    private const string ConnectConfig = "Run Extension (connect to C# server";

    /// <summary>
    /// The C# session must launch the <b>wrapper</b>, because that is the binary
    /// the extension spawns. Launching the bare server debugs a different code
    /// path than the one under test.
    /// </summary>
    [Fact]
    public void ServerConfig_LaunchesTheWrapper()
    {
        using JsonDocument document = OpenLaunch(DebugLaunchPath(), out JsonElement launch);
        JsonElement config = FindConfiguration(launch, ServerConfig);

        string program = config.GetProperty("program").GetString() ?? string.Empty;
        Assert.Contains("SystemVerilogLanguageServerWrapper", program);
        Assert.EndsWith(".dll", program);
    }

    /// <summary>
    /// The C# session must listen on a port, and the extension must be told the
    /// same port. A mismatch means the extension never finds the server and
    /// quietly spawns its own copy.
    /// </summary>
    [Fact]
    public void TheServerPortMatchesWhatTheExtensionConnectsTo()
    {
        using JsonDocument document = OpenLaunch(DebugLaunchPath(), out JsonElement launch);
        JsonElement server = FindConfiguration(launch, ServerConfig);
        JsonElement connect = FindConfiguration(launch, ConnectConfig);

        List<string> args = server.GetProperty("args").EnumerateArray()
            .Select(a => a.GetString() ?? string.Empty).ToList();
        int portIndex = args.IndexOf("--port");
        Assert.True(portIndex >= 0, "the server config must pass --port");
        string port = args[portIndex + 1];

        string extensionPort = connect.GetProperty("env").GetProperty("SVLSP_SERVER_PORT").GetString()
            ?? string.Empty;
        Assert.Equal(port, extensionPort);
    }

    /// <summary>
    /// <c>stopAll</c> must stay false. With true, a failure of the C# session
    /// (a port already in use, a detached debugger) also kills the extension
    /// host, which then exits with code 134 <b>before any extension code runs</b>
    /// - no exthost folder, nothing in the logs, and it looks like the extension
    /// is broken.
    /// </summary>
    [Fact]
    public void TheCompoundDoesNotStopTheExtensionHostWhenTheServerFails()
    {
        using JsonDocument document = OpenLaunch(DebugLaunchPath(), out JsonElement launch);

        JsonElement compound = launch.GetProperty("compounds").EnumerateArray()
            .First(c => c.GetProperty("name").GetString() == "Extension + Language Server");

        bool stopAll = compound.TryGetProperty("stopAll", out JsonElement value) && value.GetBoolean();
        Assert.False(stopAll, "stopAll must be false or a failing C# session kills the extension host");

        // and it must actually pair the two halves
        List<string> members = compound.GetProperty("configurations").EnumerateArray()
            .Select(c => c.GetString() ?? string.Empty).ToList();
        Assert.Contains(ServerConfig, members);
        Assert.Contains(members, m => m.StartsWith(ConnectConfig, StringComparison.Ordinal));
    }

    /// <summary>
    /// The connect-only configuration must say, in its name, which port it
    /// connects to. It does not start a server, and picking it by mistake (with
    /// nothing listening) silently falls back to the bundled server, so the
    /// dropdown entry has to be self-explanatory.
    /// </summary>
    [Fact]
    public void TheConnectHalfNamesThePortItConnectsTo()
    {
        using JsonDocument document = OpenLaunch(DebugLaunchPath(), out JsonElement launch);

        JsonElement connect = FindConfiguration(launch, ConnectConfig);
        string name = connect.GetProperty("name").GetString() ?? string.Empty;
        string port = connect.GetProperty("env").GetProperty("SVLSP_SERVER_PORT").GetString()
            ?? string.Empty;

        Assert.Contains(port, name);
    }

    // ------------------------------------------------------------------
    // one source of truth for the debug configurations
    // ------------------------------------------------------------------

    /// <summary>
    /// The debug configurations must exist in exactly ONE file.
    /// </summary>
    /// <remarks>
    /// <para>
    /// They used to be duplicated in three places: the repository root's
    /// <c>.vscode/launch.json</c>, the extension's own
    /// <c>.vscode/launch.json</c>, and the <c>launch</c> block of the
    /// <c>.code-workspace</c>. That is how the port, the binary path
    /// and the naming drifted apart: each copy was edited on its own, and a
    /// session that used the stale copy failed in a way that pointed at the
    /// wrong file.
    /// </para>
    /// <para>
    /// The split is now by purpose:
    /// </para>
    /// <list type="bullet">
    /// <item><b>root <c>.vscode/launch.json</c></b> - the debug scenarios (three
    /// of them, see the file header);</item>
    /// <item><b>extension <c>.vscode/launch.json</c></b> - the release check:
    /// launch the extension with no debug transport, the way an installed .vsix
    /// runs;</item>
    /// <item><b>the <c>.code-workspace</c></b> - no <c>launch</c> block at
    /// all; VS Code reads the root file when the workspace is open.</item>
    /// </list>
    /// </remarks>
    [Theory]
    [MemberData(nameof(AllLaunchFiles))]
    public void DebugConfigurations_LiveInOneFileOnly(string path)
    {
        if (path.EndsWith(".code-workspace", StringComparison.Ordinal))
        {
            // A launch block here would be a third copy.
            string text = StripLineComments(File.ReadAllText(path));
            using JsonDocument workspace = JsonDocument.Parse(text);
            Assert.False(workspace.RootElement.TryGetProperty("launch", out _),
                path + " must not carry a launch block: it would duplicate " + DebugLaunchPath());
            return;
        }

        using JsonDocument document = JsonDocument.Parse(StripLineComments(File.ReadAllText(path)));
        JsonElement root = document.RootElement;
        bool isRootFile = path == DebugLaunchPath();

        bool hasCompounds = root.TryGetProperty("compounds", out JsonElement compounds)
            && compounds.GetArrayLength() > 0;

        List<string> names = root.GetProperty("configurations").EnumerateArray()
            .Select(c => c.TryGetProperty("name", out JsonElement n) ? n.GetString() ?? "" : "")
            .ToList();

        if (isRootFile)
        {
            // The debug file owns the scenarios and the compound.
            Assert.True(hasCompounds, "the root launch.json must define the compound");
            Assert.Contains(ServerConfig, names);
            Assert.Contains(names, n => n.StartsWith(ConnectConfig, StringComparison.Ordinal));
            Assert.Contains("Run Extension", names);
        }
        else
        {
            // The extension file is the release check: one plain entry, no
            // compound, no debug transport. Anything more here is a copy.
            Assert.False(hasCompounds,
                path + " must not define a compound: that belongs to " + DebugLaunchPath());
            Assert.Equal(new[] { "Run Extension" }, names);

            JsonElement only = root.GetProperty("configurations")[0];
            Assert.False(only.TryGetProperty("env", out _),
                "the release check must not set a debug transport (it must behave like an installed .vsix)");
        }
    }

    /// <summary>
    /// The release check must spawn the bundled server, i.e. it must NOT set
    /// <c>SVLSP_SERVER_PORT</c>. With that variable the extension expects a
    /// server someone else started, which is not how a user runs it.
    /// </summary>
    [Fact]
    public void ReleaseCheck_HasNoDebugTransport()
    {
        using JsonDocument document = OpenLaunch(ReleaseLaunchPath(), out JsonElement launch);
        JsonElement only = launch.GetProperty("configurations")[0];

        Assert.Equal("Run Extension", only.GetProperty("name").GetString());
        Assert.False(only.TryGetProperty("env", out _));
    }

    /// <summary>
    /// The build task must build the wrapper (which builds the server it
    /// references). Building only the server leaves the debugger running a stale
    /// wrapper, so breakpoints do not match the source.
    /// </summary>
    [Theory]
    [InlineData("tasks.json")]
    [InlineData("ext-tasks.json")]
    public void BuildServerTask_BuildsTheWrapper(string which)
    {
        string path = which == "tasks.json"
            ? Path.Combine(RepoRoot(), ".vscode", "tasks.json")
            : Path.Combine(ExtensionDir(), ".vscode", "tasks.json");

        string text = StripLineComments(File.ReadAllText(path));
        using JsonDocument document = JsonDocument.Parse(text);

        JsonElement task = document.RootElement.GetProperty("tasks").EnumerateArray()
            .First(t => t.GetProperty("label").GetString() == "build-server");

        List<string> args = task.GetProperty("args").EnumerateArray()
            .Select(a => a.GetString() ?? string.Empty).ToList();
        string project = string.Join(" ", args);

        Assert.Contains("SystemVerilogLanguageServerWrapper", project);
        Assert.DoesNotContain("SystemVerilogLanguageServer/SystemVerilogLanguageServer.csproj", project);
    }

    // ------------------------------------------------------------------
    // Visual Studio as the C# host
    // ------------------------------------------------------------------

    private static string WrapperDir() => Path.Combine(RepoRoot(), "SystemVerilogLanguageServerWrapper");

    /// <summary>
    /// Visual Studio needs a launch profile that starts the wrapper with the
    /// debug port, otherwise F5 there runs the stdio transport and the VS Code
    /// extension can never connect to it.
    /// </summary>
    [Fact]
    public void VisualStudio_HasAProfileThatOpensTheDebugPort()
    {
        string path = Path.Combine(WrapperDir(), "Properties", "launchSettings.json");
        Assert.True(File.Exists(path),
            "missing " + path + ": Visual Studio cannot start the wrapper on the debug port without it");

        using JsonDocument document = JsonDocument.Parse(StripLineComments(File.ReadAllText(path)));
        JsonElement profiles = document.RootElement.GetProperty("profiles");

        JsonElement? debugProfile = null;
        foreach (JsonProperty profile in profiles.EnumerateObject())
        {
            if (!profile.Value.TryGetProperty("commandLineArgs", out JsonElement args)) continue;
            if ((args.GetString() ?? string.Empty).Contains("--port", StringComparison.Ordinal))
            {
                debugProfile = profile.Value;
                break;
            }
        }

        Assert.True(debugProfile.HasValue,
            "no launch profile passes --port, so F5 in Visual Studio would use stdio and the " +
            "VS Code extension could not connect to it");

        // and the port it uses must be the one the extension connects to
        int expected = ExtensionDebugPort();
        string commandLine = debugProfile!.Value.GetProperty("commandLineArgs").GetString() ?? string.Empty;
        Assert.Contains(expected.ToString(), commandLine);
    }

    /// <summary>
    /// A launch profile without <c>commandLineArgs</c> must still exist: it is
    /// the only way to hit a breakpoint in code that runs before the first LSP
    /// request (argument parsing, settings loading).
    /// </summary>
    [Fact]
    public void VisualStudio_HasAStdioProfileToo()
    {
        string path = Path.Combine(WrapperDir(), "Properties", "launchSettings.json");
        using JsonDocument document = JsonDocument.Parse(StripLineComments(File.ReadAllText(path)));
        JsonElement profiles = document.RootElement.GetProperty("profiles");

        bool found = false;
        foreach (JsonProperty profile in profiles.EnumerateObject())
        {
            bool hasArgs = profile.Value.TryGetProperty("commandLineArgs", out JsonElement args)
                && !string.IsNullOrWhiteSpace(args.GetString());
            if (!hasArgs) { found = true; break; }
        }
        Assert.True(found, "no stdio profile: code that runs before the first request would be " +
            "reachable only by attaching");
    }

    /// <summary>
    /// The Visual Studio workflow needs its own entry in the VS Code dropdown:
    /// with the C# side started from Visual Studio the compound must NOT be
    /// used, because it would launch a second server and the two would compete
    /// for the port.
    /// </summary>
    [Fact]
    public void VisualStudio_HasAMatchingVsCodeConfiguration()
    {
        // The connect-only entry is what a Visual Studio user picks, so it must
        // exist in the ONE debug file and use the same port the Visual Studio
        // launch profile opens. A separate entry named for Visual Studio is not
        // needed: connecting is connecting, whichever process started the
        // server, and two identical entries only made the dropdown longer.
        using JsonDocument document = OpenLaunch(DebugLaunchPath(), out JsonElement launch);
        JsonElement connect = FindConfiguration(launch, ConnectConfig);

        Assert.Equal("extensionHost", connect.GetProperty("type").GetString());
        string port = connect.GetProperty("env").GetProperty("SVLSP_SERVER_PORT").GetString()
            ?? string.Empty;
        Assert.Equal(ExtensionDebugPort().ToString(), port);
    }

    /// <summary>
    /// The port the extension connects to (<c>SVLSP_SERVER_PORT</c> in the debug
    /// launch file).
    /// </summary>
    private static int ExtensionDebugPort()
    {
        using JsonDocument document = OpenLaunch(DebugLaunchPath(), out JsonElement launch);
        JsonElement connect = FindConfiguration(launch, ConnectConfig);
        string port = connect.GetProperty("env").GetProperty("SVLSP_SERVER_PORT").GetString() ?? string.Empty;
        return int.Parse(port);
    }

    /// <summary>
    /// The extension's connect budget must be long enough for a cold start under
    /// the debugger. Too short and it falls back to spawning the bundled server,
    /// which works but binds no C# breakpoint - the exact symptom this setup
    /// exists to prevent.
    /// </summary>
    [Fact]
    public void ConnectBudget_CoversAColdDebugStart()
    {
        string extensionJs = File.ReadAllText(Path.Combine(ExtensionDir(), "extension.js"));

        // The budget is "20000" by default, or SVLSP_SERVER_CONNECT_TIMEOUT_MS.
        int defaultBudget = ReadDefaultConnectBudget(extensionJs);
        Assert.True(defaultBudget >= 10000,
            "the debug connect budget is " + defaultBudget + " ms; a cold start under the " +
            "C# debugger takes longer than that, so the extension would fall back to " +
            "spawning the bundled server and no C# breakpoint would bind");

        // The override must be honoured, so a slow machine can raise it.
        Assert.Contains("SVLSP_SERVER_CONNECT_TIMEOUT_MS", extensionJs);
    }

    /// <summary>
    /// Reads the numeric default out of <c>connectToDebugServer</c> without
    /// executing the JS: the line is <c>configured &gt; 0 ? configured : 20000</c>.
    /// </summary>
    private static int ReadDefaultConnectBudget(string source)
    {
        int marker = source.IndexOf("SVLSP_SERVER_CONNECT_TIMEOUT_MS", StringComparison.Ordinal);
        Assert.True(marker >= 0, "connectToDebugServer must read SVLSP_SERVER_CONNECT_TIMEOUT_MS");
        int end = source.IndexOf("const deadline", marker, StringComparison.Ordinal);
        Assert.True(end > marker, "could not find the deadline assignment");

        string region = source.Substring(marker, end - marker);
        // the fallback literal is the last number in the region
        int best = -1;
        for (int i = 0; i < region.Length; i++)
        {
            if (!char.IsDigit(region[i])) continue;
            int start = i;
            while (i < region.Length && char.IsDigit(region[i])) i++;
            string digits = region.Substring(start, i - start);
            if (int.TryParse(digits, out int value) && value >= 1000) best = value;
        }
        Assert.True(best > 0, "could not read the default connect budget: " + region);
        return best;
    }
}
