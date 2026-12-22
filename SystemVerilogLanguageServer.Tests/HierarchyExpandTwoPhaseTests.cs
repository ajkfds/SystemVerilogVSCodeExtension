using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// Expanding a node in the RTL Hierarchy answers from the parse result the item
/// ALREADY has, and parses the level afterwards.
/// </summary>
/// <remarks>
/// <para>
/// <b>The reported symptom.</b> Clicking a Verilog file / module instance to
/// expand it showed nothing for a long time: the request waited for the
/// parameter-overridden parse of the instantiated module before it answered. On
/// a large module that is long enough to look like the expand did not happen at
/// all.
/// </para>
/// <para>
/// <b>The contract these tests pin.</b>
/// </para>
/// <list type="number">
/// <item>The expand request returns promptly, whether or not the level it lists
/// has been parsed yet.</item>
/// <item>The level is parsed afterwards and the result is what a SECOND request
/// sees - that second request is what the client makes when
/// <c>rtl/hierarchyInvalidated</c> arrives.</item>
/// </list>
/// <para>
/// The distinction matters: an implementation that parses synchronously passes
/// (2) but fails (1), and one that never parses passes (1) but fails (2).
/// </para>
/// </remarks>
public class HierarchyExpandTwoPhaseTests : IDisposable
{
    private readonly string _root;

    public HierarchyExpandTwoPhaseTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_expand2_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
    }

    private LspHandler CreateHandler(out InMemorySystemVerilogCore core)
    {
        core = new InMemorySystemVerilogCore();
        LspHandler handler = new(core);
        string initialize = JsonSerializer.Serialize(new
        {
            processId = 1,
            rootUri = new Uri(_root).AbsoluteUri,
            capabilities = new { },
        });
        using JsonDocument doc = JsonDocument.Parse(initialize);
        handler.TryHandleRequest("initialize", doc.RootElement, default, out _);
        // The scan / index run in the background now. This suite is about the
        // EXPAND being two-phase, so the workspace has to be prepared first or
        // the first `rtl/hierarchy` would see no files at all.
        WorkspacePreparationTestWait.WaitForPrepared(handler);
        return handler;
    }

    private static JsonElement Request(LspHandler handler, string method, object parameters)
    {
        using JsonDocument doc = JsonDocument.Parse(JsonSerializer.Serialize(parameters));
        Assert.True(handler.TryHandleRequest(method, doc.RootElement, default, out object? result),
            method + " was not handled");
        return JsonDocument.Parse(JsonSerializer.Serialize(result)).RootElement.Clone();
    }

    private static string[] Labels(JsonElement result)
        => result.GetProperty("nodes").EnumerateArray()
            .Select(node => node.GetProperty("label").GetString() ?? string.Empty)
            .ToArray();

    private void WriteDesign()
    {
        File.WriteAllText(Path.Combine(_root, "top.sv"), "module top; mid u_mid(); endmodule\n");
        File.WriteAllText(Path.Combine(_root, "mid.sv"), "module mid; leaf u_leaf(); endmodule\n");
        File.WriteAllText(Path.Combine(_root, "leaf.sv"), "module leaf; endmodule\n");
    }

    /// <summary>
    /// Expanding the file answers with its first level even though the level it
    /// is about to list has not been parsed yet.
    /// </summary>
    /// <remarks>
    /// The file's own first level comes from an INDEX parse (block names only),
    /// so it is available immediately. What is NOT available immediately is the
    /// instance's own parse - which is why the second level starts empty.
    /// </remarks>
    [Fact]
    public void ExpandingAFile_AnswersBeforeTheInstanceLevelIsParsed()
    {
        WriteDesign();
        LspHandler handler = CreateHandler(out _);

        JsonElement top = Request(handler, "rtl/hierarchy", new { }).GetProperty("nodes");
        JsonElement project = top.EnumerateArray()
            .Single(n => n.GetProperty("icon").GetString() == "project");
        JsonElement contents = Request(handler, "rtl/hierarchy", new
        {
            expandToken = project.GetProperty("expandToken").GetString(),
        });
        JsonElement fileNode = contents.GetProperty("nodes").EnumerateArray()
            .Single(n => n.GetProperty("label").GetString() == "top.sv");

        // The file level: answered without a full parse of top.sv.
        JsonElement level0 = Request(handler, "rtl/hierarchy", new
        {
            expandToken = fileNode.GetProperty("expandToken").GetString(),
        });
        Assert.Equal(new[] { "u_mid" }, Labels(level0));
    }

    /// <summary>
    /// The instance level is parsed AFTER the request answered: the first answer
    /// is empty, and the same request repeated once the parse has landed shows
    /// the real children.
    /// </summary>
    /// <remarks>
    /// This is the two-step contract in one test. An implementation that parsed
    /// synchronously would return <c>u_leaf</c> on the FIRST call and fail here,
    /// which is what makes this a pin rather than a description.
    /// </remarks>
    [Fact]
    public void AnInstanceLevel_IsEmptyFirst_ThenFilledInByTheFollowUpParse()
    {
        WriteDesign();
        LspHandler handler = CreateHandler(out InMemorySystemVerilogCore core);

        JsonElement top = Request(handler, "rtl/hierarchy", new { }).GetProperty("nodes");
        JsonElement project = top.EnumerateArray()
            .Single(n => n.GetProperty("icon").GetString() == "project");
        JsonElement contents = Request(handler, "rtl/hierarchy", new
        {
            expandToken = project.GetProperty("expandToken").GetString(),
        });
        JsonElement fileNode = contents.GetProperty("nodes").EnumerateArray()
            .Single(n => n.GetProperty("label").GetString() == "top.sv");
        JsonElement level0 = Request(handler, "rtl/hierarchy", new
        {
            expandToken = fileNode.GetProperty("expandToken").GetString(),
        });
        JsonElement mid = level0.GetProperty("nodes")[0];
        Assert.True(mid.GetProperty("hasChildren").GetBoolean(),
            "u_mid instantiates u_leaf, so it must advertise an expand arrow");

        // FIRST call: the instance has no parse of its own yet, so the level is
        // empty - but it returned immediately, which is the point.
        string instanceToken = mid.GetProperty("expandToken").GetString() ?? string.Empty;
        Assert.False(string.IsNullOrEmpty(instanceToken));
        JsonElement first = Request(handler, "rtl/hierarchy", new { expandToken = instanceToken });
        Assert.Empty(Labels(first));

        // The parse started by that request lands, and the repeat shows it.
        core.WaitForPendingLevelParses();
        JsonElement second = Request(handler, "rtl/hierarchy", new { expandToken = instanceToken });
        Assert.Equal(new[] { "u_leaf" }, Labels(second));
    }

    /// <summary>
    /// The expand does not block on the parse, even when the module is big.
    /// </summary>
    /// <remarks>
    /// A timing test is a blunt instrument, but the difference here is between
    /// "one small parse" and "a parse of thousands of lines", which is orders of
    /// magnitude - the bound only has to separate those, not measure anything.
    /// </remarks>
    [Fact]
    public void Expanding_DoesNotWaitForALargeModuleParse()
    {
        WriteDesign();
        // A big module: the instance level needs a full parse of this to exist.
        System.Text.StringBuilder big = new("module mid;\n");
        for (int i = 0; i < 4000; i++) big.Append("  logic [7:0] w").Append(i).Append(";\n");
        big.Append("  leaf u_leaf();\nendmodule\n");
        File.WriteAllText(Path.Combine(_root, "mid.sv"), big.ToString());

        LspHandler handler = CreateHandler(out InMemorySystemVerilogCore core);

        JsonElement top = Request(handler, "rtl/hierarchy", new { }).GetProperty("nodes");
        JsonElement project = top.EnumerateArray()
            .Single(n => n.GetProperty("icon").GetString() == "project");
        JsonElement contents = Request(handler, "rtl/hierarchy", new
        {
            expandToken = project.GetProperty("expandToken").GetString(),
        });
        JsonElement fileNode = contents.GetProperty("nodes").EnumerateArray()
            .Single(n => n.GetProperty("label").GetString() == "top.sv");
        JsonElement level0 = Request(handler, "rtl/hierarchy", new
        {
            expandToken = fileNode.GetProperty("expandToken").GetString(),
        });
        string instanceToken = level0.GetProperty("nodes")[0].GetProperty("expandToken").GetString()
            ?? string.Empty;

        Stopwatch stopwatch = Stopwatch.StartNew();
        Request(handler, "rtl/hierarchy", new { expandToken = instanceToken });
        stopwatch.Stop();
        long answeredIn = stopwatch.ElapsedMilliseconds;

        // How long the parse this request did NOT wait for actually takes. Taking
        // it here (the follow-up parse is already running, so this mostly waits)
        // makes the comparison concrete instead of a hard-coded budget: the
        // expand must be far cheaper than the parse it defers.
        Stopwatch parse = Stopwatch.StartNew();
        core.WaitForPendingLevelParses();
        parse.Stop();

        // A synchronous expand would take at least as long as the parse. Compare
        // against it rather than against a millisecond budget, so the assertion
        // does not depend on how fast this machine is - only on the ORDER of the
        // two, which is the actual contract.
        Assert.True(answeredIn * 4 < parse.ElapsedMilliseconds || answeredIn < 50,
            $"the expand took {answeredIn} ms but the parse it deferred takes "
            + $"{parse.ElapsedMilliseconds} ms, so it waited for it");
    }

    /// <summary>
    /// The follow-up parse really is what fills the level in - not the first
    /// request having secretly parsed it.
    /// </summary>
    /// <remarks>
    /// The timing test above shows the expand does not WAIT; this shows it also
    /// does not SKIP. Together they force the two-step shape: answer now, parse
    /// after, push the result.
    /// </remarks>
    [Fact]
    public void TheFollowUpParse_IsWhatFillsInTheLevel()
    {
        WriteDesign();
        LspHandler handler = CreateHandler(out InMemorySystemVerilogCore core);

        JsonElement top = Request(handler, "rtl/hierarchy", new { }).GetProperty("nodes");
        JsonElement project = top.EnumerateArray()
            .Single(n => n.GetProperty("icon").GetString() == "project");
        JsonElement contents = Request(handler, "rtl/hierarchy", new
        {
            expandToken = project.GetProperty("expandToken").GetString(),
        });
        JsonElement fileNode = contents.GetProperty("nodes").EnumerateArray()
            .Single(n => n.GetProperty("label").GetString() == "top.sv");
        JsonElement level0 = Request(handler, "rtl/hierarchy", new
        {
            expandToken = fileNode.GetProperty("expandToken").GetString(),
        });
        string instanceToken = level0.GetProperty("nodes")[0].GetProperty("expandToken").GetString()
            ?? string.Empty;

        // Nothing has parsed `mid.sv`'s instance level yet.
        JsonElement first = Request(handler, "rtl/hierarchy", new { expandToken = instanceToken });
        Assert.Empty(Labels(first));

        // The scheduled parse is what produces it.
        core.WaitForPendingLevelParses();
        JsonElement second = Request(handler, "rtl/hierarchy", new { expandToken = instanceToken });
        Assert.Equal(new[] { "u_leaf" }, Labels(second));
    }
}
