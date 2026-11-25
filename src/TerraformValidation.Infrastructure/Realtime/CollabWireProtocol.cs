using TerraformValidation.Application.DTOs;

namespace TerraformValidation.Infrastructure.Realtime;

/// <summary>
/// Pure, dependency-free codec for the bytes carried on a Design's Redis pub/sub channel. Every
/// realtime message is framed as a compact binary envelope so a single channel can multiplex CRDT
/// ops, presence updates, and leaves while letting subscribers suppress echoing their own frames.
///
/// <para>Wire layout (big-endian where applicable):</para>
/// <list type="bullet">
///   <item><description>byte 0: <see cref="CollabFrameKind"/> discriminator.</description></item>
///   <item><description>bytes 1–16: the sender's <see cref="Guid"/> (16 bytes).</description></item>
///   <item><description>bytes 17+: the payload (raw CRDT bytes, UTF-8 presence JSON, or empty).</description></item>
/// </list>
///
/// <para>
/// Kept free of any Redis/socket dependency so the framing is unit-testable in isolation and shared
/// by both the publish and subscribe paths of <c>CollaborationService</c>.
/// </para>
/// </summary>
public static class CollabWireProtocol
{
    /// <summary>The fixed header size: one discriminator byte plus a 16-byte sender guid.</summary>
    public const int HeaderSize = 1 + 16;

    /// <summary>Serializes a frame to its on-channel byte envelope.</summary>
    public static byte[] Encode(CollabFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);

        var payload = frame.Payload ?? Array.Empty<byte>();
        var buffer = new byte[HeaderSize + payload.Length];
        buffer[0] = (byte)frame.Kind;

        if (!frame.SenderUserId.TryWriteBytes(buffer.AsSpan(1, 16)))
            throw new InvalidOperationException("Failed to encode collaboration frame sender id.");

        payload.CopyTo(buffer.AsSpan(HeaderSize));
        return buffer;
    }

    /// <summary>
    /// Parses an on-channel byte envelope back into a frame. Returns <c>false</c> for a buffer that
    /// is too short or carries an unknown discriminator, so a malformed message is ignored rather
    /// than throwing on the relay hot path.
    /// </summary>
    public static bool TryDecode(ReadOnlySpan<byte> buffer, out CollabFrame frame)
    {
        frame = null!;
        if (buffer.Length < HeaderSize)
            return false;

        var kindByte = buffer[0];
        if (!Enum.IsDefined(typeof(CollabFrameKind), (int)kindByte))
            return false;

        var sender = new Guid(buffer.Slice(1, 16));
        var payload = buffer.Slice(HeaderSize).ToArray();
        frame = new CollabFrame((CollabFrameKind)kindByte, sender, payload);
        return true;
    }
}
