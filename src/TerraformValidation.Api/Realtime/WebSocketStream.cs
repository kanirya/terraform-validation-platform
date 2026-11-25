using System.Net.WebSockets;

namespace TerraformValidation.Api.Realtime;

/// <summary>
/// Adapts a <see cref="WebSocket"/> to a byte-oriented <see cref="Stream"/> so that generic
/// stream-copy relays can move raw bytes between a socket and a process's stdio without caring
/// about WebSocket framing.
/// <para>
/// Reads surface received message bytes (a Close frame is reported as end-of-stream, i.e. a read
/// count of <c>0</c>); writes are sent as binary frames. The adapter is intended for a single
/// reader and a single writer running concurrently, which matches the bidirectional relay usage.
/// </para>
/// </summary>
internal sealed class WebSocketStream : Stream
{
    private readonly WebSocket _socket;
    private readonly bool _ownsSocket;

    public WebSocketStream(WebSocket socket, bool ownsSocket = false)
    {
        _socket = socket ?? throw new ArgumentNullException(nameof(socket));
        _ownsSocket = ownsSocket;
    }

    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_socket.State is not (WebSocketState.Open or WebSocketState.CloseSent))
            return 0;

        try
        {
            var result = await _socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
                return 0;
            return result.Count;
        }
        catch (WebSocketException)
        {
            return 0;
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.IsEmpty)
            return;
        await _socket.SendAsync(buffer, WebSocketMessageType.Binary, endOfMessage: true, cancellationToken)
            .ConfigureAwait(false);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Flush() { /* no-op: WebSocket sends are not buffered by this adapter */ }

    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public override int Read(byte[] buffer, int offset, int count)
        => throw new NotSupportedException("Use ReadAsync.");

    public override void Write(byte[] buffer, int offset, int count)
        => throw new NotSupportedException("Use WriteAsync.");

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && _ownsSocket)
            _socket.Dispose();
        base.Dispose(disposing);
    }
}
