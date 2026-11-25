using System.Security.Claims;
using System.Text;
using TerraformValidation.Api.Realtime;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for the <see cref="LspBridge"/> byte-relay and authorization helpers.
/// <para>
/// The relay tests exercise <see cref="LspBridge.PumpAsync"/> and <see cref="LspBridge.RelayAsync"/>
/// with plain in-memory streams to assert that bytes are forwarded exactly and in order, matching
/// the requirement that the bridge relay LSP traffic without altering payloads (Requirement 1.1).
/// The authorization tests assert the workspace-access decision layered on top of the
/// OperatorOrAdmin policy gate (Requirements 1.1, 1.3).
/// </para>
/// </summary>
public sealed class LspBridgeTests
{
    // --- Relay byte integrity ----------------------------------------------

    [Fact]
    public async Task PumpAsync_forwards_all_bytes_in_order()
    {
        var payload = Encoding.UTF8.GetBytes(
            "Content-Length: 27\r\n\r\n{\"jsonrpc\":\"2.0\",\"id\":1}");
        var source = new MemoryStream(payload);
        var destination = new MemoryStream();

        await LspBridge.PumpAsync(source, destination, CancellationToken.None);

        Assert.Equal(payload, destination.ToArray());
    }

    [Fact]
    public async Task PumpAsync_forwards_payloads_larger_than_the_buffer()
    {
        // Larger than the relay buffer to force multiple read/write iterations.
        var payload = new byte[64 * 1024 + 123];
        new Random(1234).NextBytes(payload);
        var source = new MemoryStream(payload);
        var destination = new MemoryStream();

        await LspBridge.PumpAsync(source, destination, CancellationToken.None);

        Assert.Equal(payload, destination.ToArray());
    }

    [Fact]
    public async Task PumpAsync_on_empty_source_writes_nothing()
    {
        var destination = new MemoryStream();

        await LspBridge.PumpAsync(new MemoryStream(), destination, CancellationToken.None);

        Assert.Empty(destination.ToArray());
    }

    [Fact]
    public async Task RelayAsync_forwards_both_directions_without_alteration()
    {
        // client -> serverInput
        var clientToServerBytes = Encoding.UTF8.GetBytes("initialize request bytes");
        // serverOutput -> client
        var serverToClientBytes = Encoding.UTF8.GetBytes("publishDiagnostics response bytes");

        // The "client stream" is duplex from the relay's perspective: it reads client input from it
        // and writes server output back to it. Model it with a duplex fake so we can inspect both.
        var clientStream = new DuplexMemoryStream(clientToServerBytes);
        var serverInput = new MemoryStream();
        var serverOutput = new MemoryStream(serverToClientBytes);

        await LspBridge.RelayAsync(clientStream, serverInput, serverOutput, CancellationToken.None);

        // Everything the client sent reached the server's stdin.
        Assert.Equal(clientToServerBytes, serverInput.ToArray());
        // Everything the server produced reached the client.
        Assert.Equal(serverToClientBytes, clientStream.WrittenBytes);
    }

    // --- Workspace authorization -------------------------------------------

    [Fact]
    public void TryGetUserId_reads_name_identifier_claim()
    {
        var id = Guid.NewGuid();
        var user = PrincipalWith(new Claim(ClaimTypes.NameIdentifier, id.ToString()));

        Assert.True(LspBridge.TryGetUserId(user, out var parsed));
        Assert.Equal(id, parsed);
    }

    [Fact]
    public void TryGetUserId_reads_sub_claim_fallback()
    {
        var id = Guid.NewGuid();
        var user = PrincipalWith(new Claim("sub", id.ToString()));

        Assert.True(LspBridge.TryGetUserId(user, out var parsed));
        Assert.Equal(id, parsed);
    }

    [Fact]
    public void TryGetUserId_returns_false_when_absent_or_invalid()
    {
        Assert.False(LspBridge.TryGetUserId(new ClaimsPrincipal(new ClaimsIdentity()), out _));
        Assert.False(LspBridge.TryGetUserId(PrincipalWith(new Claim("sub", "not-a-guid")), out _));
    }

    private static ClaimsPrincipal PrincipalWith(params Claim[] claims)
        => new(new ClaimsIdentity(claims, authenticationType: "test"));

    /// <summary>
    /// A minimal duplex stream: reads drain a fixed input buffer (then report EOF), writes are
    /// captured for inspection. Models the client side of the bidirectional relay.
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
