using System.Text;
using System.Text.Json;

namespace TerraformValidation.Api.Realtime;

/// <summary>
/// Pure parsing of the terminal wire protocol's client → server control frames. Kept free of any
/// socket/PTY dependency so it can be unit tested directly (see
/// <c>TerminalProtocolTests</c>). See <see cref="TerminalBridge"/> for the full protocol contract.
/// </summary>
internal static class TerminalProtocol
{
    public enum FrameType
    {
        /// <summary>The frame was not a recognized control frame and should be ignored.</summary>
        Unknown = 0,

        /// <summary>Keystroke/paste data destined for the shell stdin.</summary>
        Input,

        /// <summary>A terminal resize request.</summary>
        Resize,
    }

    /// <summary>
    /// A parsed client control frame. <see cref="Data"/> is populated for <see cref="FrameType.Input"/>;
    /// <see cref="Cols"/>/<see cref="Rows"/> for <see cref="FrameType.Resize"/>.
    /// </summary>
    public readonly record struct ControlFrame(FrameType Type, string? Data, int Cols, int Rows);

    /// <summary>
    /// Attempts to parse <paramref name="json"/> as a control frame. Returns <c>false</c> (with an
    /// <see cref="FrameType.Unknown"/> frame) for malformed JSON, a non-object payload, a missing or
    /// unrecognized <c>type</c>, or a <c>resize</c> frame with non-positive dimensions.
    /// </summary>
    public static bool TryParseControlFrame(string json, out ControlFrame frame)
    {
        frame = new ControlFrame(FrameType.Unknown, null, 0, 0);

        if (string.IsNullOrWhiteSpace(json))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return false;

            if (!root.TryGetProperty("type", out var typeElement) || typeElement.ValueKind != JsonValueKind.String)
                return false;

            switch (typeElement.GetString())
            {
                case "input":
                    var data = root.TryGetProperty("data", out var dataElement) && dataElement.ValueKind == JsonValueKind.String
                        ? dataElement.GetString()
                        : string.Empty;
                    frame = new ControlFrame(FrameType.Input, data ?? string.Empty, 0, 0);
                    return true;

                case "resize":
                    if (!TryGetInt(root, "cols", out var cols) || !TryGetInt(root, "rows", out var rows))
                        return false;
                    if (cols <= 0 || rows <= 0)
                        return false;
                    frame = new ControlFrame(FrameType.Resize, null, cols, rows);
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

    private static bool TryGetInt(JsonElement root, string name, out int value)
    {
        value = 0;
        if (!root.TryGetProperty(name, out var element))
            return false;
        return element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value);
    }
}

/// <summary>
/// Accumulates per-session terminal input into command lines for audit. A PTY streams individual
/// keystrokes, so the bridge feeds every <c>input</c> payload here; each newline-terminated line is
/// emitted once as a completed command. Carriage return and line feed both terminate a line
/// (<c>\r\n</c> is treated as a single terminator), backspace/DEL erases the previous character, and
/// blank lines (a bare Enter) produce nothing. This mirrors what a user perceives as "a command",
/// while remaining a best-effort approximation rather than a security boundary.
/// </summary>
internal sealed class CommandLineAccumulator
{
    private readonly StringBuilder _buffer = new();
    private bool _lastWasNewline;

    /// <summary>
    /// Appends a chunk of input and returns any command lines that were completed by a newline
    /// within it. Trailing partial input remains buffered for a later call.
    /// </summary>
    public IEnumerable<string> Append(string data)
    {
        if (string.IsNullOrEmpty(data))
            yield break;

        foreach (var ch in data)
        {
            if (ch is '\r' or '\n')
            {
                // Collapse \r\n (and runs of newlines) into a single terminator; skip blank lines.
                if (_lastWasNewline)
                    continue;

                _lastWasNewline = true;
                if (_buffer.Length > 0)
                {
                    var command = _buffer.ToString();
                    _buffer.Clear();
                    yield return command;
                }
            }
            else if (ch is '\b' or '\u007f')
            {
                // Backspace / DEL: erase the last buffered character (line editing).
                _lastWasNewline = false;
                if (_buffer.Length > 0)
                    _buffer.Length--;
            }
            else
            {
                _lastWasNewline = false;
                _buffer.Append(ch);
            }
        }
    }
}

/// <summary>
/// A single operation the gated input pump must perform for a slice of client keystrokes. It is
/// either <see cref="ForwardText"/> to write verbatim to the shell, or a completed
/// <see cref="SubmittedCommand"/> whose enclosing newline has been deliberately withheld so the
/// bridge can decide — via <c>TerminalCommandGate</c> — whether to send the Enter (execute) or
/// abandon the line (deny) before it reaches the shell.
/// </summary>
internal readonly record struct TerminalInputOp(string? ForwardText, string? SubmittedCommand)
{
    /// <summary>Whether this op represents a completed command line awaiting an admission decision.</summary>
    public bool IsSubmission => SubmittedCommand is not null;
}

/// <summary>
/// Splits a live PTY keystroke stream into <see cref="TerminalInputOp"/>s so the terminal bridge
/// can enforce the command allow-list and path confinement <em>at the moment a command line is
/// submitted</em> (Requirements 20.2–20.4). Normal keystrokes, line-editing (backspace/DEL), and
/// blank Enters are forwarded verbatim to preserve interactive behavior; when a non-empty line is
/// terminated by Enter, the terminating newline is withheld and the completed command is emitted
/// as a submission for the bridge to admit or deny. Line-editing semantics mirror
/// <see cref="CommandLineAccumulator"/> (used for audit) so both agree on what constitutes a command.
/// </summary>
internal sealed class GatedInputProcessor
{
    private readonly StringBuilder _line = new();
    private bool _lastWasNewline;

    /// <summary>
    /// Consumes a chunk of client input and yields the ordered operations the pump should apply.
    /// </summary>
    public IEnumerable<TerminalInputOp> Process(string data)
    {
        if (string.IsNullOrEmpty(data))
            yield break;

        var pending = new StringBuilder();

        foreach (var ch in data)
        {
            if (ch is '\r' or '\n')
            {
                if (!_lastWasNewline && _line.Length > 0)
                {
                    // A non-empty command line was just submitted. Flush anything typed ahead of
                    // the Enter, then emit the command with its terminator withheld.
                    _lastWasNewline = true;
                    if (pending.Length > 0)
                    {
                        yield return new TerminalInputOp(pending.ToString(), null);
                        pending.Clear();
                    }

                    var command = _line.ToString();
                    _line.Clear();
                    yield return new TerminalInputOp(null, command);
                }
                else
                {
                    // Blank Enter or a collapsed \r\n / newline run: forward verbatim so the
                    // shell redraws its prompt.
                    _lastWasNewline = true;
                    pending.Append(ch);
                }
            }
            else if (ch is '\b' or '\u007f')
            {
                _lastWasNewline = false;
                pending.Append(ch);
                if (_line.Length > 0)
                    _line.Length--;
            }
            else
            {
                _lastWasNewline = false;
                pending.Append(ch);
                _line.Append(ch);
            }
        }

        if (pending.Length > 0)
            yield return new TerminalInputOp(pending.ToString(), null);
    }
}
