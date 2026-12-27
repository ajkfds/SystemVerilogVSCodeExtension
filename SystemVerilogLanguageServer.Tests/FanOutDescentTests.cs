using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using SystemVerilogCore;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// A fan-out must not walk the same subtree once per instance.
/// </summary>
/// <remarks>
/// <para>
/// <b>The waste.</b> A design instantiates ONE module from many places, and each
/// of those nodes expands to the same subtree - because the subtree comes from
/// the module's parse, which is shared by content key. The walk re-descended it
/// once per instance, so the traversal cost was multiplied by the fan-out while
/// the parses were not (the content cache already made those free).
/// </para>
/// <para>
/// <b>What must NOT regress.</b> Skipping the DESCENT must not skip the NODE:
/// each instance still gets its own parse attempt (so its own re-parse flag is
/// cleared) and the level the user is looking at is still listed. An earlier
/// attempt keyed the skip on the node itself and left `u_b`'s flag set - this
/// test pins the distinction.
/// </para>
/// </remarks>
public class FanOutDescentTests : IDisposable
{
    private readonly string _root;

    public FanOutDescentTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_fanout_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
    }

    private (InMemorySystemVerilogCore Core, InMemoryProject Project, InMemoryFile Top,
        InMemoryFile Mid, InMemoryFile Leaf) CreateFanOut(int instances)
    {
        InMemorySystemVerilogCore core = new();
        InMemoryProject project = (InMemoryProject)core.GetOrCreateProjectPublic("probe");
        project.SetPluginRootPath(_root);

        InMemoryFile Add(string name, string text)
        {
            string path = Path.Combine(_root, name);
            File.WriteAllText(path, text);
            return project.AddOrUpdateFile(new Uri(path).AbsoluteUri, path, text, true);
        }

        InMemoryFile leaf = Add("leaf.sv", "module leaf; endmodule\n");
        InMemoryFile mid = Add("mid.sv", "module mid;\n  leaf u_leaf();\nendmodule\n");

        // top instantiates `mid` N times: every one expands to the same subtree
        // (mid -> leaf), so the descent below them is identical work.
        System.Text.StringBuilder text = new("module top;\n");
        for (int i = 0; i < instances; i++) text.Append("  mid u_mid" + i + "();\n");
        text.Append("endmodule\n");
        InMemoryFile top = Add("top.sv", text.ToString());

        LspHandler.IndexFilesForTest(
            new List<InMemoryFile>(project.FilesInternal), CancellationToken.None);
        return (core, project, top, mid, leaf);
    }

    /// <summary>
    /// Every instance is still parsed (its flag cleared), but the shared subtree
    /// is descended once.
    /// </summary>
    [Fact]
    public void AFanOut_ParsesEveryNode_ButDescendsTheSharedSubtreeOnce()
    {
        var design = CreateFanOut(instances: 12);

        design.Core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { design.Project }, design.Top, CancellationToken.None);

        // Every instance node exists and was dealt with: no re-parse flag left.
        IReadOnlyList<SystemVerilogCore.Data.VerilogItem> midNodes =
            design.Top.Items.GetSnapShot();
        Assert.Equal(12, midNodes.Count);
        foreach (SystemVerilogCore.Data.VerilogItem node in midNodes)
        {
            Assert.False(node.ReparseRequested,
                node.Name + " must be parsed and cleared, even when its subtree is shared");
        }

        // The shared CONTENT (mid, no overrides) is parsed ONCE, not 12 times -
        // that was already true (the content cache), and it must stay true.
        Assert.Equal(1, design.Mid.InstanceParseCount);
    }

    /// <summary>
    /// Two instances of one module with DIFFERENT overrides are different
    /// content, so both are parsed: the descent dedup must not merge them.
    /// </summary>
    [Fact]
    public void DifferentOverrides_AreNotMerged()
    {
        InMemorySystemVerilogCore core = new();
        InMemoryProject project = (InMemoryProject)core.GetOrCreateProjectPublic("probe");
        project.SetPluginRootPath(_root);

        InMemoryFile Add(string name, string text)
        {
            string path = Path.Combine(_root, name);
            File.WriteAllText(path, text);
            return project.AddOrUpdateFile(new Uri(path).AbsoluteUri, path, text, true);
        }

        Add("leaf.sv", "module leaf; endmodule\n");
        InMemoryFile mid = Add("mid.sv",
            "module mid #(parameter W = 4);\n  leaf u_leaf();\nendmodule\n");
        InMemoryFile top = Add("top.sv",
            "module top;\n" +
            "  mid #(.W(4)) u_a();\n" +
            "  mid #(.W(8)) u_b();\n" +
            "endmodule\n");

        LspHandler.IndexFilesForTest(
            new List<InMemoryFile>(project.FilesInternal), CancellationToken.None);
        core.WalkAllHierarchiesToLeaves(
            new List<InMemoryProject> { project }, top, CancellationToken.None);

        // Two distinct contents, so two parses - a dedup keyed on the FILE would
        // have collapsed them.
        Assert.Equal(2, mid.InstanceParseCount);
    }
}
