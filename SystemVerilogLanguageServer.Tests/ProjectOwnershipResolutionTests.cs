using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// File resolution must keep the file's OWNING project, and a URI must name one
/// file whichever project is asked.
/// </summary>
/// <remarks>
/// <para>
/// <b>The reported symptom.</b> With several workspace folders open, an instance
/// resolved to a different route through the same relative path, and parameter
/// overrides were applied to the wrong source.
/// </para>
/// <para>
/// <b>Two causes, both pinned here.</b> The file lookup preferred "my project,
/// then anyone else's", so the same relative path in two folders resolved by
/// whichever project happened to ask. And loading a file from disk fell back to
/// the ASKING project when the path was under no root, which put a foreign file
/// into that project's name space - the very thing the per-project name space
/// rule forbids.
/// </para>
/// </remarks>
public class ProjectOwnershipResolutionTests : IDisposable
{
    private readonly string _rootA;
    private readonly string _rootB;

    public ProjectOwnershipResolutionTests()
    {
        string root = Path.Combine(Path.GetTempPath(), "svlsp_owner_" + Guid.NewGuid().ToString("N"));
        _rootA = Path.Combine(root, "projA");
        _rootB = Path.Combine(root, "projB");
        Directory.CreateDirectory(_rootA);
        Directory.CreateDirectory(_rootB);
    }

    public void Dispose()
    {
        try { Directory.Delete(Path.GetDirectoryName(_rootA)!, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
    }

    private static InMemoryProject AddProject(InMemorySystemVerilogCore core, string root)
    {
        InMemoryProject project = core.GetOrCreateProjectForRoot(root);
        project.SetPluginRootPath(root);
        return project;
    }

    private static InMemoryFile Add(InMemoryProject project, string root, string name, string text)
    {
        string path = Path.Combine(root, name);
        File.WriteAllText(path, text);
        return project.AddOrUpdateFile(new Uri(path).AbsoluteUri, path, text, true);
    }

    /// <summary>
    /// The SAME relative path in two projects resolves to each project's own file
    /// when looked up by URI.
    /// </summary>
    /// <remarks>
    /// The two files are deliberately identical in name and different in content,
    /// because that is the case a "first project that has it" lookup gets wrong:
    /// the answer then depends on dictionary order rather than on the path.
    /// </remarks>
    [Fact]
    public void TheSameRelativePathInTwoProjects_ResolvesToEachOwnFile()
    {
        InMemorySystemVerilogCore core = new();
        InMemoryProject projectA = AddProject(core, _rootA);
        InMemoryProject projectB = AddProject(core, _rootB);

        InMemoryFile inA = Add(projectA, _rootA, "top.sv", "module top; endmodule\n");
        InMemoryFile inB = Add(projectB, _rootB, "top.sv", "module top; endmodule\n");

        Assert.NotSame(inA, inB);

        // By URI: each one comes back exactly as registered, from either side.
        Assert.Same(inA, core.FindFileByUri(inA.Id));
        Assert.Same(inB, core.FindFileByUri(inB.Id));

        // And the owning project is decided by the ROOT the path lives under.
        Assert.Same(projectA, core.FindProjectForPath(Path.Combine(_rootA, "top.sv")));
        Assert.Same(projectB, core.FindProjectForPath(Path.Combine(_rootB, "top.sv")));
    }

    /// <summary>
    /// A file under no workspace root is registered in the ORPHAN project, never
    /// in the project that happened to ask.
    /// </summary>
    /// <remarks>
    /// Putting it in the asking project would make its modules visible from that
    /// workspace without <c>// @project</c>, which is the name-space rule the
    /// whole per-project design rests on. The two resolution paths
    /// (<c>GetOrCreateProjectForUri</c> and the disk loader) used to disagree
    /// here, so only one of them was safe.
    /// </remarks>
    [Fact]
    public void AFileOutsideEveryRoot_GoesToTheOrphanProject()
    {
        InMemorySystemVerilogCore core = new();
        InMemoryProject projectA = AddProject(core, _rootA);

        string outside = Path.Combine(Path.GetTempPath(), "svlsp_outside_" + Guid.NewGuid().ToString("N") + ".sv");
        try
        {
            File.WriteAllText(outside, "module outside; endmodule\n");

            LspHandler handler = new(core);
            string initialize = JsonSerializer.Serialize(new
            {
                processId = 1,
                rootUri = new Uri(_rootA).AbsoluteUri,
                capabilities = new { },
            });
            using (JsonDocument doc = JsonDocument.Parse(initialize))
            {
                handler.TryHandleRequest("initialize", doc.RootElement, default, out _);
            }
            WorkspacePreparationTestWait.WaitForPrepared(handler);

            // An rtl/reparse request loads the file from disk.
            string request = JsonSerializer.Serialize(new
            {
                uri = new Uri(outside).AbsoluteUri,
            });
            using (JsonDocument doc = JsonDocument.Parse(request))
            {
                handler.TryHandleRequest("rtl/reparse", doc.RootElement, default, out _);
            }

            // It is known (so its parse result is reachable) ...
            Assert.NotNull(core.FindFileByUri(new Uri(outside).AbsoluteUri));

            // ... and it did NOT join projA's name space.
            Assert.Null(projectA.FindFile(new Uri(outside).AbsoluteUri));
        }
        finally
        {
            try { File.Delete(outside); } catch { /* best effort */ }
        }
    }

    /// <summary>
    /// A file already registered in another project is returned as it is, not
    /// re-read from disk into the asking project.
    /// </summary>
    /// <remarks>
    /// <b>This is the <c>// @project</c> instance path.</b> Clicking such a node
    /// asks about a file of the OTHER workspace folder, so a project-local lookup
    /// misses it - and re-reading it from disk then overwrote the in-memory
    /// buffer (losing unsaved edits) and registered a second copy of the same
    /// path.
    /// </remarks>
    [Fact]
    public void AFileRegisteredInAnotherProject_IsReturnedAsItIs()
    {
        InMemorySystemVerilogCore core = new();
        InMemoryProject projectA = AddProject(core, _rootA);
        InMemoryProject projectB = AddProject(core, _rootB);

        InMemoryFile inB = Add(projectB, _rootB, "borrowed.sv", "module borrowed; endmodule\n");

        // An edit that only exists in the buffer.
        inB.SetText("module borrowed;\n  logic unsaved;\nendmodule\n", 2);

        // Asked for from projectA's side: the SAME object comes back.
        InMemoryFile? found = core.FindFileByUri(inB.Id);
        Assert.Same(inB, found);
        Assert.Contains("unsaved", found!.CodeDocumentText, StringComparison.Ordinal);

        // And projectA did not gain a copy.
        Assert.Null(projectA.FindFile(inB.Id));
    }
}
