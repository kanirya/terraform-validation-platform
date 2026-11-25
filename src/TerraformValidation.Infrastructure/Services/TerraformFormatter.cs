using System.Text;
using System.Text.RegularExpressions;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// A pure, dependency-free HCL formatter that reproduces the canonicalization rules
/// applied by <c>terraform fmt</c> for the subset of HCL produced by <see cref="HclGenerator"/>.
///
/// Rules implemented (Requirement 7.6, design Property 18):
///   1. Two-space indentation per <c>{ [ (</c> nesting level, string- and comment-aware.
///   2. Vertical alignment of the <c>=</c> across a run of consecutive one-line arguments
///      that share the same indentation level.
///   3. Trailing whitespace removed from every line.
///   4. Redundant blank lines collapsed (never more than one in a row, none immediately
///      inside the braces of a block).
///   5. Exactly one trailing newline.
///
/// The transform is idempotent: <c>Format(Format(x)) == Format(x)</c>, which is what makes
/// generated output <c>terraform fmt</c>-stable.
/// </summary>
public sealed class TerraformFormatter : ITerraformFormatter
{
    private const string IndentUnit = "  ";

    // key = value  where the key is either a bare identifier or a quoted string.
    private static readonly Regex ArgumentPattern = new(
        pattern: "^(?<key>\"(?:[^\"\\\\]|\\\\.)*\"|[A-Za-z_][A-Za-z0-9_-]*)[ \\t]*=[ \\t]*(?<value>.*)$",
        options: RegexOptions.Compiled);

    public string Format(string hcl)
    {
        if (string.IsNullOrEmpty(hcl))
        {
            return string.Empty;
        }

        // Normalize newlines and strip trailing whitespace from every line.
        var rawLines = hcl.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var trimmed = rawLines.Select(l => l.TrimEnd()).ToList();

        var reindented = Reindent(trimmed);
        var aligned = AlignArguments(reindented);
        return NormalizeBlankLines(aligned);
    }

    /// <summary>
    /// Recomputes leading indentation from the running brace/bracket depth, ignoring
    /// braces that appear inside strings or comments. Lines are first stripped of any
    /// existing leading whitespace so that formatting is idempotent regardless of input.
    /// </summary>
    private static List<string> Reindent(List<string> lines)
    {
        var result = new List<string>(lines.Count);
        var depth = 0;

        foreach (var line in lines)
        {
            var content = line.TrimStart();
            if (content.Length == 0)
            {
                result.Add(string.Empty);
                continue;
            }

            var (openDelta, startsWithCloser) = ScanBraces(content);

            var indent = startsWithCloser ? depth - 1 : depth;
            if (indent < 0)
            {
                indent = 0;
            }

            result.Add(Repeat(IndentUnit, indent) + content);

            depth += openDelta;
            if (depth < 0)
            {
                depth = 0;
            }
        }

        return result;
    }

    /// <summary>
    /// Vertically aligns the <c>=</c> across consecutive one-line arguments that share the
    /// same indentation level. Block openers/closers, comments, blank lines, and a change of
    /// indentation all terminate the current alignment run — matching <c>terraform fmt</c>.
    /// </summary>
    private static List<string> AlignArguments(List<string> lines)
    {
        var result = new List<string>(new string[lines.Count]);
        var index = 0;

        while (index < lines.Count)
        {
            var line = lines[index];

            if (!TryDescribeArgument(line, out var indent, out var key, out var value))
            {
                result[index] = line;
                index++;
                continue;
            }

            // Collect the contiguous run of alignable arguments at this indentation level.
            var runStart = index;
            var keys = new List<string> { key };
            var values = new List<string> { value };
            var indents = new List<int> { indent };

            var probe = index + 1;
            while (probe < lines.Count
                   && TryDescribeArgument(lines[probe], out var nextIndent, out var nextKey, out var nextValue)
                   && nextIndent == indent)
            {
                keys.Add(nextKey);
                values.Add(nextValue);
                indents.Add(nextIndent);
                probe++;
            }

            var maxKeyLength = keys.Max(k => k.Length);
            for (var i = 0; i < keys.Count; i++)
            {
                result[runStart + i] =
                    Repeat(IndentUnit, indents[i]) + keys[i].PadRight(maxKeyLength) + " = " + values[i];
            }

            index = probe;
        }

        return result;
    }

