using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The TCP transport used for debugging (<c>--port</c>, see SVLSP_SERVER_PORT in
/// extension.js) has to serve connections CONCURRENTLY.
/// </summary>
/// <remarks>
/// It used to await the session loop inline, so a connection that was accepted
/// but then went quiet - the socket of an extension host that had already been
/// replaced by "Developer: Reload Window" - starved every later connection. The
/// new client's TCP connect succeeded (the OS backlog accepts it) but its
/// <c>initialize</c> was never read, so the extension logged
/// <c>request timed out: initialize</c> and the RTL Hierarchy stayed empty with
/// no server-side message at all. This test reproduces exactly that: open a
/// silent connection first, then a live one, and require an answer.
/// </remarks>
public class TcpTransportTests
{
    [Fact]
    public async Task QuietConnection_DoesNotBlockANewSession()
    {
        string dll = ServerDllPath();
        if (!File.Exists(dll)) return;      // nothing built: nothing to probe

        int port = FreePort();

        ProcessStartInfo psi = new("dotnet")
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add(dll);
        psi.ArgumentList.Add("--port");
        psi.ArgumentList.Add(port.ToString());

        using Process proc = Process.Start(psi)!;
        StringBuilder stderr = new();
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (stderr) stderr.AppendLine(e.Data); };
        proc.BeginErrorReadLine();

        try
        {
            await WaitForListeningAsync(stderr);

            // 1) a connection that never sends anything (the stale host)
            using TcpClient stale = new();
            await stale.ConnectAsync("127.0.0.1", port);
            await Task.Delay(200);

            // 2) a live connection that must be answered
            using TcpClient live = new();
            await live.ConnectAsync("127.0.0.1", port);
            NetworkStream stream = live.GetStream();

            const string body =
                "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\"," +
                "\"params\":{\"processId\":1,\"capabilities\":{}}}";
            byte[] payload = Encoding.UTF8.GetBytes(body);
            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                "Content-Length: " + payload.Length + "\r\n\r\n"));
            await stream.WriteAsync(payload);
            await stream.FlushAsync();

            Task<string> read = ReadOneAsync(stream);
            Task done = await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(15)));
            Assert.True(done == read,
                "initialize was not answered: a quiet connection blocked the new session.\n" +
                "server stderr:\n" + stderr);

            string response = await read;
            Assert.Contains("\"capabilities\"", response);
        }
        finally
        {
            try { if (!proc.HasExited) proc.Kill(true); } catch { /* already gone */ }
        }
    }

    private static async Task WaitForListeningAsync(StringBuilder stderr)
    {
        for (int i = 0; i < 150; i++)
        {
            string text;
            lock (stderr) text = stderr.ToString();
            if (text.Contains("listening", StringComparison.Ordinal)) return;
            await Task.Delay(100);
        }
        throw new Xunit.Sdk.XunitException("the server did not start listening:\n" + stderr);
    }

    private static int FreePort()
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string ServerDllPath()
    {
        // Prefer the assembly this test project already references, so the
        // probe runs the same build the tests do (bin/ may be locked by a
        // running debug session, which is why the tests are built with an
        // explicit BaseOutputPath).
        string here = AppContext.BaseDirectory;
        string candidate = Path.Combine(here, "SystemVerilogLanguageServer.dll");
        if (File.Exists(candidate)) return candidate;

        DirectoryInfo? dir = new(here);
        while (dir != null)
        {
            string build = Path.Combine(dir.FullName, "SystemVerilogLanguageServer",
                "bin", "Debug", "net10.0", "SystemVerilogLanguageServer.dll");
            if (File.Exists(build)) return build;
            dir = dir.Parent;
        }
        return candidate;
    }

    private static async Task<string> ReadOneAsync(NetworkStream stream)
    {
        byte[] buffer = new byte[64 * 1024];
        StringBuilder acc = new();
        while (true)
        {
            int n = await stream.ReadAsync(buffer);
            if (n == 0) return acc.ToString();
            acc.Append(Encoding.UTF8.GetString(buffer, 0, n));
            string text = acc.ToString();
            int sep = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (sep < 0) continue;

            string header = text.Substring(0, sep);
            int idx = header.IndexOf("Content-Length:", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) continue;
            int length = int.Parse(header.Substring(idx + "Content-Length:".Length).Trim());
            if (text.Length >= sep + 4 + length) return text.Substring(sep + 4, length);
        }
    }
}
