using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using TerraformValidation.Api.Realtime;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: vscode-grade-editor, Property 2: Terminal Relay Byte Integrity
///
/// For any stream of input byte frames written by the terminal and any stream of output chunks
/// produced by the PTY session, the bytes delivered to the PTY equal the client input bytes in
/// order, and the bytes delivered to the terminal equal the PTY output bytes in order — no loss,
/// merge, reordering, or transformation by the relay.
///
/// Component under test: <see cref="TerminalBridge.RelayAsync"/>, the internal bidirectional relay
/// seam that powers <c>GET /api/v1/workspaces/{id}/terminal</c>. It is exercised against a fake
/// <see cref="WebSocket"/> (the browser client side) and a fake <see cref="IPtySession"/> loopback
/// (the shell side), so the raw bytes crossing each boundary can be compared exactly.
///
/// The terminal wire protocol is asymmetric, so each direction is validated on its own terms:
///   * client → server is JSON control frames <c>{"type":"input","data":"..."}</c>; the relay
///     decodes each frame and forwards the UTF-8 bytes of <c>data</c> to the PTY. The property
///     asserts the concatenation of decoded <c>data</c> bytes reaches the PTY verbatim and in order.
///   * server → client is raw PTY output streamed back as binary frames with no transformation.
///     The property asserts the concatenation of PTY output chunks reaches the client verbatim and
///     in order.
///
/// Generators cover empty frames/chunks, small payloads, multi-byte UTF-8 text, control/line-edit
/// characters, and payloads larger than the relay's 16 KiB receive buffer (which forces multi-read
/// message reassembly on the input path and multiple binary sends on the output path).
///
/// Validates: Requirements 3.4, 3.5
/// </summary>
public class TerminalRelayByteIntegrityPropertyTests
{
    /// <summary>
    /// Character pool for generated <c>input</c> payloads. Includes ASCII, whitespace, newline /
    /// carriage-return / backspace / DEL (line editing), shell metacharacters, JSON-sensitive
    /// characters (<c>"</c>, <c>\</c>), and multi-byte BMP code points (2- and 3-byte UTF-8) to
    /// exercise byte-order preservation. No lone surrogates, so every string round-trips through
    /// JSON + UTF-8 exactly.
    /// </summary>
    private static readonly char[] CharPool =
    {
        'a', 'b', 'z', 'A', 'Z', '0', '9', ' ', '\t', '\n', '\r', '\b', '\u007f',
        ';', '|', '&', '"', '\\', '{', '}', '/', '\'', 'é', '™', '日', '\u0007',
    };

    private static readonly Gen<char> CharGen = Gen.Elements(CharPool);
    private static readonly Gen<byte> ByteGen = Gen.Choose(0, 255).Select(i => (byte)i);

    /// <summary>Payload sizes chosen to straddle the relay's 16 KiB receive buffer.</summary>
    private static Gen<int> SizeGen() =>
        Gen.Choose(0, 3).SelectMany(bucket => bucket switch
        {
            0 => Gen.Constant(0),              // empty (skipped by the relay, still order-preserving)
            1 => Gen.Choose(1, 60),            // small, single buffer read
            2 => Gen.Choose(200, 2_000),       // medium
            _ => Gen.Choose(17_000, 40_000),   // larger than the 16 KiB buffer -> multi-read
        });

    /// <summary>A single <c>input</c> frame's <c>data</c> string of a boundary-aware size.</summary>
    private static Gen<string> InputDataGen() =>
        SizeGen().SelectMany(n => Gen.ListOf(CharGen, n).Select(chars => new string(chars.ToArray())));

    /// <summary>A stream of 0..8 <c>input</c> frame payloads.</summary>
    private static Gen<string[]> InputFramesGen() =>
        Gen.Choose(0, 8).SelectMany(count =>
            Gen.ListOf(InputDataGen(), count).Select(list => list.ToArray()));

    /// <summary>A single raw PTY output chunk of a boundary-aware size.</summary>
    private static Gen<byte[]> OutputChunkGen() =>
        SizeGen().SelectMany(n => Gen.ListOf(ByteGen, n).Select(list => list.ToArray()));

    /// <summary>A stream of 0..8 raw PTY output chunks.</summary>
    private static Gen<byte[][]> OutputChunksGen() =>
        Gen.Choose(0, 8).SelectMany(count =>
            Gen.ListOf(OutputChunkGen(), count).Select(list => list.ToArray()));

