using System.Text;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using TerraformValidation.Api.Realtime;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: vscode-grade-editor, Property 10: Terminal Audit Completeness
///
/// For any created PTY session, exactly one <c>terminal.session.start</c> audit entry is recorded
/// (carrying user identity, workspace id, and session start time); and for any sequence of commands
/// submitted to a session, exactly one <c>terminal.command</c> audit entry is recorded per command,
/// carrying the exact submitted command text.
///
/// <para>
/// Component under test: <see cref="CommandLineAccumulator"/>, the pure testable seam that
/// <see cref="TerminalBridge"/> uses to turn a raw PTY keystroke stream into discrete audited
/// commands. The bridge invokes its <c>onCommandSubmitted</c> callback (which writes one
/// <c>terminal.command</c> audit entry) exactly once for each line the accumulator flushes, so the
/// sequence of flushed lines <b>is</b> the sequence of audit entries. These tests model that
/// callback with a "fake audit logger" — a <see cref="List{T}"/> that collects each flushed
/// command — and assert the collected entries exactly equal the expected non-blank command lines,
/// with the protocol's line-editing semantics applied:
/// </para>
/// <list type="bullet">
///   <item><c>\r</c>, <c>\n</c>, and <c>\r\n</c> all terminate a command line (<c>\r\n</c> and runs of newlines collapse to a single terminator).</item>
///   <item><c>\b</c> and DEL (<c>\u007f</c>) erase the previous buffered character.</item>
///   <item>A blank line (a bare Enter, or a line whose content edits down to empty) produces NO audit entry.</item>
///   <item>Trailing, un-terminated input stays buffered and is NOT flushed (no premature audit entry).</item>
/// </list>
///
/// <para>
/// The <c>terminal.session.start</c>-recorded-exactly-once half of the property is covered by the
/// task 10.1 unit tests around <see cref="TerminalBridge"/> (the bridge calls its
/// <c>LogSessionStart</c> helper exactly once, immediately after a successful
/// <c>IPtyProcessManager.CreateAsync</c>, before entering the relay loop) and is illustrated by the
/// example test below. This property file focuses on the per-command flush, which is the part with
/// non-trivial, input-dependent behavior worth exhausting across many generated inputs.
/// </para>
///
/// Validates: Requirements 4.4, 4.5
/// </summary>
public class TerminalAuditCompletenessPropertyTests
{
    // Erase keys recognized by the accumulator: backspace and DEL.
    private static readonly char[] EraseChars = { '\b', '\u007f' };

    // Line terminators recognized by the accumulator.
    private static readonly string[] Terminators = { "\r", "\n", "\r\n" };

    // Visible ("typed") characters: all printable ASCII plus tab and a few multi-byte (BMP) glyphs
    // to prove the exact command text — including non-ASCII — is preserved verbatim.
    private static readonly char[] VisibleChars = BuildVisibleChars();

    private static char[] BuildVisibleChars()
    {
        var chars = new List<char>();
        for (char c = ' '; c <= '~'; c++) // 0x20..0x7E printable ASCII (no \r \n \b \u007f in range)
            chars.Add(c);
        chars.Add('\t');   // horizontal tab is an ordinary buffered char, not a terminator
        chars.Add('é');    // U+00E9
        chars.Add('λ');    // U+03BB
        chars.Add('中');   // U+4E2D  (all BMP: safe to split anywhere for the chunking test)
        return chars.ToArray();
    }

    /// <summary>A single keystroke token: mostly visible characters, occasionally an erase key.</summary>
    private static Gen<char> TokenGen() =>
        Gen.Choose(0, 9).SelectMany(weight =>
            weight < 8 ? Gen.Elements(VisibleChars) : Gen.Elements(EraseChars));

    /// <summary>Raw keystroke content of a line (no terminators), length 0..8.</summary>
    private static Gen<char[]> ContentGen() =>
        Gen.Choose(0, 8)
            .SelectMany(n => Gen.ListOf(TokenGen(), n))
            .Select(cs => cs.ToArray());

    private static Gen<string> TerminatorGen() => Gen.Elements(Terminators);

    /// <summary>
    /// A completed line: its raw keystrokes (which may include erases) plus a terminator, paired
    /// with the command text an independent model expects after applying line editing.
    /// </summary>
    private static Gen<(string Raw, string Expected)> LineGen() =>
        ContentGen().SelectMany(content =>
            TerminatorGen().Select(term => (new string(content) + term, ApplyEdits(content))));

    /// <summary>
    /// A full session script: 0..10 completed lines followed by an optional un-terminated trailing
    /// fragment. Returns the concatenated raw input and the independently-computed expected audit
    /// entries (non-blank completed lines only; the trailing fragment must never be flushed).
    /// </summary>
    private static Gen<(string Input, string[] Expected)> ScriptGen() =>
        Gen.Choose(0, 10)
            .SelectMany(n => Gen.ListOf(LineGen(), n))
            .SelectMany(lines => ContentGen().Select(trailing =>
            {
                var input = new StringBuilder();
                var expected = new List<string>();
                foreach (var (raw, exp) in lines)
                {
                    input.Append(raw);
                    if (exp.Length > 0)
                        expected.Add(exp);
                }

                input.Append(new string(trailing)); // partial, un-terminated: stays buffered
                return (input.ToString(), expected.ToArray());
            }));

