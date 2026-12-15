using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SystemVerilogCore;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The live log: <see cref="Global.AppendLog(string, LogColor)"/> is the sink the
/// parser writes to, and <c>rtl/log</c> is how those lines reach the client.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why the shape matters.</b> The sink is called from whatever thread is
/// parsing, including one holding the file's build lock. Calling a host callback
/// inline would run the host's I/O (and its locks) on that thread, so a slow or
/// disconnected client would stall the parse and a sink that took a lock could
/// invert against the parser's. The queue is therefore a lock-free enqueue and
/// the host drains it on its own timer - which is what these tests pin.
/// </para>
/// <para>
/// <b>Process-global state.</b> <see cref="Global"/> is one static sink for the
/// process (it is the parser's log), so a test that writes to it is visible to
/// every other test. Each test calls <see cref="Global.Reset"/> first and the
/// class runs in the menu-catalog collection, which is the collection that
/// already exists for exactly this reason.
/// </para>
/// </remarks>
[Collection(MenuCatalogCollection.Name)]
public class GlobalLogTests : IDisposable
{
    public GlobalLogTests() => Global.Reset();

    public void Dispose() => Global.Reset();

    // ------------------------------------------------------------------
    // The sink
    // ------------------------------------------------------------------

    /// <summary>
    /// Nothing is recorded until a host asks for it, so a headless run pays one
    /// volatile read per call and never grows a buffer.
    /// </summary>
    [Fact]
    public void AppendLog_RecordsNothingWhileDisabled()
    {
        Global.Enabled = false;

        Global.AppendLog("hello", LogColor.Info);

        Assert.Equal(0, Global.Count);
        Assert.False(Global.TryDequeue(out _));
    }

    /// <summary>A written line keeps its text, its colour and its time.</summary>
    [Fact]
    public void AppendLog_KeepsTheTextTheColourAndTheTime()
    {
        Global.Enabled = true;
        long before = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        Global.AppendLog("parse top.sv", LogColor.Warning);

        Assert.True(Global.TryDequeue(out LogEntry entry));
        Assert.Equal("parse top.sv", entry.Message);
        Assert.Equal(LogColor.Warning, entry.Color);
        Assert.True(entry.TimeMilliseconds >= before, "the time is captured when written");
    }

    /// <summary>An empty message is not a line; it would render as a blank row.</summary>
    [Fact]
    public void AppendLog_IgnoresAnEmptyMessage()
    {
        Global.Enabled = true;

        Global.AppendLog("", LogColor.Info);
        Global.AppendLog("   " + "x", LogColor.Info);

        Assert.Equal(1, Global.Count);
    }

    /// <summary>
    /// The queue is bounded: a host that never drains must not leak, and the
    /// oldest lines are the ones dropped (a live tail beats a stale history).
    /// </summary>
    [Fact]
    public void AppendLog_DropsTheOldestLinesWhenFull()
    {
        Global.Enabled = true;
        Global.Capacity = 3;

        for (int i = 0; i < 10; i++) Global.AppendLog("line" + i, LogColor.Info);

        Assert.Equal(3, Global.Count);
        Assert.Equal(7, Global.Dropped);

        List<LogEntry> drained = new();
        Global.Drain(drained);
        Assert.Equal(new[] { "line7", "line8", "line9" }, drained.Select(e => e.Message));
    }