    /// <summary>
    /// Client → PTY integrity: the UTF-8 bytes of every <c>input</c> frame's <c>data</c> field are
    /// delivered to the PTY verbatim and in order, with nothing dropped, merged, reordered, or
    /// altered — regardless of frame count or size.
    /// </summary>
    [Property(MaxTest = 200)]
    public Property RelayAsync_forwards_decoded_input_bytes_to_pty_in_order()
    {
        return Prop.ForAll(Arb.From(InputFramesGen()), frames =>
        {
            var (ptyBytes, _) = RunRelay(frames, Array.Empty<byte[]>());
            var expected = ConcatUtf8(frames);
            return ptyBytes.SequenceEqual(expected);
        });
    }

    /// <summary>
    /// PTY → client integrity: the raw bytes of every PTY output chunk are delivered to the client
    /// verbatim and in order, with nothing dropped, merged, reordered, or altered — regardless of
    /// chunk count or size.
    /// </summary>
    [Property(MaxTest = 200)]
    public Property RelayAsync_streams_pty_output_bytes_to_client_verbatim()
    {
        return Prop.ForAll(Arb.From(OutputChunksGen()), chunks =>
        {
            var (_, clientBytes) = RunRelay(Array.Empty<string>(), chunks);
            var expected = Concat(chunks);
            return clientBytes.SequenceEqual(expected);
        });
    }

    /// <summary>
    /// Bidirectional integrity: with both directions active at once, client input bytes reach the
    /// PTY exactly and PTY output bytes reach the client exactly — the two streams are preserved
    /// independently, with no cross-contamination between directions.
    /// </summary>
    [Property(MaxTest = 200)]
    public Property RelayAsync_preserves_both_directions_independently()
    {
        var pairGen = InputFramesGen().SelectMany(frames =>
            OutputChunksGen().Select(chunks => (frames, chunks)));

        return Prop.ForAll(Arb.From(pairGen), pair =>
        {
            var (frames, chunks) = pair;
            var (ptyBytes, clientBytes) = RunRelay(frames, chunks);

            return ptyBytes.SequenceEqual(ConcatUtf8(frames))
                && clientBytes.SequenceEqual(Concat(chunks));
        });
    }

    /// <summary>
    /// Drives <see cref="TerminalBridge.RelayAsync"/> with the given client input frames and PTY
    /// output chunks, returning the bytes actually delivered to the PTY (client → server) and the
    /// bytes actually delivered to the client (server → client).
    /// </summary>
    private static (byte[] PtyBytes, byte[] ClientBytes) RunRelay(string[] inputFrames, byte[][] outputChunks)
    {
        // Coordinates a clean, race-free shutdown: the fake PTY signals when every output chunk has
        // been streamed; only then does the fake client emit its Close frame. This guarantees both
        // directions have fully drained before RelayAsync tears down the surviving pump.
        var outputDrained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var session = new LoopbackPtySession(outputChunks, outputDrained);
        using var socket = new FakeClientWebSocket(BuildInputMessages(inputFrames), outputDrained);

        var relay = TerminalBridge.RelayAsync(socket, session, _ => Task.CompletedTask, CancellationToken.None);

        // Deterministic teardown; the timeout only guards against a regression that hangs the relay.
        if (!relay.Wait(TimeSpan.FromSeconds(30)))
            throw new TimeoutException("TerminalBridge.RelayAsync did not complete.");

        return (session.WrittenBytes, socket.SentBytes);
    }

    /// <summary>Serializes each input payload into its on-the-wire JSON control-frame bytes.</summary>
    private static byte[][] BuildInputMessages(string[] frames) =>
        frames.Select(data => JsonSerializer.SerializeToUtf8Bytes(new { type = "input", data })).ToArray();

    private static byte[] ConcatUtf8(string[] frames) =>
        Concat(frames.Select(f => Encoding.UTF8.GetBytes(f)).ToArray());

    private static byte[] Concat(byte[][] parts)
    {
        using var ms = new MemoryStream();
        foreach (var part in parts)
            ms.Write(part, 0, part.Length);
        return ms.ToArray();
    }

