using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The Simulation Setup row must span projects: a design in project A that
/// instantiates modules of project B (<c>// @project B</c>) has to list B's
/// files too, because a simulator compiles them.
/// </summary>
public class SimulationSetupCrossProjectTests : IDisposable
{
    private readonly string _rootA;
    private readonly string _rootB;

    public SimulationSetupCrossProjectTests()
    {
        string parent = Path.Combine(Path.GetTempPath(), "svlsp_simxproj_" + Guid.NewGuid().ToString("N"));
        _rootA = Path.Combine(parent, "projA");
        _rootB = Path.Combine(parent, "projB");
        Directory.CreateDirectory(_rootA);
        Directory.CreateDirectory(_rootB);
    }

    public void Dispose()
    {
        try { Directory.Delete(Path.GetDirectoryName(_rootA)!, true); } catch { /* best effort */ }
    }

    private LspHandler CreateHandler()
    {
        LspHandler handler = new(new InMemorySystemVerilogCore());
        string initialize = JsonSerializer.Serialize(new
        {
            processId = 1,
            rootUri = new Uri(_rootA).AbsoluteUri,
            workspaceFolders = new[]
            {
                new { uri = new Uri(_rootA).AbsoluteUri, name = "projA" },
                new { uri = new Uri(_rootB).AbsoluteUri, name = "projB" },
            },
            capabilities = new { },
        });
        using JsonDocument doc = JsonDocument.Parse(initialize);
        handler.TryHandleRequest("initialize", doc.RootElement, default, out _);
        return handler;
    }

    private static JsonElement Request(LspHandler handler, string method, object parameters)
    {
        string json = JsonSerializer.Serialize(parameters);
        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.True(handler.TryHandleRequest(method, doc.RootElement, default, out object? result),
            method + " was not handled");
        return JsonDocument.Parse(JsonSerializer.Serialize(result)).RootElement.Clone();
    }

    private string SimulationSetupText(LspHandler handler, string topPath, string label)
    {
        JsonElement invoked = Request(handler, "rtl/hierarchyMenuInvoke", new
        {
            id = SystemVerilogCore.Menus.HierarchyMenuCatalog.MenuId.SimulationSetup,
            kind = "file",
            uri = new Uri(topPath).AbsoluteUri,
            label,
        });
        return invoked.GetProperty("text").GetString() ?? string.Empty;
    }

    /// <summary>
    /// Two instantiations of TWO DIFFERENT modules of the same referenced
    /// project, declared in two different files of it. Both files (and the
    /// modules they pull in) belong to the compile list.
    /// </summary>
    [Fact]
    public void TwoCrossProjectTopsInDifferentFiles_BothAreListed()
    {
        File.WriteAllText(Path.Combine(_rootB, "b0.sv"),
            "module B0;\n  b0_leaf u_leaf();\nendmodule\n");
        File.WriteAllText(Path.Combine(_rootB, "b0_leaf.sv"),
            "module b0_leaf; endmodule\n");
        File.WriteAllText(Path.Combine(_rootB, "b1.sv"),
            "module B1;\n  b1_leaf u_leaf();\nendmodule\n");
        File.WriteAllText(Path.Combine(_rootB, "b1_leaf.sv"),
            "module b1_leaf; endmodule\n");

        const string topText =
            "module top;\n" +
            "  B0 // @project projB\n" +
            "  u_b0();\n" +
            "  B1 // @project projB\n" +
            "  u_b1();\n" +
            "endmodule\n";
        string topPath = Path.Combine(_rootA, "top.sv");
        File.WriteAllText(topPath, topText);

        LspHandler handler = CreateHandler();
        string text = SimulationSetupText(handler, topPath, "top");

        Assert.Contains("top: top", text);
        Assert.Contains("b0.sv", text);
        Assert.Contains("b0_leaf.sv", text);
        Assert.Contains("b1.sv", text);
        Assert.Contains("b1_leaf.sv", text);
    }

    /// <summary>
    /// The two instantiations are two ENTRY POINTS of the referenced project, and
    /// both have to be reported as tops - naming only the first made project B
    /// look like a one-module library.
    /// </summary>
    [Fact]
    public void TwoCrossProjectTops_BothAreReportedAsTops()
    {
        File.WriteAllText(Path.Combine(_rootB, "b0.sv"), "module B0; endmodule\n");
        File.WriteAllText(Path.Combine(_rootB, "b1.sv"), "module B1; endmodule\n");

        const string topText =
            "module top;\n" +
            "  B0 // @project projB\n" +
            "  u_b0();\n" +
            "  B1 // @project projB\n" +
            "  u_b1();\n" +
            "endmodule\n";
        string topPath = Path.Combine(_rootA, "top.sv");
        File.WriteAllText(topPath, topText);

        LspHandler handler = CreateHandler();
        string text = SimulationSetupText(handler, topPath, "top");

        // The root's own top stays bare; the referenced project's tops carry its
        // name and the instance path they were entered at.
        Assert.Contains("top: top", text);
        Assert.Contains("projB:B0 (top.u_b0)", text);
        Assert.Contains("projB:B1 (top.u_b1)", text);
    }

    /// <summary>
    /// The two tops need not be in the same file of the referenced project: each
    /// file it declares a top in is compiled, so both files are listed.
    /// </summary>
    [Fact]
    public void TwoCrossProjectTopsInDifferentFiles_BothFilesAreListed()
    {
        File.WriteAllText(Path.Combine(_rootB, "b0.sv"), "module B0; endmodule\n");
        File.WriteAllText(Path.Combine(_rootB, "b1.sv"), "module B1; endmodule\n");

        const string topText =
            "module top;\n" +
            "  B0 // @project projB\n" +
            "  u_b0();\n" +
            "  B1 // @project projB\n" +
            "  u_b1();\n" +
            "endmodule\n";
        string topPath = Path.Combine(_rootA, "top.sv");
        File.WriteAllText(topPath, topText);

        LspHandler handler = CreateHandler();
        string text = SimulationSetupText(handler, topPath, "top");

        Assert.Contains("b0.sv", text);
        Assert.Contains("b1.sv", text);
    }

    /// <summary>
    /// One module instantiated TWICE is one top reached at two paths: the entry
    /// points are per path, so neither instance is lost.
    /// </summary>
    [Fact]
    public void SameModuleInstantiatedTwice_ReportsBothPaths()
    {
        File.WriteAllText(Path.Combine(_rootB, "b0.sv"), "module B0; endmodule\n");

        const string topText =
            "module top;\n" +
            "  B0 // @project projB\n" +
            "  u_b0_a();\n" +
            "  B0 // @project projB\n" +
            "  u_b0_b();\n" +
            "endmodule\n";
        string topPath = Path.Combine(_rootA, "top.sv");
        File.WriteAllText(topPath, topText);

        LspHandler handler = CreateHandler();
        string text = SimulationSetupText(handler, topPath, "top");

        Assert.Contains("projB:B0 (top.u_b0_a)", text);
        Assert.Contains("projB:B0 (top.u_b0_b)", text);
    }
}
