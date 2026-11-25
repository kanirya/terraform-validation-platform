using System.Text.Json;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using TerraformValidation.Infrastructure.Search;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: vscode-grade-editor, Property 5: Content Search Result Completeness
///
/// For any set of ripgrep match records produced for a query, each parsed SearchMatch carries a
/// workspace-relative file path, a line number, and a non-null preview of the matching line.
///
/// Component under test: RipgrepContentSearch.ParseMatchLine.
///
/// Validates: Requirements 6.3
/// </summary>
public class ContentSearchResultCompletenessPropertyTests
{
    // A deterministic, always-absolute workspace root base so Path.GetRelativePath behaves
    // predictably regardless of the current working directory.
    private static readonly string WorkspaceRootBase =
        Path.Combine(Path.GetTempPath(), "rg-completeness-test");

    /// <summary>
    /// A single generated <c>rg --json</c> "match" record together with the values the parser
    /// is expected to surface.
    /// </summary>
    private sealed record MatchCase(
        string WorkspaceDir,
        string RawPath,
        int LineNumber,
        bool IncludeLines,
        string LineText,
        bool IncludeSubmatches,
        int SubmatchStart);

    private static Gen<string> SegmentGen() =>
        Gen.Elements("a", "b", "modules", "vpc", "sub", "dir1", "app");

    private static Gen<string> WorkspaceDirGen() =>
        Gen.Choose(1, 3).SelectMany(depth =>
            Gen.ListOf(SegmentGen(), depth).Select(segs =>
            {
                var parts = new List<string> { WorkspaceRootBase };
                parts.AddRange(segs);
                return Path.Combine(parts.ToArray());
            }));

    // Relative file paths (forward-slash form) that ripgrep might report within the workspace.
    private static Gen<string> RelativeFileGen() =>
        Gen.Elements(
            "main.tf",
            "a/b/c.tf",
            "modules/vpc/main.tf",
            "sub/nested/file.txt",
            "variables.tf",
            "deep/dir/structure/x.hcl");

    // Line text spans normal content, empty text, and content with trailing newlines that the
    // parser is expected to trim.
    private static Gen<string> LineTextGen() =>
        Gen.Elements(
            "resource \"aws_s3_bucket\" \"b\" {",
            "  name = var.name",
            "",
            "matched text\n",
            "trailing crlf\r\n",
            "unicode: café ☕",
            "\"quotes\" and \\backslashes\\");

    private static Gen<MatchCase> CaseGen() =>
        from workspaceDir in WorkspaceDirGen()
        from relative in RelativeFileGen()
            // ripgrep may echo either an absolute path (search root prefixed) or a relative one.
        from absolute in Gen.Elements(true, false)
        from lineNumber in Gen.Choose(1, 100_000)
        from includeLines in Gen.Elements(true, false)
        from lineText in LineTextGen()
        from includeSubmatches in Gen.Elements(true, false)
        from submatchStart in Gen.Choose(0, 500)
        let rawPath = absolute
            ? Path.Combine(workspaceDir, relative.Replace('/', Path.DirectorySeparatorChar))
            : relative
        select new MatchCase(
            workspaceDir, rawPath, lineNumber, includeLines, lineText, includeSubmatches, submatchStart);

    /// <summary>
    /// Serializes a <see cref="MatchCase"/> into the exact JSON shape emitted by
    /// <c>rg --json</c> for a <c>match</c> record, honoring the "absent lines" and
    /// "missing submatches" variations.
    /// </summary>
    private static string SerializeMatchLine(MatchCase c)
    {
        var data = new Dictionary<string, object?>
        {
            ["path"] = new Dictionary<string, object?> { ["text"] = c.RawPath },
            ["line_number"] = c.LineNumber,
            ["absolute_offset"] = 0,
        };

        if (c.IncludeLines)
            data["lines"] = new Dictionary<string, object?> { ["text"] = c.LineText };

        if (c.IncludeSubmatches)
        {
            data["submatches"] = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["match"] = new Dictionary<string, object?> { ["text"] = "x" },
                    ["start"] = c.SubmatchStart,
                    ["end"] = c.SubmatchStart + 1,
                },
            };
        }

        var root = new Dictionary<string, object?>
        {
            ["type"] = "match",
            ["data"] = data,
        };

        return JsonSerializer.Serialize(root);
    }

    [Property(MaxTest = 200)]
    public Property EveryMatchRecordYieldsACompleteSearchMatch()
    {
        return Prop.ForAll(Arb.From(CaseGen()), c =>
        {
            var jsonLine = SerializeMatchLine(c);

            var match = RipgrepContentSearch.ParseMatchLine(jsonLine, c.WorkspaceDir);

            // A well-formed match record must always parse to a SearchMatch.
            if (match is null)
                return false;

            // Path: non-null, non-empty, forward-slash normalized, and workspace-relative
            // (never the absolute workspace root prefix, never a backslash).
            if (string.IsNullOrEmpty(match.Path))
                return false;
            if (match.Path.Contains('\\'))
                return false;
            var normalizedRoot = c.WorkspaceDir.Replace('\\', '/');
            if (match.Path.StartsWith(normalizedRoot, StringComparison.Ordinal))
                return false;

            // Line: equals the record's line_number.
            if (match.Line != c.LineNumber)
                return false;

            // Column: always a valid 1-based position.
            if (match.Column < 1)
                return false;

            // When submatches are present, the column is derived from the first start offset.
            var expectedColumn = c.IncludeSubmatches ? c.SubmatchStart + 1 : 1;
            if (match.Column != expectedColumn)
                return false;

            // Preview: never null (empty string is allowed) and never carries a trailing newline.
            if (match.Preview is null)
                return false;
            if (match.Preview.EndsWith('\n') || match.Preview.EndsWith('\r'))
                return false;

            return true;
        });
    }
}
