using System;
using System.IO;
using System.Text.Json;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The workspace settings file (<c>.setup.yaml</c>).
///
/// <para>
/// A workspace root may carry a <c>.setup.yaml</c> describing the project's
/// Verilog settings. The language server has no project file, so this is the
/// only way a VS Code workspace can configure the parser. The file is read once
/// the root is known (<c>initialize</c>, or a root inferred from an opened
/// file), and its values must reach the settings the parser reads.
/// </para>
/// </summary>
public class SetupFileTests : IDisposable
{
    private readonly string _root;

    public SetupFileTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_setup_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private LspHandler CreateHandler(InMemorySystemVerilogCore core)
    {
        LspHandler handler = new(core);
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

    private SystemVerilogCore.Verilog.VerilogProjectSettings SettingsOf(InMemoryProject project) =>
        (SystemVerilogCore.Verilog.VerilogProjectSettings)
        ((SystemVerilogCore.Projects.IVerilogProject)project).Settings!;

    [Fact]
    public void SetupFile_IsReadIntoTheProjectSettings()
    {
        // The file is a map of section id to body; the core's section is keyed by
        // its ID ("Verilog").
        File.WriteAllText(Path.Combine(_root, ".setup.yaml"),
            "Verilog:\n  compileOption: \"-g2012 -Wall\"\n");

        InMemorySystemVerilogCore core = new();
        CreateHandler(core);

        InMemoryProject project = core.GetOrCreateProject("default");
        Assert.Equal("-g2012 -Wall", SettingsOf(project).CompileOption);
    }

    /// <summary>
    /// Without the file the settings keep their defaults: a workspace that has
    /// never been configured must parse exactly as before.
    /// </summary>
    [Fact]
    public void WithoutSetupFile_SettingsKeepTheirDefaults()
    {
        InMemorySystemVerilogCore core = new();
        CreateHandler(core);

        InMemoryProject project = core.GetOrCreateProject("default");
        Assert.Equal("", SettingsOf(project).CompileOption);
    }

    /// <summary>
    /// A malformed file must not be fatal and must not half-apply: guessing at
    /// part of a broken file is worse than using the defaults.
    /// </summary>
    [Fact]
    public void MalformedSetupFile_LeavesTheDefaults()
    {
        File.WriteAllText(Path.Combine(_root, ".setup.yaml"),
            "Verilog:\n  compileOption: [unclosed\n");

        InMemorySystemVerilogCore core = new();
        CreateHandler(core);

        InMemoryProject project = core.GetOrCreateProject("default");
        Assert.Equal("", SettingsOf(project).CompileOption);
    }

    /// <summary>
    /// The file is YAML with camelCase keys, and the round trip is lossless, so a
    /// host can write the file it reads.
    /// </summary>
    [Fact]
    public void SetupYaml_RoundTrips()
    {
        SystemVerilogCore.Verilog.VerilogProjectSettings original = new()
        {
            CompileOption = "-g2012",
        };
        string yaml = original.ToSetupYaml();

        // The written body carries the core's section under its id.
        Assert.Contains("Verilog:", yaml);

        // Reload through the instance: its own section is this object, so each
        // settings object stays independent of the others.
        SystemVerilogCore.Verilog.VerilogProjectSettings reloaded = new();
        Assert.True(reloaded.ApplySetupYaml(yaml, out string? error));
        Assert.Null(error);
        Assert.Equal("-g2012", reloaded.CompileOption);
    }

    /// <summary>
    /// An unknown key inside a section is ignored rather than rejecting the file:
    /// a settings file written by a newer build must still configure what this
    /// build understands.
    /// </summary>
    [Fact]
    public void UnknownKeys_AreIgnored()
    {
        SystemVerilogCore.Verilog.VerilogProjectSettingsSetup? parsed =
            SystemVerilogCore.Verilog.VerilogProjectSettings.ParseCoreSetupYaml(
                "compileOption: \"-g2012\"\nfutureOption: 1\n", out string? error);

        Assert.Null(error);
        Assert.Equal("-g2012", parsed!.CompileOption);
    }

    /// <summary>
    /// A section id nobody registered is ignored: a file written by a build with
    /// more plugins must still load.
    /// </summary>
    [Fact]
    public void UnknownSection_IsIgnored()
    {
        SystemVerilogCore.Verilog.VerilogProjectSettings settings = new();
        Assert.True(settings.ApplySetupYaml(
            "Verilog:\n  compileOption: \"-g2012\"\nNotInstalledPlugin:\n  a: 1\n",
            out string? error));
        Assert.Null(error);
        Assert.Equal("-g2012", settings.CompileOption);
    }

    /// <summary>
    /// A plugin adds its settings by registering a section; the core's own
    /// section is unaffected, and the plugin's value is applied from the same
    /// file.
    /// </summary>
    [Fact]
    public void PluginSection_IsAppliedAlongsideTheCoreSection()
    {
        ProbeSection probe = new();
        SystemVerilogCore.Verilog.VerilogSetupSections.Register(probe);
        try
        {
            SystemVerilogCore.Verilog.VerilogProjectSettings settings = new();
            Assert.True(settings.ApplySetupYaml(
                "Verilog:\n  compileOption: \"-g2012\"\nProbe:\n  value: 42\n",
                out string? error));
            Assert.Null(error);
            Assert.Equal("-g2012", settings.CompileOption);
            Assert.Equal("42", probe.Value);
        }
        finally
        {
            SystemVerilogCore.Verilog.VerilogSetupSections.Unregister(probe.ID);
        }
    }

    /// <summary>
    /// A settings change on disk is picked up by
    /// <c>workspace/didChangeWatchedFiles</c>, and the open documents are
    /// re-parsed, so the new values take effect without reopening the file.
    /// </summary>
    [Fact]
    public void WatchedSetupFileChange_ReloadsTheSettings()
    {
        File.WriteAllText(Path.Combine(_root, ".setup.yaml"),
            "Verilog:\n  compileOption: \"-g2012\"\n");

        InMemorySystemVerilogCore core = new();
        LspHandler handler = CreateHandler(core);
        InMemoryProject project = core.GetOrCreateProject("default");
        Assert.Equal("-g2012", SettingsOf(project).CompileOption);

        // the file changes on disk
        File.WriteAllText(Path.Combine(_root, ".setup.yaml"),
            "Verilog:\n  compileOption: \"-g2012 -Wall\"\n");

        string changed = JsonSerializer.Serialize(new
        {
            changes = new[]
            {
                new { uri = new Uri(Path.Combine(_root, ".setup.yaml")).AbsoluteUri, type = 2 },
            },
        });
        using JsonDocument doc = JsonDocument.Parse(changed);
        handler.TryHandleNotification("workspace/didChangeWatchedFiles", doc.RootElement, default);

        Assert.Equal("-g2012 -Wall", SettingsOf(project).CompileOption);
    }

    /// <summary>
    /// A change to any other file must not re-read the settings: the rescan is
    /// cheap, but reloading settings (and re-parsing every open document) for an
    /// unrelated edit would not be.
    /// </summary>
    [Fact]
    public void WatchedSourceFileChange_DoesNotReloadTheSettings()
    {
        File.WriteAllText(Path.Combine(_root, ".setup.yaml"),
            "Verilog:\n  compileOption: \"-g2012\"\n");
        File.WriteAllText(Path.Combine(_root, "top.sv"), "module top; endmodule\n");

        InMemorySystemVerilogCore core = new();
        LspHandler handler = CreateHandler(core);
        InMemoryProject project = core.GetOrCreateProject("default");

        // the settings file changes on disk, but the notification names another file
        File.WriteAllText(Path.Combine(_root, ".setup.yaml"),
            "Verilog:\n  compileOption: \"-g2012 -Wall\"\n");

        string changed = JsonSerializer.Serialize(new
        {
            changes = new[]
            {
                new { uri = new Uri(Path.Combine(_root, "top.sv")).AbsoluteUri, type = 2 },
            },
        });
        using JsonDocument doc = JsonDocument.Parse(changed);
        handler.TryHandleNotification("workspace/didChangeWatchedFiles", doc.RootElement, default);

        Assert.Equal("-g2012", SettingsOf(project).CompileOption);
    }

    /// <summary>
    /// The editor's project property writes and reads the same file, so a
    /// workspace's configuration survives a round trip through it.
    /// </summary>
    [Fact]
    public void SaveSetupFile_WritesAFileThatLoadsBack()
    {
        SystemVerilogCore.Verilog.VerilogProjectSettings written = new()
        {
            CompileOption = "-g2012",
        };
        Assert.True(written.SaveSetupFile(_root, out string? saveError), saveError);
        Assert.True(File.Exists(Path.Combine(_root, ".setup.yaml")));

        SystemVerilogCore.Verilog.VerilogProjectSettings read = new();
        Assert.True(read.LoadSetupFile(_root, out string? loadError), loadError);
        Assert.Null(loadError);
        Assert.Equal("-g2012", read.CompileOption);
    }

    /// <summary>A plugin-style section: owns its own body and its own type.</summary>
    private sealed class ProbeSection : SystemVerilogCore.Verilog.IVerilogSetupSection
    {
        public string ID => "Probe";
        public string? Value { get; private set; }

        public string? Load(string yaml)
        {
            Value = yaml.Contains("42") ? "42" : null;
            return null;
        }

        public string? Save() => Value == null ? null : "value: " + Value;
    }
}