    /// <summary>
    /// Collapses runs of blank lines to a single blank, removes blank lines that sit
    /// immediately after an opening brace or immediately before a closing brace, trims
    /// leading/trailing blanks, and guarantees a single terminating newline.
    /// </summary>
    private static string NormalizeBlankLines(List<string> lines)
    {
        var cleaned = new List<string>(lines.Count);

        foreach (var line in lines)
        {
            var isBlank = line.Length == 0;

            if (isBlank)
            {
                // Skip leading blanks, consecutive blanks, and blanks right after an opener.
                if (cleaned.Count == 0)
                {
                    continue;
                }

                var previous = cleaned[^1];
                if (previous.Length == 0 || EndsWithOpener(previous))
                {
                    continue;
                }
            }
            else if (StartsWithCloser(line))
            {
                // Drop a blank line that immediately precedes a closing brace.
                if (cleaned.Count > 0 && cleaned[^1].Length == 0)
                {
                    cleaned.RemoveAt(cleaned.Count - 1);
                }
            }

            cleaned.Add(line);
        }

        // Trim trailing blank lines.
        while (cleaned.Count > 0 && cleaned[^1].Length == 0)
        {
            cleaned.RemoveAt(cleaned.Count - 1);
        }

        if (cleaned.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        foreach (var line in cleaned)
        {
            sb.Append(line).Append('\n');
        }

        return sb.ToString();
    }

    private static bool TryDescribeArgument(string line, out int indent, out string key, out string value)
    {
        indent = 0;
        key = string.Empty;
        value = string.Empty;

        var content = line.TrimStart();
        if (content.Length == 0 || IsCommentStart(content))
        {
            return false;
        }

        var match = ArgumentPattern.Match(content);
        if (!match.Success)
        {
            return false;
        }

        // A one-line argument must be self-contained: no net change in brace depth and it
        // must not open a block (e.g. `tags = {`), which terraform excludes from alignment.
        var (openDelta, _) = ScanBraces(content);
        if (openDelta != 0)
        {
            return false;
        }

        var leadingSpaces = line.Length - content.Length;
        indent = leadingSpaces / IndentUnit.Length;
        key = match.Groups["key"].Value;
        value = match.Groups["value"].Value.TrimEnd();
        return true;
    }

    /// <summary>
    /// Counts the net brace/bracket/paren depth change for a line and reports whether its
    /// first non-space character closes a block. Characters inside double-quoted strings and
    /// after a <c>#</c> or <c>//</c> comment marker are ignored.
    /// </summary>
    private static (int OpenDelta, bool StartsWithCloser) ScanBraces(string content)
    {
        var delta = 0;
        var inString = false;
        var firstMeaningful = '\0';

        for (var i = 0; i < content.Length; i++)
        {
            var c = content[i];

            if (inString)
            {
                if (c == '\\')
                {
                    i++; // skip escaped character
                }
                else if (c == '"')
                {
                    inString = false;
                }

                continue;
            }

            if (c == '"')
            {
                inString = true;
                continue;
            }

            // Comments run to end of line.
            if (c == '#' || (c == '/' && i + 1 < content.Length && content[i + 1] == '/'))
            {
                break;
            }

            if (firstMeaningful == '\0' && !char.IsWhiteSpace(c))
            {
                firstMeaningful = c;
            }

            switch (c)
            {
                case '{':
                case '[':
                case '(':
                    delta++;
                    break;
                case '}':
                case ']':
                case ')':
                    delta--;
                    break;
            }
        }

        var startsWithCloser = firstMeaningful is '}' or ']' or ')';
        return (delta, startsWithCloser);
    }

    private static bool EndsWithOpener(string line)
    {
        var (openDelta, _) = ScanBraces(line.TrimStart());
        if (openDelta <= 0)
        {
            return false;
        }

        var trimmed = line.TrimEnd();
        var last = trimmed.Length > 0 ? trimmed[^1] : '\0';
        return last is '{' or '[' or '(';
    }

    private static bool StartsWithCloser(string line)
    {
        var (_, startsWithCloser) = ScanBraces(line.TrimStart());
        return startsWithCloser;
    }

    private static bool IsCommentStart(string content) =>
        content.StartsWith('#') || content.StartsWith("//");

    private static string Repeat(string unit, int count) =>
        count <= 0 ? string.Empty : string.Concat(Enumerable.Repeat(unit, count));
}