    /// <summary>
    /// <b>The point of the design:</b> writing never blocks, so many threads can
    /// log at once while a parse holds its locks.
    /// </summary>
    /// <remarks>
    /// This is a smoke test for the shape, not a proof: it asserts that
    /// concurrent writers all get through and that nothing throws. A blocking
    /// sink would make this test hang, which is the failure it is guarding.
    /// </remarks>
    [Fact]
    public async Task AppendLog_IsSafeFromManyThreadsAtOnce()
    {
        Global.Enabled = true;
        Global.Capacity = 20000;

        const int threads = 8;
        const int perThread = 200;
        Task[] tasks = new Task[threads];
        for (int t = 0; t < threads; t++)
        {
            int id = t;
            tasks[t] = Task.Run(() =>
            {
                for (int i = 0; i < perThread; i++)
                {
                    Global.AppendLog("t" + id + ":" + i, LogColor.Debug);
                }
            });
        }

        // A blocking sink would make this time out, which is the failure this
        // guards; a lock-free enqueue finishes immediately.
        Task all = Task.WhenAll(tasks);
        Task finished = await Task.WhenAny(all, Task.Delay(TimeSpan.FromSeconds(20)));
        Assert.True(finished == all, "logging blocked a writer");
        await all;

        // Every line made it: the queue is unbounded below Capacity, so none were
        // dropped and none were lost to a race.
        Assert.Equal(threads * perThread, Global.Count);
        Assert.Equal(0, Global.Dropped);
    }

    /// <summary><see cref="Global.Reset"/> puts every counter back.</summary>
    [Fact]
    public void Reset_RestoresTheDefaults()
    {
        Global.Enabled = true;
        Global.Capacity = 5;
        Global.AppendLog("x", LogColor.Error);

        Global.Reset();

        Assert.False(Global.Enabled);
        Assert.Equal(0, Global.Count);
        Assert.Equal(0, Global.Dropped);
        Assert.Equal(Global.DefaultCapacity, Global.Capacity);
    }

    // ------------------------------------------------------------------
    // The push
    // ------------------------------------------------------------------

    /// <summary>
    /// With the tail enabled, a written line reaches the client as
    /// <c>rtl/log</c> with its colour as a camelCase NAME - not a number, and not
    /// a colour (the data layer must not name a UI concept).
    /// </summary>
    [Fact]
    public void ThePush_CarriesTheLineAndTheSemanticColour()
    {
        List<LspMessage> pushed = new();
        LspHandler handler = CreateHandler(pushed);

        handler.TryHandleRequest("rtl/log/enable", Json("""{"enabled":true}"""), default, out _);
        Global.AppendLog("walk u_child", LogColor.Success);
        handler.FlushLogTailForTest();

        LspMessage message = Assert.Single(pushed);
        Assert.Equal("rtl/log", message.Method);

        LogTailParams parameters = Assert.IsType<LogTailParams>(message.Params);
        LogLineDto line = Assert.Single(parameters.Lines);
        Assert.Equal("walk u_child", line.Message);
        Assert.Equal("success", line.Color);
        Assert.True(line.Time > 0);
    }

    /// <summary>
    /// Every <see cref="LogColor"/> has a camelCase wire name, derived from the
    /// member name - so the client's table cannot fall out of step with the enum.
    /// </summary>
    [Theory]
    [InlineData(LogColor.Debug, "debug")]
    [InlineData(LogColor.Info, "info")]
    [InlineData(LogColor.Success, "success")]
    [InlineData(LogColor.Warning, "warning")]
    [InlineData(LogColor.Error, "error")]
    [InlineData(LogColor.Muted, "muted")]
    public void EveryColour_HasACamelCaseWireName(LogColor color, string expected)
    {
        List<LspMessage> pushed = new();
        LspHandler handler = CreateHandler(pushed);

        handler.TryHandleRequest("rtl/log/enable", Json("""{"enabled":true}"""), default, out _);
        Global.AppendLog("x", color);
        handler.FlushLogTailForTest();

        LogTailParams parameters = Assert.IsType<LogTailParams>(Assert.Single(pushed).Params);
        Assert.Equal(expected, Assert.Single(parameters.Lines).Color);
    }

    /// <summary>
    /// With the tail disabled nothing is pushed, so a client that never opens the
    /// log is never sent a message it did not ask for.
    /// </summary>
    [Fact]
    public void ThePush_IsSilentUntilTheClientAsks()
    {
        List<LspMessage> pushed = new();
        LspHandler handler = CreateHandler(pushed);

        Global.AppendLog("nobody is listening", LogColor.Info);
        handler.FlushLogTailForTest();

        Assert.Empty(pushed);
    }