    /// <summary>
    /// Independent oracle for a single line's content: append visible chars, erase the previous
    /// char on backspace/DEL (never below empty). Deliberately not the accumulator's own code path.
    /// </summary>
    private static string ApplyEdits(char[] content)
    {
        var sb = new StringBuilder();
        foreach (var c in content)
        {
            if (c is '\b' or '\u007f')
            {
                if (sb.Length > 0)
                    sb.Length--;
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// One audit entry per newline-terminated non-blank command, carrying the exact command text.
    /// Feeds a generated keystroke stream through the accumulator into a fake audit sink and asserts
    /// the collected entries exactly equal the independently-expected command lines. (Requirement 4.5)
    /// </summary>
    [Property(MaxTest = 300)]
    public Property Flushed_commands_exactly_match_expected_nonblank_lines()
    {
        return Prop.ForAll(Arb.From(ScriptGen()), script =>
        {
            var (input, expected) = script;

            var auditSink = new List<string>(); // fake IAuditLogger: collects terminal.command text
            var accumulator = new CommandLineAccumulator();
            foreach (var command in accumulator.Append(input))
                auditSink.Add(command);

            return auditSink.SequenceEqual(expected);
        });
    }

    /// <summary>
    /// The audit stream is independent of how the PTY chunks the keystrokes: splitting the same
    /// input into arbitrary chunks (as separate <see cref="CommandLineAccumulator.Append"/> calls)
    /// yields the same, complete sequence of audit entries — nothing is double-counted, dropped, or
    /// split across chunks. This guards the per-command "exactly one entry" invariant against the
    /// streaming nature of terminal input.
    /// </summary>
    [Property(MaxTest = 300)]
    public Property Audit_entries_are_invariant_to_input_chunking()
    {
        var gen = ScriptGen().SelectMany(script =>
            ChunkPlanGen(script.Input.Length).Select(sizes => (script, sizes)));

        return Prop.ForAll(Arb.From(gen), pair =>
        {
            var ((input, expected), sizes) = pair;

            var accumulator = new CommandLineAccumulator();
            var auditSink = new List<string>();

            var pos = 0;
            foreach (var size in sizes)
            {
                auditSink.AddRange(accumulator.Append(input.Substring(pos, size)));
                pos += size;
            }

            if (pos < input.Length)
                auditSink.AddRange(accumulator.Append(input.Substring(pos)));

            return auditSink.SequenceEqual(expected);
        });
    }

    /// <summary>
    /// A partition of <paramref name="length"/> into a sequence of chunk sizes summing to at most
    /// <paramref name="length"/> (the caller flushes any remainder as a final chunk).
    /// </summary>
    private static Gen<int[]> ChunkPlanGen(int length)
    {
        if (length == 0)
            return Gen.Constant(Array.Empty<int>());

        return Gen.Choose(1, length).SelectMany(count =>
            Gen.ListOf(Gen.Choose(1, length), count).Select(sizes =>
            {
                var plan = new List<int>();
                var remaining = length;
                foreach (var s in sizes)
                {
                    if (remaining <= 0)
                        break;
                    var take = Math.Min(s, remaining);
                    plan.Add(take);
                    remaining -= take;
                }

                return plan.ToArray();
            }));
    }

    /// <summary>
    /// Concrete example that makes the mapping tangible: an interactive session where the user runs
    /// two commands (one using backspace line-editing), presses Enter on blank lines, and leaves a
    /// half-typed command pending. Exactly the two completed, non-blank commands are audited, with
    /// their exact final text; the blank Enters and the pending fragment produce nothing. This also
    /// documents the session-start side of the property: <see cref="TerminalBridge"/> records a
    /// single <c>terminal.session.start</c> entry on create (covered by the task 10.1 unit tests),
    /// after which command auditing proceeds line-by-line as asserted here.
    /// </summary>
    [Fact]
    public void Concrete_session_audits_one_entry_per_nonblank_command_with_exact_text()
    {
        var accumulator = new CommandLineAccumulator();
        var auditSink = new List<string>(); // fake IAuditLogger collecting terminal.command entries

        // Type a command across several keystroke chunks, then Enter.
        auditSink.AddRange(accumulator.Append("terraform"));     // partial -> no entry yet
        auditSink.AddRange(accumulator.Append(" init"));         // still partial -> no entry
        auditSink.AddRange(accumulator.Append("\r"));            // Enter -> flush "terraform init"

        // Blank Enters (bare newline + CRLF run) -> no entries.
        auditSink.AddRange(accumulator.Append("\r\n"));

        // Backspace line-editing: "clearr" then backspace -> "clear", then Enter.
        auditSink.AddRange(accumulator.Append("clearr\b\r"));

        // Half-typed command left pending (no terminator) -> no entry.
        auditSink.AddRange(accumulator.Append("who"));

        Assert.Equal(new[] { "terraform init", "clear" }, auditSink);
    }
}
