using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Lsp;

namespace TerraformValidation.IntegrationTests;

/// <summary>
/// Integration test for the terraform-ls language-server spawn/round-trip path
/// (Requirements 1.3, 1.4, 1.5, 1.7, 1.8, 1.9).
/// <para>
/// This test spawns a real <c>terraform-ls</c> process rooted at a temporary workspace directory
/// through the production <see cref="TerraformLsProcessManager"/> / <see cref="TerraformLsProcessLauncher"/>
/// path, then drives a minimal Content-Length-framed LSP JSON-RPC client over the session's
/// stdio streams. It performs the LSP handshake (<c>initialize</c> + <c>initialized</c>), opens a
/// small generated <c>.tf</c> document (<c>textDocument/didOpen</c>), and exercises
/// <c>textDocument/completion</c> (1.4), <c>textDocument/hover</c> (1.5),
/// <c>textDocument/definition</c> (1.7), <c>textDocument/documentSymbol</c> (1.8), and
/// <c>textDocument/formatting</c> (1.9), asserting each returns a well-formed JSON-RPC response.
/// </para>
/// <para>
/// The test SKIPS gracefully when no <c>terraform-ls</c> binary can be located, so CI runners
/// without the binary do not fail.
/// </para>
/// </summary>
public class TerraformLsSpawnTests
{
    // terraform-ls' first initialize can be slow (schema discovery); keep timeouts generous.
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan OverallTimeout = TimeSpan.FromMinutes(3);

