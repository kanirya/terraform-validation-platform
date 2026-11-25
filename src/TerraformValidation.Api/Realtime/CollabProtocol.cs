using System.Text.Json;
using TerraformValidation.Application.DTOs;

namespace TerraformValidation.Api.Realtime;

/// <summary>
/// Pure parsing of the <c>CollabBridge</c> client → server control protocol. Text frames from the
/// client are small JSON control messages; binary frames are opaque CRDT updates and never reach
/// this parser. Kept free of any socket dependency so it is unit-testable in isolation, mirroring
/// <see cref="TerminalProtocol"/>.
///
/// <para>Recognized text frames:</para>
/// <list type="bullet">
///   <item><description>
///     <c>{"type":"presence","cursorX":&lt;num&gt;,"cursorY":&lt;num&gt;,"selection":["&lt;guid&gt;",...],"followTarget":"&lt;guid&gt;|null"}</c>
///   </description></item>
///   <item><description><c>{"type":"heartbeat"}</c></description></item>
/// </list>
/// Any other/unknown shape parses as <see cref="CollabClientFrameType.Unknown"/> and is ignored by
/// the bridge.
/// </summary>
internal static class CollabProtocol
{
    public enum CollabClientFrameType
    {
        Unknown = 0,
        Presence,
        Heartbeat,
    }

    public readonly record struct CollabClientFrame(CollabClientFrameType Type, PresenceState? Presence);

    /// <summary>
    /// Attempts to parse a client text frame. Returns <c>true</c> for a recognized frame; a
    /// malformed or unknown message returns <c>false</c> so the caller can drop it without throwing.
    /// </summary>
    public static bool TryParseClientFrame(string text, out CollabClientFrame frame)
    {
        frame = default;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return false;

            if (!root.TryGetProperty("type", out var typeProp) || typeProp.ValueKind != JsonValueKind.String)
                return false;

            switch (typeProp.GetString())
            {
                case "heartbeat":
                    frame = new CollabClientFrame(CollabClientFrameType.Heartbeat, null);
                    return true;

                case "presence":
                    frame = new CollabClientFrame(CollabClientFrameType.Presence, ParsePresence(root));
                    return true;

                default:
                    return false;
            }
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static PresenceState ParsePresence(JsonElement root)
    {
        double cursorX = ReadNumber(root, "cursorX");
        double cursorY = ReadNumber(root, "cursorY");

        var selection = new List<Guid>();
        if (root.TryGetProperty("selection", out var sel) && sel.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in sel.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && Guid.TryParse(item.GetString(), out var id))
                    selection.Add(id);
            }
        }

        Guid? followTarget = null;
        if (root.TryGetProperty("followTarget", out var follow)
            && follow.ValueKind == JsonValueKind.String
            && Guid.TryParse(follow.GetString(), out var target))
        {
            followTarget = target;
        }

        return new PresenceState(cursorX, cursorY, selection, followTarget);
    }

    private static double ReadNumber(JsonElement root, string name)
        => root.TryGetProperty(name, out var prop)
           && prop.ValueKind == JsonValueKind.Number
           && prop.TryGetDouble(out var value)
            ? value
            : 0d;
}
