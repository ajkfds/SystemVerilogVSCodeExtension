using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using SystemVerilogCore;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// A failed instance parse must not be remembered as "done".
/// </summary>
/// <remarks>
/// <para>
/// <b>The reported symptom.</b> Expanding an instance node sometimes produced no
/// children, and the parse log stayed empty - while repeating the same click
/// sometimes worked.
/// </para>
/// <para>
/// <b>The cause.</b> <c>ParseInstanceItem</c> falls back to the file's PLAIN
/// parse when the instance parse yields nothing, and then stamped that fallback
/// with the source's document version. The stamp means "this node is parsed and
/// current", so <c>IsInstanceParseCurrent</c> returned true on every later
/// expand and the parse was SKIPPED - no children, and (because nothing was
/// parsed) nothing in the log either. The plain parse also has no parameter
/// overrides, so the level it lists is the wrong one.
/// </para>
/// <para>
/// <b>The fix this pins.</b> The fallback is still assigned (otherwise the
/// expand arrow would disappear and the node could never be retried), but it is
/// NOT stamped. The next listing therefore retries the real instance parse.
/// </para>
/// <para>
/// Pinned through the public request surface - expand twice and require the
/// children to be there - because the bug is invisible in a single expand: the
/// first call does parse (and logs), the second is the one that silently did
/// nothing.
/// </para>
/// </remarks>
public class InstanceParseRetryTests : IDisposable
{
    private readonly string _root;