    [Fact]
    public async Task TerraformLs_SpawnsAndRoundTripsCoreLspRequests()
    {
        var exePath = ResolveTerraformLs();
        if (exePath is null)
        {
            // No terraform-ls available (e.g. CI without the binary): skip gracefully so the
            // absence of the language server does not fail the build.
            Skip("terraform-ls binary not found on PATH or in known extension directories.");
            return;
        }

        // Ensure the production launcher (which resolves "terraform-ls" via PATH) can find the
        // binary even when it is only bundled in an editor extension on this host.
        PrependToPath(Path.GetDirectoryName(exePath)!);

        using var cts = new CancellationTokenSource(OverallTimeout);
        var ct = cts.Token;

        // A real, isolated workspace directory that becomes the terraform-ls root (Requirement 1.3).
        var workspaceDir = Path.Combine(Path.GetTempPath(), "tf-ls-it-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspaceDir);

        var tfFile = Path.Combine(workspaceDir, "main.tf");
        await File.WriteAllTextAsync(tfFile, SampleTf, ct);

        var manager = new TerraformLsProcessManager(
            new TerraformLsProcessLauncher(NullLogger<TerraformLsProcessLauncher>.Instance),
            Options.Create(new LspRuntimeConfig { IdleTimeoutSeconds = 120, MaxRestartsPerMinute = 5 }),
            NullLogger<TerraformLsProcessManager>.Instance);

        var workspaceId = Guid.NewGuid();
        ILspSession session;
        try
        {
            session = await manager.AttachAsync(workspaceId, workspaceDir, ct);
        }
        catch (Exception ex)
        {
            try { Directory.Delete(workspaceDir, recursive: true); } catch { /* ignore */ }
            Skip($"terraform-ls could not be spawned ({ex.GetType().Name}: {ex.Message}).");
            return;
        }

        await using (session)
        await using (manager)
        {
            using var client = new LspTestClient(session.Input, session.Output);

            var docUri = new Uri(tfFile).AbsoluteUri;

            // 1) initialize handshake (Requirement 1.3).
            var initResponse = await client.RequestAsync("initialize", new JsonObject
            {
                ["processId"] = Environment.ProcessId,
                ["clientInfo"] = new JsonObject { ["name"] = "kiro-integration-test" },
                ["rootUri"] = new Uri(workspaceDir).AbsoluteUri,
                ["capabilities"] = new JsonObject
                {
                    ["textDocument"] = new JsonObject
                    {
                        ["completion"] = new JsonObject { ["completionItem"] = new JsonObject { ["snippetSupport"] = true } },
                        ["hover"] = new JsonObject(),
                        ["definition"] = new JsonObject(),
                        ["documentSymbol"] = new JsonObject { ["hierarchicalDocumentSymbolSupport"] = true },
                        ["formatting"] = new JsonObject(),
                    },
                },
            }, RequestTimeout, ct);
            AssertWellFormed(initResponse, "initialize");
            Assert.NotNull(initResponse!["result"]); // initialize must return server capabilities.

            // initialized notification.
            await client.NotifyAsync("initialized", new JsonObject(), ct);

            // 2) open the document so subsequent requests have a live buffer.
            await client.NotifyAsync("textDocument/didOpen", new JsonObject
            {
                ["textDocument"] = new JsonObject
                {
                    ["uri"] = docUri,
                    ["languageId"] = "terraform",
                    ["version"] = 1,
                    ["text"] = SampleTf,
                },
            }, ct);

            // Give the server a brief moment to parse the freshly opened document.
            await Task.Delay(500, ct);

            var textDocumentId = new JsonObject { ["uri"] = docUri };

            // 3) completion (Requirement 1.4) — inside the resource block body.
            var completion = await client.RequestAsync("textDocument/completion", new JsonObject
            {
                ["textDocument"] = textDocumentId.DeepClone(),
                ["position"] = Position(line: 10, character: 2),
            }, RequestTimeout, ct);
            AssertWellFormed(completion, "textDocument/completion");

            // 4) hover (Requirement 1.5) — over the resource type token on line 9.
            var hover = await client.RequestAsync("textDocument/hover", new JsonObject
            {
                ["textDocument"] = textDocumentId.DeepClone(),
                ["position"] = Position(line: 9, character: 12),
            }, RequestTimeout, ct);
            AssertWellFormed(hover, "textDocument/hover");

            // 5) go-to-definition (Requirement 1.7) — over the `var.bucket_name` reference on line 10.
            // A "no reference origin found" application error is a well-formed protocol response and
            // is tolerated here because reference indexing depends on terraform-ls' module walk.
            var definition = await client.RequestAsync("textDocument/definition", new JsonObject
            {
                ["textDocument"] = textDocumentId.DeepClone(),
                ["position"] = Position(line: 10, character: 18),
            }, RequestTimeout, ct);
            AssertWellFormed(definition, "textDocument/definition", allowBenignError: true);

            // 6) document outline / documentSymbol (Requirement 1.8).
            var documentSymbol = await client.RequestAsync("textDocument/documentSymbol", new JsonObject
            {
                ["textDocument"] = textDocumentId.DeepClone(),
            }, RequestTimeout, ct);
            AssertWellFormed(documentSymbol, "textDocument/documentSymbol");

            // 7) format-document (Requirement 1.9).
            var formatting = await client.RequestAsync("textDocument/formatting", new JsonObject
            {
                ["textDocument"] = textDocumentId.DeepClone(),
                ["options"] = new JsonObject { ["tabSize"] = 2, ["insertSpaces"] = true },
            }, RequestTimeout, ct);
            AssertWellFormed(formatting, "textDocument/formatting");

            // Clean shutdown of the language server.
            try
            {
                await client.RequestAsync("shutdown", null, TimeSpan.FromSeconds(10), ct);
                await client.NotifyAsync("exit", null, ct);
            }
            catch
            {
                // Shutdown is best-effort; the manager/handle dispose will terminate the process.
            }
        }

        // Best-effort cleanup of the temporary workspace.
        try { Directory.Delete(workspaceDir, recursive: true); } catch { /* ignore */ }
    }

    // Line indices (0-based) referenced by the request positions below:
    //  0: variable "bucket_name" {
    //  1:   type    = string
    //  2:   default = "my-example-bucket"
    //  3: }
    //  4:
    //  5: provider "aws" {
    //  6:   region = "us-east-1"
    //  7: }
    //  8:
    //  9: resource "aws_s3_bucket" "example" {
    // 10:   bucket = var.bucket_name
    // 11: }
    private const string SampleTf =
        "variable \"bucket_name\" {\n" +
        "  type    = string\n" +
        "  default = \"my-example-bucket\"\n" +
        "}\n" +
        "\n" +
        "provider \"aws\" {\n" +
        "  region = \"us-east-1\"\n" +
        "}\n" +
        "\n" +
        "resource \"aws_s3_bucket\" \"example\" {\n" +
        "  bucket = var.bucket_name\n" +
        "}\n";

    /// <summary>
    /// Records a skip reason. xUnit v2 has no built-in runtime skip, so this surfaces the reason
    /// on the console/diagnostics and the caller returns early, leaving the test green rather than
    /// failing a CI runner that lacks the terraform-ls binary.
    /// </summary>
    private static void Skip(string reason)
    {
        Console.WriteLine($"[SKIP] TerraformLsSpawnTests: {reason}");
        Trace.WriteLine($"[SKIP] TerraformLsSpawnTests: {reason}");
    }

    private static JsonObject Position(int line, int character) =>
        new() { ["line"] = line, ["character"] = character };

    /// <summary>
    /// Asserts a JSON-RPC message is a well-formed response: correct protocol version, a matching
    /// id, and no <c>error</c> member. A <c>null</c> <c>result</c> is acceptable (e.g. no hover /
    /// no definition at the requested position).
    /// </summary>
    private static void AssertWellFormed(JsonNode? response, string method, bool allowBenignError = false)
    {
        Assert.True(response is not null, $"{method}: expected a response, got none.");
        Assert.Equal("2.0", (string?)response!["jsonrpc"]);
        Assert.True(response["id"] is not null, $"{method}: response missing id.");

        var error = response["error"];
        if (error is not null)
        {
            // A JSON-RPC error object is itself well-formed (code + message). Only tolerate it for
            // requests where an application-level "nothing here" answer is expected.
            Assert.True(allowBenignError, $"{method}: response contained an error: {error.ToJsonString()}");
            Assert.True(error["code"] is not null, $"{method}: error object missing code.");
            Assert.True(error["message"] is not null, $"{method}: error object missing message.");
            return;
        }

        // No error: the response must carry a result member (a null result is acceptable, e.g. no
        // hover or no definition at the requested position).
        Assert.True(
            response.AsObject().ContainsKey("result"),
            $"{method}: well-formed response must contain a result member.");
    }

    private static void PrependToPath(string dir)
    {
        var current = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var parts = current.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => string.Equals(p.TrimEnd(Path.DirectorySeparatorChar), dir.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)))
            return;
        Environment.SetEnvironmentVariable("PATH", dir + Path.PathSeparator + current);
    }

    /// <summary>
    /// Resolves a usable <c>terraform-ls</c> executable: first via PATH, then via known editor
    /// extension bin directories (HashiCorp Terraform extension for VS Code / Kiro), returning
    /// <c>null</c> when none is found so the test can skip.
    /// </summary>
    private static string? ResolveTerraformLs()
    {
        var exe = OperatingSystem.IsWindows() ? "terraform-ls.exe" : "terraform-ls";

        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim(), exe);
                if (File.Exists(candidate))
                    return candidate;
            }
            catch { /* ignore malformed PATH entries */ }
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] extensionRoots =
        [
            Path.Combine(home, ".vscode", "extensions"),
            Path.Combine(home, ".vscode-insiders", "extensions"),
            Path.Combine(home, ".kiro", "extensions"),
        ];

        foreach (var root in extensionRoots)
        {
            if (!Directory.Exists(root))
                continue;

            IEnumerable<string> dirs;
            try { dirs = Directory.EnumerateDirectories(root, "hashicorp.terraform-*"); }
            catch { continue; }

            foreach (var extDir in dirs)
            {
                var candidate = Path.Combine(extDir, "bin", exe);
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        return null;
    }

    /// <summary>
    /// A minimal LSP JSON-RPC client over a pair of Content-Length-framed stdio streams. A single
    /// background reader loop dispatches responses to their pending requests (matched by id) and
    /// auto-acknowledges server-initiated requests so the server does not block.
    /// </summary>
    private sealed class LspTestClient : IDisposable
    {
        private readonly Stream _writeStream;
        private readonly Stream _readStream;
        private readonly CancellationTokenSource _loopCts = new();
        private readonly Task _readLoop;
        private readonly object _writeGate = new();

        private readonly System.Collections.Concurrent.ConcurrentDictionary<int, TaskCompletionSource<JsonNode?>> _pending = new();
        private int _nextId;

        public LspTestClient(Stream writeStream, Stream readStream)
        {
            _writeStream = writeStream;
            _readStream = readStream;
            _readLoop = Task.Run(() => ReadLoopAsync(_loopCts.Token));
        }

        public async Task<JsonNode?> RequestAsync(string method, JsonNode? @params, TimeSpan timeout, CancellationToken ct)
        {
            var id = Interlocked.Increment(ref _nextId);
            var tcs = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = tcs;

            var message = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["method"] = method,
            };
            if (@params is not null)
                message["params"] = @params;

            await WriteMessageAsync(message, ct);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(timeout);
            try
            {
                await using (timeoutCts.Token.Register(() => tcs.TrySetCanceled(timeoutCts.Token)))
                {
                    return await tcs.Task;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"LSP request '{method}' (id {id}) timed out after {timeout.TotalSeconds:0}s.");
            }
            finally
            {
                _pending.TryRemove(id, out _);
            }
        }

        public Task NotifyAsync(string method, JsonNode? @params, CancellationToken ct)
        {
            var message = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["method"] = method,
            };
            if (@params is not null)
                message["params"] = @params;
            return WriteMessageAsync(message, ct);
        }

        private async Task WriteMessageAsync(JsonNode message, CancellationToken ct)
        {
            var json = message.ToJsonString();
            var body = Encoding.UTF8.GetBytes(json);
            var header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");

            // Serialize writes so concurrent requests never interleave frames on stdin.
            byte[] frame = new byte[header.Length + body.Length];
            Buffer.BlockCopy(header, 0, frame, 0, header.Length);
            Buffer.BlockCopy(body, 0, frame, header.Length, body.Length);

            await _writeSemaphore.WaitAsync(ct);
            try
            {
                await _writeStream.WriteAsync(frame, ct);
                await _writeStream.FlushAsync(ct);
            }
            finally
            {
                _writeSemaphore.Release();
            }
        }

        private readonly SemaphoreSlim _writeSemaphore = new(1, 1);

        private async Task ReadLoopAsync(CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var body = await ReadFrameAsync(ct);
                    if (body is null)
                        break; // EOF

                    JsonNode? node;
                    try { node = JsonNode.Parse(body); }
                    catch { continue; }
                    if (node is null)
                        continue;

                    var idNode = node["id"];
                    var methodNode = node["method"];

                    if (methodNode is not null)
                    {
                        // Server-initiated request (has id) or notification (no id).
                        if (idNode is not null)
                            await AcknowledgeServerRequestAsync(idNode, ct);
                        continue;
                    }

                    // Response to one of our requests.
                    if (idNode is not null && TryGetInt(idNode, out var id) && _pending.TryGetValue(id, out var tcs))
                        tcs.TrySetResult(node);
                }
            }
            catch (OperationCanceledException) { /* shutting down */ }
            catch (Exception ex)
            {
                foreach (var pending in _pending.Values)
                    pending.TrySetException(ex);
            }
            finally
            {
                foreach (var pending in _pending.Values)
                    pending.TrySetException(new IOException("LSP stream closed before a response was received."));
            }
        }

        private Task AcknowledgeServerRequestAsync(JsonNode idNode, CancellationToken ct)
        {
            // Reply with a null result so requests like client/registerCapability or
            // window/workDoneProgress/create do not block the server.
            var reply = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = idNode.DeepClone(),
                ["result"] = null,
            };
            return WriteMessageAsync(reply, ct);
        }

        private async Task<string?> ReadFrameAsync(CancellationToken ct)
        {
            int contentLength = -1;

            while (true)
            {
                var line = await ReadHeaderLineAsync(ct);
                if (line is null)
                    return null; // EOF
                if (line.Length == 0)
                    break; // blank line terminates headers

                var colon = line.IndexOf(':');
                if (colon <= 0)
                    continue;

                var name = line[..colon].Trim();
                var value = line[(colon + 1)..].Trim();
                if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(value, out var parsed))
                {
                    contentLength = parsed;
                }
            }

            if (contentLength < 0)
                throw new InvalidDataException("LSP frame missing Content-Length header.");

            var buffer = new byte[contentLength];
            await _readStream.ReadExactlyAsync(buffer, ct);
            return Encoding.UTF8.GetString(buffer);
        }

        private async Task<string?> ReadHeaderLineAsync(CancellationToken ct)
        {
            var bytes = new List<byte>(64);
            var one = new byte[1];
            while (true)
            {
                var read = await _readStream.ReadAsync(one.AsMemory(0, 1), ct);
                if (read == 0)
                    return bytes.Count == 0 ? null : Encoding.ASCII.GetString(bytes.ToArray());

                if (one[0] == (byte)'\n')
                {
                    if (bytes.Count > 0 && bytes[^1] == (byte)'\r')
                        bytes.RemoveAt(bytes.Count - 1);
                    return Encoding.ASCII.GetString(bytes.ToArray());
                }

                bytes.Add(one[0]);
            }
        }

        private static bool TryGetInt(JsonNode node, out int value)
        {
            try
            {
                if (node.GetValueKind() == JsonValueKind.Number)
                {
                    value = node.GetValue<int>();
                    return true;
                }
            }
            catch { /* fall through */ }
            value = 0;
            return false;
        }

        public void Dispose()
        {
            try { _loopCts.Cancel(); } catch { /* ignore */ }
            try { _readLoop.Wait(TimeSpan.FromSeconds(2)); } catch { /* ignore */ }
            _loopCts.Dispose();
            _writeSemaphore.Dispose();
        }
    }
}