    /// <summary>
    /// A fake browser-side <see cref="WebSocket"/>. Reads surface a queue of complete text messages
    /// (each byte-buffer is delivered across as many <c>ReceiveAsync</c> calls as the caller's buffer
    /// requires, mirroring how a real socket fragments a large message); once the queue is empty it
    /// waits for the PTY output to drain and then reports a Close frame. Writes (the relay's binary
    /// output frames) are captured verbatim for inspection.
    /// </summary>
    private sealed class FakeClientWebSocket : WebSocket
    {
        private readonly Queue<byte[]> _incoming;
        private readonly Task _outputDrained;
        private readonly MemoryStream _sent = new();
        private int _offset;

        public FakeClientWebSocket(IEnumerable<byte[]> incoming, TaskCompletionSource outputDrained)
        {
            _incoming = new Queue<byte[]>(incoming);
            _outputDrained = outputDrained.Task;
        }

        public byte[] SentBytes => _sent.ToArray();

        public override WebSocketState State => WebSocketState.Open;
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override string? SubProtocol => null;

        // The client → PTY pump uses the ArraySegment overload (it assigns to a
        // WebSocketReceiveResult); WebSocketStream uses the Memory overload. Both share one core.
        private async Task<(int Count, WebSocketMessageType Type, bool EndOfMessage)> ReceiveCoreAsync(
            Memory<byte> buffer, CancellationToken ct)
        {
            if (_incoming.Count > 0)
            {
                var current = _incoming.Peek();
                int remaining = current.Length - _offset;
                int n = Math.Min(buffer.Length, remaining);
                current.AsSpan(_offset, n).CopyTo(buffer.Span);
                _offset += n;

                bool endOfMessage = _offset >= current.Length;
                if (endOfMessage)
                {
                    _incoming.Dequeue();
                    _offset = 0;
                }

                return (n, WebSocketMessageType.Text, endOfMessage);
            }

            // No more client input: wait until all PTY output has been delivered, then close.
            await _outputDrained.WaitAsync(ct).ConfigureAwait(false);
            return (0, WebSocketMessageType.Close, true);
        }

        public override async ValueTask<ValueWebSocketReceiveResult> ReceiveAsync(
            Memory<byte> buffer, CancellationToken cancellationToken)
        {
            var (count, type, endOfMessage) = await ReceiveCoreAsync(buffer, cancellationToken).ConfigureAwait(false);
            return new ValueWebSocketReceiveResult(count, type, endOfMessage);
        }

        public override async Task<WebSocketReceiveResult> ReceiveAsync(
            ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            var (count, type, endOfMessage) = await ReceiveCoreAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            return new WebSocketReceiveResult(count, type, endOfMessage);
        }

        public override ValueTask SendAsync(
            ReadOnlyMemory<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            _sent.Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override Task SendAsync(
            ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            _sent.Write(buffer.Array!, buffer.Offset, buffer.Count);
            return Task.CompletedTask;
        }

        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public override void Abort() { }
        public override void Dispose() => _sent.Dispose();
    }

    /// <summary>
    /// A fake <see cref="IPtySession"/> loopback. <see cref="WriteAsync"/> captures the bytes the
    /// relay forwards to the shell; <see cref="ReadAllAsync"/> yields the scripted output chunks,
    /// then signals completion and parks until cancelled so the output pump never finishes ahead of
    /// the input pump (keeping the bidirectional test deterministic).
    /// </summary>
    private sealed class LoopbackPtySession : IPtySession, IDisposable
    {
        private readonly byte[][] _outputChunks;
        private readonly TaskCompletionSource _outputDrained;
        private readonly MemoryStream _written = new();

        public LoopbackPtySession(byte[][] outputChunks, TaskCompletionSource outputDrained)
        {
            _outputChunks = outputChunks;
            _outputDrained = outputDrained;
        }

        public byte[] WrittenBytes => _written.ToArray();

        public Guid SessionId { get; } = Guid.NewGuid();

        public event EventHandler? Exited;

        public ValueTask WriteAsync(ReadOnlyMemory<byte> input, CancellationToken ct)
        {
            _written.Write(input.Span);
            return ValueTask.CompletedTask;
        }

        public void Resize(int cols, int rows) { }

        public async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadAllAsync([EnumeratorCancellation] CancellationToken ct)
        {
            foreach (var chunk in _outputChunks)
            {
                ct.ThrowIfCancellationRequested();
                yield return chunk;
            }

            // All output emitted: release the client's Close, then wait to be torn down so this
            // pump does not complete first and cancel the input pump prematurely.
            _outputDrained.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }

        public void Dispose()
        {
            _outputDrained.TrySetResult();
            _written.Dispose();
            Exited?.Invoke(this, EventArgs.Empty);
        }
    }
}
