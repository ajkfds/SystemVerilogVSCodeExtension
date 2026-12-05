using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// Drives the <b>bundled</b> server over stdio exactly like the extension does
/// (Content-Length framing, VS Code URI form) and exercises <c>rtl/ui/*</c>.
///
/// <para>
/// This is the test that catches the failure that actually happened: "opening
/// the form failed" was not a source bug at all — the extension uses
/// <c>RtlEditorVscodeExtension/server/</c>, and that bundle predated
/// <c>rtl/ui/*</c>, so every request answered "Method not found". No unit test
/// on the source can see that, because the source was correct.
/// </para>
///
/// <para>
/// It also pins the wire shape end to end: open returns a tree, keys drive the
/// controller, Enter returns one text edit plus closePanel, and the messages
/// form answers too.
/// </para>
/// </summary>
public class BundledServerUiTests
{
    [Fact]
    public void BundledServer_AnswersTheUiProtocol()
    {
        string root = FindRepoRoot();

        // Prefer the BUNDLE, because the regression this test exists for was a
        // stale bundle (it predated rtl/ui/*, so every request answered "Method
        // not found" while the source was correct).
        //
        // The bundle is a build artefact and is not committed, so a fresh clone
        // has none. Fall back to the freshly built wrapper in that case: the
        // wire shape is then still verified, and the "stale bundle" property is
        // reported by the failure message instead of being silently skipped.
        string bundleDir = Path.Combine(root, "RtlEditorVscodeExtension",
            OperatingSystem.IsLinux() ? "server-linux-x64" : "server");
        string serverDll = Path.Combine(bundleDir, "SystemVerilogLanguageServer.dll");
        bool usingBundle = File.Exists(serverDll);
        if (!usingBundle)
        {
            string built = Path.Combine(root, "SystemVerilogLanguageServerWrapper", "bin",
                "Debug", "net10.0", "SystemVerilogLanguageServer.dll");
            Assert.True(File.Exists(built),
                "no server to drive: neither the bundle (" + serverDll + ") nor the build (" +
                built + ") exists. Build the wrapper first, and run " +
                "RtlEditorVscodeExtension/update-server.bat before packaging.");
            serverDll = built;
        }

        string work = Path.Combine(Path.GetTempPath(), "svlsp_uibundle_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        string filePath = Path.Combine(work, "top.sv");
        File.WriteAllText(filePath,
            "module child(input clk_i, output [7:0] result_o);\n" +
            "endmodule\n" +
            "module top;\n" +
            "  wire clk;\n" +
            "  wire [7:0] result;\n" +
            "  child u_child();\n" +
            "endmodule\n");

        // The form VS Code sends: lower-case drive letter, colon percent-encoded.
        string uri = VscodeUri(filePath);

        try
        {
            ProcessStartInfo psi = new("dotnet")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add(serverDll);

            using Process process = Process.Start(psi)!;
            using Stream stdin = process.StandardInput.BaseStream;
            using Stream stdout = process.StandardOutput.BaseStream;
            _ = process.StandardError.ReadToEndAsync();

            void Send(object message) => Write(stdin, message);

            // The server pushes notifications (publishDiagnostics) between
            // responses, exactly as it does to the extension. Only a message
            // carrying an id is a response.
            JsonElement Read()
            {
                while (true)
                {
                    JsonElement message = ReadMessage(stdout);
                    if (message.TryGetProperty("id", out _)) return message;
                }
            }

            Send(new
            {
                jsonrpc = "2.0",
                id = 1,
                method = "initialize",
                @params = new
                {
                    processId = 1,
                    rootUri = VscodeUri(work),
                    capabilities = new { },
                },
            });
            JsonElement init = Read();
            if (init.TryGetProperty("error", out JsonElement initError))
            {
                Assert.Fail("initialize failed: " + initError.GetRawText());
            }

            Send(new { jsonrpc = "2.0", method = "initialized", @params = new { } });

            string text = File.ReadAllText(filePath);
            Send(new
            {
                jsonrpc = "2.0",
                method = "textDocument/didOpen",
                @params = new
                {
                    textDocument = new { uri, languageId = "systemverilog", version = 1, text },
                },
            });

            // ---- rtl/ui/open (autoConnect) -------------------------------
            Send(new
            {
                jsonrpc = "2.0",
                id = 2,
                method = "rtl/ui/open",
                @params = new
                {
                    kind = "autoConnect",
                    textDocument = new { uri },
                    position = new { line = 5, character = 10 },
                },
            });
            JsonElement opened = Read();
            // Note: the message must not be built eagerly - when there is no
            // "error" property the element is Undefined and GetRawText throws.
            if (opened.TryGetProperty("error", out JsonElement openError))
            {
                Assert.Fail("rtl/ui/open failed (is the bundled server up to date? "
                    + "run update-server.bat): " + openError.GetRawText());
            }

            JsonElement result = opened.GetProperty("result");
            string panelId = result.GetProperty("panelId").GetString()!;
            Assert.False(string.IsNullOrEmpty(panelId));
            Assert.Contains("child u_child", result.GetProperty("title").GetString());
            JsonElement tree = result.GetProperty("tree");
            Assert.Equal("stack", tree.GetProperty("type").GetString());

            // ---- drive the form through the keyboard model ---------------
            foreach (string key in new[] { "ArrowLeft", "ArrowLeft", "ArrowLeft", "Enter" })
            {
                Send(new
                {
                    jsonrpc = "2.0",
                    id = 3,
                    method = "rtl/ui/event",
                    @params = new { panelId, nodeId = "root", kind = "key", key },
                });
                JsonElement evt = Read();
                if (evt.TryGetProperty("error", out JsonElement eventError))
                {
                    Assert.Fail("rtl/ui/event(" + key + ") failed: " + eventError.GetRawText());
                }

                if (key != "Enter") continue;

                JsonElement actions = evt.GetProperty("result").GetProperty("hostActions");
                Assert.Equal(2, actions.GetArrayLength());
                Assert.Equal("applyTextEdits", actions[0].GetProperty("kind").GetString());
                Assert.Equal("closePanel", actions[1].GetProperty("kind").GetString());

                JsonElement edit = actions[0].GetProperty("edits")[0];
                string newText = edit.GetProperty("newText").GetString()!;
                Assert.Contains("( clk )", newText);
                Assert.Contains("( result )", newText);
                // One line ending style only: mixed endings would be written
                // verbatim into the user's document.
                Assert.DoesNotContain("\r\n", newText);

                // The edit must carry an LSP range: the extension applies it
                // through vscode.WorkspaceEdit, and document offsets left
                // edit.range undefined (the replacement then landed at the top
                // of the file, so "accept" appeared to do nothing).
                Assert.False(edit.TryGetProperty("start", out _),
                    "the server must send LSP ranges, not offsets; "
                    + (usingBundle
                        ? "is the bundle up to date? run update-server.bat"
                        : "the freshly built server sent offsets"));
                JsonElement range = edit.GetProperty("range");
                Assert.True(range.GetProperty("start").GetProperty("line").GetInt32() >= 0);
                int startLine = range.GetProperty("start").GetProperty("line").GetInt32();
                int endLine = range.GetProperty("end").GetProperty("line").GetInt32();
                int startChar = range.GetProperty("start").GetProperty("character").GetInt32();
                int endChar = range.GetProperty("end").GetProperty("character").GetInt32();
                Assert.True(endLine > startLine || (endLine == startLine && endChar > startChar),
                    "the range must span the instantiation, not collapse to a point");
            }

            // ---- rtl/ui/open (messages) ----------------------------------
            Send(new
            {
                jsonrpc = "2.0",
                id = 4,
                method = "rtl/ui/open",
                @params = new
                {
                    kind = "messages",
                    scope = "workspace",
                    textDocument = new { uri },
                },
            });
            JsonElement messages = Read();
            if (messages.TryGetProperty("error", out JsonElement messagesError))
            {
                Assert.Fail("rtl/ui/open(messages) failed: " + messagesError.GetRawText());
            }
            Assert.Equal("stack",
                messages.GetProperty("result").GetProperty("tree").GetProperty("type").GetString());

            // ---- rtl/ui/close (notification, no response) ----------------
            Send(new { jsonrpc = "2.0", method = "rtl/ui/close", @params = new { panelId } });

            Send(new { jsonrpc = "2.0", id = 5, method = "shutdown", @params = new { } });
            Read();
            Send(new { jsonrpc = "2.0", method = "exit" });
            process.WaitForExit(5000);
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { /* best effort */ }
        }
    }

    private static string FindRepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        for (int i = 0; i < 10; i++)
        {
            if (Directory.Exists(Path.Combine(dir, "RtlEditorVscodeExtension"))
                && Directory.Exists(Path.Combine(dir, "SystemVerilogLanguageServer")))
            {
                return dir;
            }
            dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar))!;
        }
        throw new InvalidOperationException("repository root not found");
    }

    /// <summary>
    /// The URI form VS Code sends: lower-case drive letter, colon escaped. The
    /// server has to accept it (a plain AbsoluteUri is not what the client uses,
    /// and a mismatch was a real bug before).
    /// </summary>
    private static string VscodeUri(string path)
    {
        string full = Path.GetFullPath(path).Replace('\\', '/');
        if (full.Length >= 2 && full[1] == ':')
        {
            return "file:///" + full.Substring(0, 1).ToLowerInvariant() + "%3A" + full.Substring(2);
        }
        return "file://" + full;
    }

    private static void Write(Stream stdin, object message)
    {
        string json = JsonSerializer.Serialize(message);
        byte[] body = Encoding.UTF8.GetBytes(json);
        byte[] header = Encoding.ASCII.GetBytes("Content-Length: " + body.Length + "\r\n\r\n");
        stdin.Write(header, 0, header.Length);
        stdin.Write(body, 0, body.Length);
        stdin.Flush();
    }

    private static JsonElement ReadMessage(Stream stdout)
    {
        int contentLength = 0;
        StringBuilder header = new();
        while (true)
        {
            int b = stdout.ReadByte();
            if (b < 0) throw new EndOfStreamException("the server closed the stream");
            header.Append((char)b);
            string text = header.ToString();
            if (!text.EndsWith("\r\n\r\n", StringComparison.Ordinal)) continue;

            foreach (string line in text.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                {
                    contentLength = int.Parse(line.Substring("Content-Length:".Length).Trim());
                }
            }
            break;
        }

        byte[] body = new byte[contentLength];
        int read = 0;
        while (read < contentLength)
        {
            int n = stdout.Read(body, read, contentLength - read);
            if (n <= 0) throw new EndOfStreamException("short body");
            read += n;
        }
        return JsonDocument.Parse(Encoding.UTF8.GetString(body)).RootElement.Clone();
    }
}
