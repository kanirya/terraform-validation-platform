using System.Text.Json;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Search;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for <see cref="RipgrepContentSearch.ParseMatchLine"/>, the parser that
/// turns <c>rg --json</c> output lines into workspace-relative <see cref="SearchMatch"/>
/// records.
/// Requirements: 6.1 (workspace-relative confinement), 6.3 (path/line/column/preview).
/// </summary>
public class RipgrepContentSearchTests
{
    // Use a platform-appropriate absolute workspace root for path-relativization tests.
    private static readonly string WorkspaceDir =
        OperatingSystem.IsWindows() ? @"C:\workspaces\ws1" : "/workspaces/ws1";

    private static string Abs(string relative) =>
        Path.Combine(WorkspaceDir, relative.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Serializes an object graph to a single JSON line (mirrors one rg --json record).</summary>
    private static string Json(object o) => JsonSerializer.Serialize(o);

    // ---- 6.3: match records are parsed into path/line/column/preview ----

    [Fact]
    public void ParseMatchLine_ParsesMatchRecord_IntoAllFields()
    {
        var json = Json(new
        {
            type = "match",
            data = new
            {
                path = new { text = Abs("main.tf") },
                lines = new { text = "resource \"aws_s3_bucket\" \"b\" {\n" },
                line_number = 12,
                absolute_offset = 100,
                submatches = new[] { new { match = new { text = "aws_s3_bucket" }, start = 10, end = 23 } },
            },
        });

        var match = RipgrepContentSearch.ParseMatchLine(json, WorkspaceDir);

        Assert.NotNull(match);
        Assert.Equal("main.tf", match!.Path);
        Assert.Equal(12, match.Line);
        Assert.Equal(11, match.Column); // 0-based start 10 → 1-based column 11
        Assert.Equal("resource \"aws_s3_bucket\" \"b\" {", match.Preview);
    }

    [Fact]
    public void ParseMatchLine_MakesNestedPath_WorkspaceRelative_WithForwardSlashes()
    {
        var json = Json(new
        {
            type = "match",
            data = new
            {
                path = new { text = Abs("modules/vpc/main.tf") },
                lines = new { text = "cidr_block = var.cidr\n" },
                line_number = 3,
                submatches = new[] { new { match = new { text = "cidr" }, start = 0, end = 4 } },
            },
        });

        var match = RipgrepContentSearch.ParseMatchLine(json, WorkspaceDir);

        Assert.NotNull(match);
        Assert.Equal("modules/vpc/main.tf", match!.Path);
        Assert.Equal(3, match.Line);
        Assert.Equal(1, match.Column);
    }

    [Fact]
    public void ParseMatchLine_TrimsTrailingCarriageReturnAndNewline_FromPreview()
    {
        var json = Json(new
        {
            type = "match",
            data = new
            {
                path = new { text = Abs("a.tf") },
                lines = new { text = "hello world\r\n" },
                line_number = 1,
                submatches = new[] { new { match = new { text = "world" }, start = 6, end = 11 } },
            },
        });

        var match = RipgrepContentSearch.ParseMatchLine(json, WorkspaceDir);

        Assert.NotNull(match);
        Assert.Equal("hello world", match!.Preview);
    }

    [Fact]
    public void ParseMatchLine_DefaultsColumnToOne_WhenNoSubmatches()
    {
        var json = Json(new
        {
            type = "match",
            data = new
            {
                path = new { text = Abs("a.tf") },
                lines = new { text = "content\n" },
                line_number = 5,
            },
        });

        var match = RipgrepContentSearch.ParseMatchLine(json, WorkspaceDir);

        Assert.NotNull(match);
        Assert.Equal(1, match!.Column);
    }

    [Fact]
    public void ParseMatchLine_HandlesRelativePath_StrippingDotSlashPrefix()
    {
        var json = Json(new
        {
            type = "match",
            data = new
            {
                path = new { text = "./src/app.tf" },
                lines = new { text = "x\n" },
                line_number = 2,
                submatches = new[] { new { match = new { text = "x" }, start = 0, end = 1 } },
            },
        });

        var match = RipgrepContentSearch.ParseMatchLine(json, WorkspaceDir);

        Assert.NotNull(match);
        Assert.Equal("src/app.tf", match!.Path);
    }

    // ---- non-match record types are ignored ----

    [Fact]
    public void ParseMatchLine_ReturnsNull_ForNonMatchRecordTypes()
    {
        var begin = Json(new { type = "begin", data = new { path = new { text = Abs("main.tf") } } });
        var end = Json(new { type = "end", data = new { path = new { text = Abs("main.tf") }, stats = new { } } });
        var context = Json(new { type = "context", data = new { path = new { text = Abs("main.tf") }, lines = new { text = "ctx\n" }, line_number = 4 } });
        var summary = Json(new { type = "summary", data = new { stats = new { matched_lines = 1 } } });

        Assert.Null(RipgrepContentSearch.ParseMatchLine(begin, WorkspaceDir));
        Assert.Null(RipgrepContentSearch.ParseMatchLine(end, WorkspaceDir));
        Assert.Null(RipgrepContentSearch.ParseMatchLine(context, WorkspaceDir));
        Assert.Null(RipgrepContentSearch.ParseMatchLine(summary, WorkspaceDir));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json at all")]
    [InlineData("{ malformed")]
    public void ParseMatchLine_ReturnsNull_ForBlankOrMalformedLines(string json)
    {
        Assert.Null(RipgrepContentSearch.ParseMatchLine(json, WorkspaceDir));
    }

    [Fact]
    public void ParseMatchLine_ReturnsNull_WhenPathMissing()
    {
        var json = Json(new
        {
            type = "match",
            data = new
            {
                lines = new { text = "x\n" },
                line_number = 1,
                submatches = new[] { new { match = new { text = "x" }, start = 0, end = 1 } },
            },
        });

        Assert.Null(RipgrepContentSearch.ParseMatchLine(json, WorkspaceDir));
    }

    // ---- 6.3: preview is never null even when the line text is absent ----

    [Fact]
    public void ParseMatchLine_ReturnsEmptyPreview_WhenLineTextAbsent()
    {
        var json = Json(new
        {
            type = "match",
            data = new
            {
                path = new { text = Abs("a.tf") },
                line_number = 1,
                submatches = new[] { new { match = new { text = "x" }, start = 0, end = 1 } },
            },
        });

        var match = RipgrepContentSearch.ParseMatchLine(json, WorkspaceDir);

        Assert.NotNull(match);
        Assert.NotNull(match!.Preview);
        Assert.Equal(string.Empty, match.Preview);
    }
}
