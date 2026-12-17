using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using SystemVerilogCore;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// Create File / Create Folder / Create Source File put the new entry INSIDE the
/// folder the user right-clicked.
/// </summary>
/// <remarks>
/// <para>
/// <b>The reported bug:</b> right-clicking a folder node and choosing Add created
/// the file in the folder's PARENT. The menu context's <c>DirPath</c> - "the
/// directory this row acts on" - was filled with
/// <c>Path.GetDirectoryName(fsPath)</c> for every node kind, which is the parent
/// of a folder as well as of a file.
/// </para>
/// <para>
/// A file / instance node keeps the parent: there is no "inside" a file, so the
/// new file goes beside it.
/// </para>
/// </remarks>
public class HierarchyMenuCreatePathTests : IDisposable
{
    private readonly string _root;

    public HierarchyMenuCreatePathTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_mk_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "src"));
        File.WriteAllText(Path.Combine(_root, "top.sv"), "module top; endmodule\n");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
    }

    private LspHandler CreateHandler()
    {
        LspHandler handler = new(new InMemorySystemVerilogCore());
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

    /// <summary>Invokes a menu row and returns the operation the client must perform.</summary>
    private static (string? Kind, string? Path) Invoke(
        LspHandler handler, string id, string kind, string fsPath, string argument)
    {
        string json = JsonSerializer.Serialize(new { id, kind, fsPath, argument });
        using JsonDocument doc = JsonDocument.Parse(json);
        Assert.True(handler.TryHandleRequest(
                "rtl/hierarchyMenuInvoke", doc.RootElement, default, out object? result),
            "rtl/hierarchyMenuInvoke was not handled");

        string text = JsonSerializer.Serialize(result);
        using JsonDocument resultDoc = JsonDocument.Parse(text);
        JsonElement root = resultDoc.RootElement;

        if (!root.TryGetProperty("operation", out JsonElement operation)
            || operation.ValueKind != JsonValueKind.Object)
        {
            Assert.Fail($"no operation; the row answered: {text}");
        }

        return (
            operation.TryGetProperty("kind", out var k) ? k.GetString() : null,
            operation.TryGetProperty("path", out var p) ? p.GetString() : null);
    }

    /// <summary>
    /// Add on a FOLDER creates the file INSIDE it.
    /// </summary>
    /// <remarks>
    /// The reported case. Before the fix the path was <c>&lt;root&gt;/newfile</c>;
    /// it must be <c>&lt;root&gt;/src/newfile</c>.
    /// </remarks>
    [Fact]
    public void CreateFile_OnAFolder_GoesInsideIt()
    {
        LspHandler handler = CreateHandler();
        string folder = Path.Combine(_root, "src");

        (string? kind, string? path) = Invoke(
            handler, SystemVerilogCore.Menus.HierarchyMenuCatalog.MenuId.AddBlankFile,
            "folder", folder, "newfile");

        Assert.Equal("createFile", kind);
        Assert.Equal(Path.Combine(folder, "newfile"), path);
    }

    /// <summary>
    /// Add on a FILE creates the new file BESIDE it (there is no "inside" a file).
    /// </summary>
    /// <remarks>
    /// The direction the fix must not break: treating every node as a directory
    /// would produce <c>&lt;root&gt;/top.sv/newfile</c>, which is not a path.
    /// </remarks>
    [Fact]
    public void CreateFile_OnAFile_GoesBesideIt()
    {
        LspHandler handler = CreateHandler();
        string filePath = Path.Combine(_root, "top.sv");

        (string? kind, string? path) = Invoke(
            handler, SystemVerilogCore.Menus.HierarchyMenuCatalog.MenuId.AddBlankFile,
            "file", filePath, "newfile");

        Assert.Equal("createFile", kind);
        Assert.Equal(Path.Combine(_root, "newfile"), path);
    }

    /// <summary>
    /// A folder nested deeper still creates inside ITSELF, not in its parent.
    /// </summary>
    /// <remarks>
    /// Guards against a fix that only special-cases a top-level folder.
    /// </remarks>
    [Fact]
    public void CreateFile_OnANestedFolder_GoesInsideThatFolder()
    {
        string nested = Path.Combine(_root, "src", "rtl");
        Directory.CreateDirectory(nested);

        LspHandler handler = CreateHandler();

        (string? kind, string? path) = Invoke(
            handler, SystemVerilogCore.Menus.HierarchyMenuCatalog.MenuId.AddBlankFile,
            "folder", nested, "deep");

        Assert.Equal("createFile", kind);
        Assert.Equal(Path.Combine(nested, "deep"), path);
    }

    /// <summary>
    /// Create Folder on a folder creates the new folder INSIDE it.
    /// </summary>
    /// <remarks>
    /// Same rule, different row: both go through <c>DirPath</c>, so a fix that
    /// only touched the file path would leave this one broken.
    /// </remarks>
    [Fact]
    public void CreateFolder_OnAFolder_GoesInsideIt()
    {
        LspHandler handler = CreateHandler();
        string folder = Path.Combine(_root, "src");

        (string? kind, string? path) = Invoke(
            handler, SystemVerilogCore.Menus.HierarchyMenuCatalog.MenuId.AddFolder,
            "folder", folder, "sub");

        Assert.Equal("createFolder", kind);
        Assert.Equal(Path.Combine(folder, "sub"), path);
    }
}