    public InstanceParseRetryTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_retry_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        Global.Reset();
    }

    public void Dispose()
    {
        Global.Reset();
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
    }

    private static JsonElement Request(LspHandler handler, string method, object parameters)
    {
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(parameters));
        Assert.True(handler.TryHandleRequest(method, doc.RootElement, default, out object? result),
            method + " was not handled");
        return JsonDocument.Parse(JsonSerializer.Serialize(result)).RootElement.Clone();
    }

    private static void Notify(LspHandler handler, string method, object parameters)
    {
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(parameters));
        handler.TryHandleNotification(method, doc.RootElement, default);
    }

    private LspHandler CreateHandler(out InMemorySystemVerilogCore core)
    {
        core = new InMemorySystemVerilogCore();
        LspHandler handler = new(core);
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            processId = 1,
            rootUri = new Uri(_root).AbsoluteUri,
            capabilities = new { },
        }));
        handler.TryHandleRequest("initialize", doc.RootElement, default, out _);
        return handler;
    }

    /// <summary>
    /// top.sv instantiates mid, mid instantiates leaf: expanding mid must show
    /// leaf, every time - not only on the first attempt.
    /// </summary>
    private (string TopUri, string MidUri) WriteDesign()
    {
        string leafPath = Path.Combine(_root, "leaf.sv");
        File.WriteAllText(leafPath, "module leaf(input logic a);\n  assign x = a;\nendmodule\n");

        string midPath = Path.Combine(_root, "mid.sv");
        File.WriteAllText(midPath,
            "module mid(input logic a);\n  leaf u_leaf(.a(a));\nendmodule\n");

        string topPath = Path.Combine(_root, "top.sv");
        File.WriteAllText(topPath,
            "module top;\n  mid u_mid(.a(1'b0));\nendmodule\n");

        return (new Uri(topPath).AbsoluteUri, new Uri(midPath).AbsoluteUri);
    }

    private void OpenAll(LspHandler handler, string topUri, string midUri)
    {
        foreach ((string uri, string name) in new[]
                 {
                     (topUri, "top.sv"), (midUri, "mid.sv"),
                     (new Uri(Path.Combine(_root, "leaf.sv")).AbsoluteUri, "leaf.sv"),
                 })
        {
            Notify(handler, "textDocument/didOpen", new
            {
                textDocument = new
                {
                    uri, languageId = "systemverilog", version = 1,
                    text = File.ReadAllText(Path.Combine(_root, name)),
                },
            });
        }
    }

    /// <summary>The child labels of the node the token names.</summary>
    private static List<string> ChildrenOf(LspHandler handler, string expandToken)
    {
        JsonElement result = Request(handler, "rtl/hierarchy", new { expandToken });
        return result.GetProperty("nodes").EnumerateArray()
            .Select(n => n.GetProperty("label").GetString() ?? "")
            .ToList();
    }

    /// <summary>
    /// Walks the tree depth first until a node with <paramref name="label"/> is
    /// found, returning its expand token.
    /// </summary>
    /// <remarks>
    /// A search rather than a fixed path: the top level is the project node (this
    /// server always shows one, even for a single folder), then folders, then the
    /// files. Hard-coding that shape in the test would break on every layout
    /// change and would not be what the user does.
    /// </remarks>
    private static string? FindToken(LspHandler handler, string expandToken, string label, int depth = 0)
    {
        if (depth > 8) return null;

        JsonElement result = Request(handler, "rtl/hierarchy", new { expandToken });
        List<(string Label, string Token)> expandable = new();

        foreach (JsonElement node in result.GetProperty("nodes").EnumerateArray())
        {
            string nodeLabel = node.GetProperty("label").GetString() ?? "";
            string? token = node.TryGetProperty("expandToken", out JsonElement t)
                && t.ValueKind == JsonValueKind.String ? t.GetString() : null;

            if (nodeLabel == label && !string.IsNullOrEmpty(token)) return token;
            if (!string.IsNullOrEmpty(token)) expandable.Add((nodeLabel, token!));
        }

        foreach ((_, string childToken) in expandable)
        {
            string? found = FindToken(handler, childToken, label, depth + 1);
            if (found != null) return found;
        }
        return null;
    }

    private static string RequireToken(LspHandler handler, string label)
    {
        string? token = FindToken(handler, "", label);
        Assert.False(string.IsNullOrEmpty(token), "no expandable node labelled '" + label + "'");
        return token!;
    }

    /// <summary>
    /// Expanding the same instance TWICE shows the same children both times.
    /// </summary>
    /// <remarks>
    /// The second expand is the one the bug broke: the first parse ran and
    /// stamped the node, so the second was skipped. Asking twice is what a user
    /// does when the first attempt looks wrong.
    /// </remarks>
    [Fact]
    public void ExpandingTheSameInstanceTwice_ShowsTheChildrenBothTimes()
    {
        (string topUri, string midUri) = WriteDesign();
        LspHandler handler = CreateHandler(out InMemorySystemVerilogCore core);
        OpenAll(handler, topUri, midUri);

        // What the client does on a click: re-parse the node's document AS the
        // instance, THEN list. Doing the listing alone would test a different
        // entry point (the expand-only path) than the reported one.
        Request(handler, "rtl/reparse", new
        {
            uri = midUri,
            parentUri = topUri,
            instancePathSegments = new[] { "u_mid" },
        });

        // <b>Wait for the click's level parse.</b> `rtl/reparse` no longer parses
        // it on the request thread (that stopped the whole message loop for the
        // duration of a large module); it starts the parse and answers at once,
        // and the client re-asks when the push arrives. A test has no push, so
        // it waits here - the same wait the other expand tests use.
        core.WaitForPendingLevelParses();

        // top -> u_mid -> u_leaf
        // The instance node is what the user clicks; find it by label.
        string midToken = RequireToken(handler, "u_mid");

        List<string> first = ChildrenOf(handler, midToken);
        List<string> second = ChildrenOf(handler, midToken);

        Assert.Contains("u_leaf", first);
        Assert.Equal(first, second);
    }

    /// <summary>
    /// A listing that had to fall back to the plain parse is RETRIED, so a
    /// transient failure does not permanently disable the node.
    /// </summary>
    /// <remarks>
    /// This is the mechanism behind the intermittency: the first attempt may fail
    /// (a race with the initial workspace parse), and before the fix that failure
    /// was recorded as success, so every later click did nothing and logged
    /// nothing.
    /// </remarks>
    [Fact]
    public void AListingThatFellBack_IsRetriedRatherThanRemembered()
    {
        (string topUri, string midUri) = WriteDesign();
        LspHandler handler = CreateHandler(out InMemorySystemVerilogCore core);
        OpenAll(handler, topUri, midUri);

        Request(handler, "rtl/reparse", new
        {
            uri = midUri,
            parentUri = topUri,
            instancePathSegments = new[] { "u_mid" },
        });

        // The click's level parse now runs in the background (see the note in
        // the test above), so wait for it before listing.
        core.WaitForPendingLevelParses();

        string midToken = RequireToken(handler, "u_mid");

        // The node's parse must actually happen at least once: a listing that
        // produced children has to have parsed the instance (a fallback to the
        // plain file parse cannot know about u_leaf's own instantiation).
        Assert.Contains("u_leaf", ChildrenOf(handler, midToken));

        // Asking again must still produce the right level. A node that was
        // stamped with a fallback would answer from it here and list nothing.
        Assert.Contains("u_leaf", ChildrenOf(handler, midToken));
    }
}
