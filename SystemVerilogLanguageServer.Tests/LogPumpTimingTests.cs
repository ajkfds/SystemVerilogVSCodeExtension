using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The parse log must arrive <b>while</b> a parse runs, not in one burst when it
/// finishes.
/// </summary>
/// <remarks>
/// <para>
/// <b>The reported symptom.</b> Opening the "SystemVerilog Parse Log" during
/// <c>initialize</c> or a Simulation Setup showed nothing, then everything at
/// once when the work completed.
/// </para>
/// <para>
/// <b>The cause was thread-pool starvation, not batching.</b> The pump was
/// <c>Task.Run</c> + <c>await Task.Delay(120ms)</c>, so every flush needed a
/// thread-pool slot. A workspace parse saturates every core, and a timer
/// continuation still has to be SCHEDULED - so the flush waited for the parse to
/// free a worker. Measured on a 120-file workspace: 105 lines at +246 ms, then
/// <b>2091 ms of silence</b>, then the rest in one burst.
/// </para>
/// <para>
/// The pump is now a dedicated background thread, which does not compete for a
/// pool slot. Same measurement after the fix: <b>largest gap 147 ms</b> and 24
/// pushes spread across the 3.1 s parse.
/// </para>
/// </remarks>
public class LogPumpTimingTests : IDisposable
{
    private readonly string _root;

    public LogPumpTimingTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "svlsp_logt_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);

        // Enough work that a parse takes well over a second, so a pump that only
        // runs between parses is obvious.
        for (int i = 0; i < 120; i++)
        {
            System.Text.StringBuilder sb = new("module m" + i + ";\n");
            for (int k = 0; k < 200; k++) sb.Append("  logic [7:0] w").Append(k).Append(";\n");
            sb.Append("endmodule\n");
            File.WriteAllText(Path.Combine(_root, "m" + i + ".sv"), sb.ToString());
        }
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
        SystemVerilogCore.Global.Reset();
    }

    /// <summary>
    /// The pump keeps flushing <b>while the thread pool is saturated</b>, which is
    /// the state a workspace parse puts the process in.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why this shape and not a wall-clock measurement.</b> The bug is "the
    /// pump needs a thread-pool slot to run", so this reproduces exactly that: the
    /// pool is pinned to ONE worker and that worker is occupied. A pump built on
    /// <c>Task.Run</c> + <c>await Task.Delay</c> cannot resume and delivers
    /// nothing; a dedicated thread is unaffected.
    /// </para>
    /// <para>
    /// Measuring elapsed time during a real <c>initialize</c> was the first
    /// attempt and it was flaky: the suite runs many parses in parallel, so the
    /// whole machine is loaded and even a dedicated thread may not be scheduled
    /// promptly. This version does not depend on machine speed at all.
    /// </para>
    /// </remarks>
    [Fact]
    public void TheLogStillArrives_WhileTheThreadPoolIsStarved()
    {
        InMemorySystemVerilogCore core = new();
        LspHandler handler = new(core);

        List<int> pushes = new();
        object gate = new();
        handler.NotificationSender = message =>
        {
            if (message.Method != "rtl/log") return;
            if (message.Params is not LogTailParams tail) return;
            lock (gate) pushes.Add(tail.Lines.Count);
        };

        handler.StartLogPump(CancellationToken.None);
        using (JsonDocument doc = JsonDocument.Parse("{\"enabled\":true}"))
        {
            handler.TryHandleRequest("rtl/log/enable", doc.RootElement, default, out _);
        }

        // Pin the pool to ONE worker and occupy it. Anything that needs a pool
        // slot to resume is now stuck - which is what a workspace parse does to
        // the process, only less deterministically.
        ThreadPool.GetMinThreads(out int minWorker, out int minIo);
        ThreadPool.GetMaxThreads(out int maxWorker, out int maxIo);
        using ManualResetEventSlim release = new(false);
        try
        {
            ThreadPool.SetMinThreads(1, minIo);
            ThreadPool.SetMaxThreads(1, maxIo);

            _ = Task.Run(() => release.Wait(TimeSpan.FromSeconds(10)));
            Thread.Sleep(150);   // let the blocker take the only worker

            for (int i = 0; i < 5; i++)
            {
                SystemVerilogCore.Global.AppendLog("starved " + i, SystemVerilogCore.LogColor.Info);
            }

            Thread.Sleep(700);   // several pump ticks, no worker available

            lock (gate)
            {
                Assert.True(pushes.Count > 0,
                    "the log pump delivered nothing while the thread pool was starved, "
                    + "so it is running on the pool instead of its own thread");
            }
        }
        finally
        {
            release.Set();
            ThreadPool.SetMinThreads(minWorker, minIo);
            ThreadPool.SetMaxThreads(maxWorker, maxIo);
        }
    }

    /// <summary>
    /// The pump is a dedicated thread, so a saturated thread pool cannot stall
    /// it.
    /// </summary>
    /// <remarks>
    /// Pinned separately from the timing test because the timing test depends on
    /// the machine being slow enough to starve the pool; this one states the
    /// mechanism. <c>Task.Run</c> here would be the regression, so the absence of
    /// a pool hop is what is asserted.
    /// </remarks>
    [Fact]
    public void ThePump_DoesNotRunOnTheThreadPool()
    {
        string path = FindServerSource("LspHandler.Log.cs");
        string text = StripComments(File.ReadAllText(path));

        // A System.Threading.Thread is created and marked background (so it can
        // never keep the process alive). The declaration may be target-typed
        // (`Thread pump = new(...)`), so the type name and the property are what
        // is checked, not the `new Thread(` spelling.
        Assert.Contains("Thread pump", text);
        Assert.Contains("IsBackground = true", text);

        // The wait must not be a Task.Delay: that needs a pool slot to resume,
        // which is exactly what starved during a parse.
        Assert.DoesNotContain("Task.Delay(LogFlushInterval", text);
        // ... and the pump must not be started on the pool either.
        Assert.DoesNotContain("Task.Run(async", text);
    }

    private static string FindServerSource(string fileName)
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        List<string> tried = new();
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "SystemVerilogLanguageServer", "Server", fileName);
            tried.Add(candidate);
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new InvalidOperationException(
            fileName + " not found. Tried:\n" + string.Join("\n", tried));
    }

    /// <summary>Removes // and /* */ comments so prose cannot satisfy a check.</summary>
    private static string StripComments(string text)
    {
        System.Text.StringBuilder sb = new(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                while (i < text.Length && text[i] != '\n') i++;
                continue;
            }
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < text.Length && !(text[i] == '*' && text[i + 1] == '/')) i++;
                i += 2;
                continue;
            }
            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }
}
