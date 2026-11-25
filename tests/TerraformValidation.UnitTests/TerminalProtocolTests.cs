using TerraformValidation.Api.Realtime;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for the terminal wire protocol parsing (<see cref="TerminalProtocol.TryParseControlFrame"/>)
/// and the per-session command accumulation used for audit (<see cref="CommandLineAccumulator"/>).
/// These are the testable seams of the <see cref="TerminalBridge"/> that don't require a socket or a
/// real PTY, covering the control/data multiplexing scheme (Requirements 3.4, 3.5) and the
/// newline-flush command auditing approach (Requirements 4.4, 4.5).
/// </summary>
public sealed class TerminalProtocolTests
{
    // ---- Control-frame parsing -----------------------------------------------------------

    [Fact]
    public void Parses_input_frame_with_utf8_data()
    {
        Assert.True(TerminalProtocol.TryParseControlFrame(
            "{\"type\":\"input\",\"data\":\"ls -la\\n\"}", out var frame));
        Assert.Equal(TerminalProtocol.FrameType.Input, frame.Type);
        Assert.Equal("ls -la\n", frame.Data);
    }

    [Fact]
    public void Input_frame_with_missing_data_yields_empty_string()
    {
        Assert.True(TerminalProtocol.TryParseControlFrame("{\"type\":\"input\"}", out var frame));
        Assert.Equal(TerminalProtocol.FrameType.Input, frame.Type);
        Assert.Equal(string.Empty, frame.Data);
    }

    [Fact]
    public void Parses_resize_frame_with_dimensions()
    {
        Assert.True(TerminalProtocol.TryParseControlFrame(
            "{\"type\":\"resize\",\"cols\":120,\"rows\":40}", out var frame));
        Assert.Equal(TerminalProtocol.FrameType.Resize, frame.Type);
        Assert.Equal(120, frame.Cols);
        Assert.Equal(40, frame.Rows);
    }

    [Theory]
    [InlineData("{\"type\":\"resize\",\"cols\":0,\"rows\":40}")]      // non-positive cols
    [InlineData("{\"type\":\"resize\",\"cols\":80,\"rows\":-1}")]     // negative rows
    [InlineData("{\"type\":\"resize\",\"cols\":80}")]                 // missing rows
    [InlineData("{\"type\":\"resize\",\"cols\":\"80\",\"rows\":24}")] // non-numeric cols
    public void Rejects_invalid_resize_frames(string json)
    {
        Assert.False(TerminalProtocol.TryParseControlFrame(json, out var frame));
        Assert.Equal(TerminalProtocol.FrameType.Unknown, frame.Type);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("[1,2,3]")]                                   // not an object
    [InlineData("\"just a string\"")]                        // not an object
    [InlineData("{\"data\":\"x\"}")]                         // missing type
    [InlineData("{\"type\":\"unknown\",\"data\":\"x\"}")]    // unrecognized type
    [InlineData("{\"type\":123}")]                            // non-string type
    public void Rejects_malformed_or_unrecognized_frames(string json)
    {
        Assert.False(TerminalProtocol.TryParseControlFrame(json, out var frame));
        Assert.Equal(TerminalProtocol.FrameType.Unknown, frame.Type);
    }

    // ---- Command accumulation / audit flush ----------------------------------------------

    [Fact]
    public void Flushes_a_command_on_carriage_return()
    {
        var acc = new CommandLineAccumulator();
        Assert.Empty(acc.Append("terraform "));
        Assert.Empty(acc.Append("plan"));
        Assert.Equal(new[] { "terraform plan" }, acc.Append("\r"));
    }

    [Fact]
    public void Flushes_a_command_on_line_feed()
    {
        var acc = new CommandLineAccumulator();
        Assert.Equal(new[] { "git status" }, acc.Append("git status\n"));
    }

    [Fact]
    public void Treats_crlf_as_a_single_terminator()
    {
        var acc = new CommandLineAccumulator();
        Assert.Equal(new[] { "echo hi" }, acc.Append("echo hi\r\n"));
    }

    [Fact]
    public void Splits_multiple_commands_within_one_chunk()
    {
        var acc = new CommandLineAccumulator();
        Assert.Equal(new[] { "one", "two", "three" }, acc.Append("one\ntwo\nthree\n"));
    }

    [Fact]
    public void Blank_lines_produce_no_commands()
    {
        var acc = new CommandLineAccumulator();
        Assert.Empty(acc.Append("\n"));
        Assert.Empty(acc.Append("\r\n\r\n"));
    }

    [Fact]
    public void Partial_input_remains_buffered_until_enter()
    {
        var acc = new CommandLineAccumulator();
        Assert.Empty(acc.Append("terra"));
        Assert.Empty(acc.Append("form"));
        Assert.Equal(new[] { "terraform" }, acc.Append("\n"));
    }

    [Fact]
    public void Backspace_erases_the_previous_character()
    {
        var acc = new CommandLineAccumulator();
        // Type "gti", backspace twice, then "it status" -> "git status".
        Assert.Empty(acc.Append("gti"));
        Assert.Empty(acc.Append("\b\b"));   // erase 'i' and 't'
        Assert.Equal(new[] { "git status" }, acc.Append("it status\n"));
    }

    [Fact]
    public void Del_character_also_erases()
    {
        var acc = new CommandLineAccumulator();
        Assert.Empty(acc.Append("lss"));
        Assert.Empty(acc.Append("\u007f")); // DEL erases trailing 's'
        Assert.Equal(new[] { "ls" }, acc.Append("\r"));
    }

    [Fact]
    public void Backspace_on_empty_buffer_is_harmless()
    {
        var acc = new CommandLineAccumulator();
        Assert.Empty(acc.Append("\b\b\b"));
        Assert.Equal(new[] { "ls" }, acc.Append("ls\n"));
    }

    [Fact]
    public void Empty_append_yields_nothing()
    {
        var acc = new CommandLineAccumulator();
        Assert.Empty(acc.Append(""));
    }
}