    /// <summary>
    /// Disabling clears the buffer, so re-enabling starts from "now" instead of
    /// replaying a burst the user already dismissed.
    /// </summary>
    [Fact]
    public void DisablingThePush_ClearsTheBuffer()
    {
        List<LspMessage> pushed = new();
        LspHandler handler = CreateHandler(pushed);

        handler.TryHandleRequest("rtl/log/enable", Json("""{"enabled":true}"""), default, out _);
        Global.AppendLog("stale", LogColor.Info);
        handler.TryHandleRequest("rtl/log/enable", Json("""{"enabled":false}"""), default, out _);

        Assert.Equal(0, Global.Count);

        handler.TryHandleRequest("rtl/log/enable", Json("""{"enabled":true}"""), default, out _);
        handler.FlushLogTailForTest();
        Assert.Empty(pushed);
    }

    /// <summary>
    /// The buffer size is the host's setting, so it travels with the switch.
    /// </summary>
    [Fact]
    public void TheCapacity_ComesFromTheClient()
    {
        LspHandler handler = CreateHandler(new List<LspMessage>());

        handler.TryHandleRequest(
            "rtl/log/enable", Json("""{"enabled":true,"capacity":123}"""), default, out _);

        Assert.Equal(123, Global.Capacity);
    }

    /// <summary>
    /// One tick pushes at most a bounded batch, so a burst arrives as a few
    /// messages instead of thousands.
    /// </summary>
    [Fact]
    public void ThePush_IsBatched()
    {
        List<LspMessage> pushed = new();
        LspHandler handler = CreateHandler(pushed);
        handler.TryHandleRequest("rtl/log/enable", Json("""{"enabled":true}"""), default, out _);

        for (int i = 0; i < 1000; i++) Global.AppendLog("line" + i, LogColor.Debug);
        handler.FlushLogTailForTest();

        LogTailParams parameters = Assert.IsType<LogTailParams>(Assert.Single(pushed).Params);
        Assert.Equal(400, parameters.Lines.Count);           // the batch cap
        Assert.Equal("line0", parameters.Lines[0].Message);  // oldest first
        Assert.Equal(600, Global.Count);                     // the rest waits
    }

    // ------------------------------------------------------------------
    // Instrumentation
    // ------------------------------------------------------------------

    /// <summary>
    /// A parse writes one summary line, coloured by whether the parser
    /// complained. Without this the log would be empty for the most common thing
    /// the server does.
    /// </summary>
    [Fact]
    public void ParsingAFile_WritesOneSummaryLine()
    {
        Global.Enabled = true;

        InMemorySystemVerilogCore core = new();
        LspHandler handler = new(core);
        SendDidOpen(handler, "file:///logged.sv", "module logged; endmodule");

        List<LogEntry> lines = new();
        Global.Drain(lines, 100);

        // The summary names the file, the counts and the elapsed time, so a live
        // tail shows what the server is doing and how long it took.
        Assert.Contains(lines, l =>
            l.Message.Contains("logged.sv") && l.Message.Contains("ms"));
    }

    // ------------------------------------------------------------------
    // helpers
    // ------------------------------------------------------------------

    private static LspHandler CreateHandler(List<LspMessage> pushed)
    {
        LspHandler handler = new(new InMemorySystemVerilogCore());
        handler.NotificationSender = pushed.Add;
        return handler;
    }

    private static JsonElement Json(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static void SendDidOpen(LspHandler handler, string uri, string text)
    {
        string json = JsonSerializer.Serialize(new
        {
            textDocument = new { uri, languageId = "systemverilog", version = 1, text },
        });
        using JsonDocument doc = JsonDocument.Parse(json);
        handler.TryHandleNotification("textDocument/didOpen", doc.RootElement, default);
    }
}
