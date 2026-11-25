using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.UnitTests;

public class TerraformFormatterTests
{
    private readonly TerraformFormatter _formatter = new();

    [Fact]
    public void Format_ReindentsNestedBlocksToTwoSpacesPerLevel()
    {
        var input =
            "resource \"aws_vpc\" \"main\" {\n" +
            "cidr_block = \"10.0.0.0/16\"\n" +
            "tags = {\n" +
            "Name = \"main\"\n" +
            "}\n" +
            "}\n";

        var expected =
            "resource \"aws_vpc\" \"main\" {\n" +
            "  cidr_block = \"10.0.0.0/16\"\n" +
            "  tags = {\n" +
            "    Name = \"main\"\n" +
            "  }\n" +
            "}\n";

        Assert.Equal(expected, _formatter.Format(input));
    }

    [Fact]
    public void Format_AlignsEqualsAcrossConsecutiveArguments()
    {
        var input =
            "resource \"aws_instance\" \"web\" {\n" +
            "  ami = \"ami-123\"\n" +
            "  instance_type = \"t2.micro\"\n" +
            "}\n";

        var expected =
            "resource \"aws_instance\" \"web\" {\n" +
            "  ami           = \"ami-123\"\n" +
            "  instance_type = \"t2.micro\"\n" +
            "}\n";

        Assert.Equal(expected, _formatter.Format(input));
    }

    [Fact]
    public void Format_BlockOpenerBreaksAlignmentRun()
    {
        var input =
            "resource \"x\" \"y\" {\n" +
            "  a = 1\n" +
            "  bbb = 2\n" +
            "  c = {\n" +
            "    d = 3\n" +
            "  }\n" +
            "  ee = 4\n" +
            "}\n";

        var expected =
            "resource \"x\" \"y\" {\n" +
            "  a   = 1\n" +
            "  bbb = 2\n" +
            "  c = {\n" +
            "    d = 3\n" +
            "  }\n" +
            "  ee = 4\n" +
            "}\n";

        Assert.Equal(expected, _formatter.Format(input));
    }

    [Fact]
    public void Format_IgnoresBracesInsideStringLiterals()
    {
        var input =
            "resource \"aws_iam_role\" \"r\" {\n" +
            "  assume_role_policy = \"{ \\\"Version\\\": \\\"2012\\\" }\"\n" +
            "  name = \"role\"\n" +
            "}\n";

        var expected =
            "resource \"aws_iam_role\" \"r\" {\n" +
            "  assume_role_policy = \"{ \\\"Version\\\": \\\"2012\\\" }\"\n" +
            "  name               = \"role\"\n" +
            "}\n";

        Assert.Equal(expected, _formatter.Format(input));
    }

    [Fact]
    public void Format_CollapsesBlankLinesAndTrimsTrailingWhitespace()
    {
        var input =
            "resource \"x\" \"y\" {\n" +
            "\n" +
            "  a = 1   \n" +
            "\n" +
            "\n" +
            "  b = 2\n" +
            "\n" +
            "}\n\n\n";

        var expected =
            "resource \"x\" \"y\" {\n" +
            "  a = 1\n" +
            "\n" +
            "  b = 2\n" +
            "}\n";

        Assert.Equal(expected, _formatter.Format(input));
    }

    [Fact]
    public void Format_IsIdempotent()
    {
        var input =
            "terraform {\n" +
            "  required_providers {\n" +
            "aws = {\n" +
            "source = \"hashicorp/aws\"\n" +
            "version = \"~> 5.0\"\n" +
            "}\n" +
            "}\n" +
            "}\n" +
            "\n" +
            "resource \"aws_instance\" \"web\" {\n" +
            "ami = \"ami-123\"\n" +
            "instance_type = \"t2.micro\"\n" +
            "tags = {\n" +
            "Name = \"web\"\n" +
            "}\n" +
            "}\n";

        var once = _formatter.Format(input);
        var twice = _formatter.Format(once);

        Assert.Equal(once, twice);
    }

    [Fact]
    public void Format_EmptyInputReturnsEmpty()
    {
        Assert.Equal(string.Empty, _formatter.Format(string.Empty));
    }

    [Fact]
    public void Format_EndsWithSingleNewline()
    {
        var result = _formatter.Format("a = 1");

        Assert.EndsWith("\n", result);
        Assert.DoesNotContain("\n\n", result.TrimEnd('\n') + "END");
    }
}
