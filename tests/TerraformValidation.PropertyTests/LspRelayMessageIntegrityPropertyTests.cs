using System.Text;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using TerraformValidation.Api.Realtime;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: vscode-grade-editor, Property 1: LSP Relay Message Integrity
///
/// For any sequence of LSP JSON-RPC messages sent through the LspBridge in either direction, the
/// bytes emitted on the opposite side SHALL be identical in content and preserved in order, with
/// nothing dropped, reordered, merged, or altered by the relay framing layer.
///
/// Component under test: <see cref="LspBridge.PumpAsync"/> (one direction) and
/// <see cref="LspBridge.RelayAsync"/> (bidirectional). Both are exercised with in-memory streams
/// (a duplex fake for the client side) so the raw bytes on each side can be compared exactly.
/// Generators cover arbitrary random byte sequences and realistic Content-Length-framed LSP
/// message streams of varying sizes, including empty payloads and payloads larger than the
/// relay's 16 KiB copy buffer (which forces multiple read/write iterations).
///
/// Validates: Requirements 1.1
/// </summary>
public class LspRelayMessageIntegrityPropertyTests
{
    // A single random byte, spanning the whole 0..255 range.
    private static readonly Gen<byte> ByteGen = Gen.Choose(0, 255).Select(i => (byte)i);

    /// <summary>
    /// Payload sizes chosen to straddle the relay's copy buffer (16 KiB): empty, small,
    /// buffer-boundary, and well beyond the buffer (multiple iterations).
    /// </summary>
    private static Gen<int> SizeGen() =>
        Gen.Choose(0, 3).SelectMany(bucket => bucket switch
        {
            0 => Gen.Constant(0),                 // empty
            1 => Gen.Choose(1, 2_000),            // small, single buffer read
            2 => Gen.Choose(15_000, 20_000),      // straddles the 16 KiB buffer
            _ => Gen.Choose(40_000, 90_000),      // several buffer iterations
        });

    /// <summary>Arbitrary random byte sequence of a boundary-aware size.</summary>
    private static Gen<byte[]> RandomBytesGen() =>
        SizeGen().SelectMany(n => Gen.ListOf(ByteGen, n).Select(list => list.ToArray()));

    /// <summary>
    /// A single realistic Content-Length-framed LSP message body of a chosen size, including the
    /// empty body and bodies larger than the copy buffer.
    /// </summary>
    private static Gen<byte[]> LspBodyGen() =>
        Gen.Choose(0, 2).SelectMany(bucket => bucket switch
        {
            0 => Gen.Constant(0),
            1 => Gen.Choose(2, 800),
            _ => Gen.Choose(16_000, 45_000),
        }).Select(BuildJsonRpcBody);

    /// <summary>
    /// A stream of 0..6 back-to-back Content-Length-framed LSP messages, mimicking what
    /// terraform-ls / monaco-languageclient send over stdio.
    /// </summary>
    private static Gen<byte[]> LspFramedSequenceGen() =>
        Gen.Choose(0, 6).SelectMany(count =>
            Gen.ListOf(LspBodyGen(), count).Select(bodies => FrameAll(bodies)));

    /// <summary>Either arbitrary bytes or a realistic framed LSP message stream.</summary>
    private static Gen<byte[]> LspTrafficGen() =>
        Gen.Choose(0, 1).SelectMany(pick => pick == 0 ? RandomBytesGen() : LspFramedSequenceGen());

    /// <summary>
    /// One-directional integrity: every byte read from the source is written to the destination,
    /// in the same order, with nothing dropped, merged, reordered, or altered.
    /// </summary>
    [Property(MaxTest = 200)]
    public Property PumpAsync_emits_source_bytes_exactly()
    {
        return Prop.ForAll(Arb.From(LspTrafficGen()), bytes =>
        {
            var source = new MemoryStream(bytes, writable: false);
            var destination = new MemoryStream();

            LspBridge.PumpAsync(source, destination, CancellationToken.None)
                .GetAwaiter().GetResult();

            return destination.ToArray().SequenceEqual(bytes);
        });
    }

    /// <summary>
    /// Bidirectional integrity: whatever the client sends arrives verbatim at the server's stdin,
    /// and whatever the server emits arrives verbatim at the client — both directions preserved
    /// exactly and independently by the relay.
    /// </summary>
    [Property(MaxTest = 100)]
    public Property RelayAsync_preserves_both_directions_exactly()
    {
        var pairGen = LspTrafficGen().SelectMany(clientToServer =>
            LspTrafficGen().Select(serverToClient => (clientToServer, serverToClient)));

        return Prop.ForAll(Arb.From(pairGen), pair =>
        {
            var (clientToServer, serverToClient) = pair;

            // The client side is duplex: the relay reads client input from it and writes server
            // output back to it. Server stdin/stdout are modeled with plain memory streams.
            var clientStream = new DuplexMemoryStream(clientToServer);
            var serverInput = new MemoryStream();
            var serverOutput = new MemoryStream(serverToClient, writable: false);

            LspBridge.RelayAsync(clientStream, serverInput, serverOutput, CancellationToken.None)
                .GetAwaiter().GetResult();

            return serverInput.ToArray().SequenceEqual(clientToServer)
                && clientStream.WrittenBytes.SequenceEqual(serverToClient);
        });
    }

    /// <summary>Builds a body of roughly <paramref name="size"/> bytes that looks like a JSON-RPC message.</summary>
    private static byte[] BuildJsonRpcBody(int size)
    {
        if (size <= 0)
            return Array.Empty<byte>();

        const string prefix = "{\"jsonrpc\":\"2.0\",\"method\":\"textDocument/didChange\",\"params\":\"";
        const string suffix = "\"}";
        var padLength = Math.Max(0, size - prefix.Length - suffix.Length);
        return Encoding.UTF8.GetBytes(prefix + new string('x', padLength) + suffix);
    }

    /// <summary>Concatenates bodies into a Content-Length-framed byte stream (LSP over stdio).</summary>
    private static byte[] FrameAll(IEnumerable<byte[]> bodies)
    {
        using var ms = new MemoryStream();
        foreach (var body in bodies)
        {
            var header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");
            ms.Write(header, 0, header.Length);
            ms.Write(body, 0, body.Length);
        }

        return ms.ToArray();
    }

    /// <summary>
    /// A minimal duplex stream: reads drain a fixed input buffer (then report EOF); writes are
    /// captured for inspection. Models the client side of the bidirectional relay, matching the
    /// fake used by the LspBridge unit tests.
    /// </summary>
    private sealed class DuplexMemoryStream : Stream
    {
        private readonly MemoryStream _readBuffer;
        private readonly MemoryStream _writeBuffer = new();

        public DuplexMemoryStream(byte[] input) => _readBuffer = new MemoryStream(input);

        public byte[] WrittenBytes => _writeBuffer.ToArray();

        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => _readBuffer.ReadAsync(buffer, cancellationToken);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            => _writeBuffer.WriteAsync(buffer, cancellationToken);

        public override void Flush() { }
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
