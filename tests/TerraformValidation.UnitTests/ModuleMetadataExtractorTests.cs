using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for <see cref="ModuleMetadataExtractor"/>.
/// Requirements: 13.2 (valid root module), 13.6 (metadata extraction), 14.3 (README).
/// </summary>
public class ModuleMetadataExtractorTests
{
    private readonly ModuleMetadataExtractor _extractor = new();

    // ---- 13.6: metadata extraction ----

    [Fact]
    public async Task Extract_ParsesVariables_WithTypeDescriptionAndDefault()
    {
        const string mainTf = """
        variable "region" {
          type        = string
          description = "The AWS region to deploy into"
          default     = "us-east-1"
        }

        variable "instance_count" {
          type = number
        }
        """;

        var result = await _extractor.ExtractAsync(BuildArchive(("main.tf", mainTf)));

        Assert.Equal(2, result.InputVariables.Count);

        var region = result.InputVariables.Single(v => v.Name == "region");
        Assert.Equal("string", region.Type);
        Assert.Equal("The AWS region to deploy into", region.Description);
        Assert.Equal("\"us-east-1\"", region.Default);

        var count = result.InputVariables.Single(v => v.Name == "instance_count");
        Assert.Equal("number", count.Type);
        Assert.Null(count.Description);
        Assert.Null(count.Default);
    }

    [Fact]
    public async Task Extract_ParsesOutputs_WithDescriptions()
    {
        const string outputsTf = """
        output "vpc_id" {
          value       = aws_vpc.main.id
          description = "The VPC identifier"
        }

        output "subnet_ids" {
          value = aws_subnet.main[*].id
        }
        """;

        var result = await _extractor.ExtractAsync(BuildArchive(
            ("main.tf", "resource \"aws_vpc\" \"main\" {}"),
            ("outputs.tf", outputsTf)));

        Assert.Equal(2, result.Outputs.Count);
        Assert.Equal("The VPC identifier", result.Outputs.Single(o => o.Name == "vpc_id").Description);
        Assert.Null(result.Outputs.Single(o => o.Name == "subnet_ids").Description);
    }

    [Fact]
    public async Task Extract_ParsesAllRequiredProviders()
    {
        const string versionsTf = """
        terraform {
          required_providers {
            aws = {
              source  = "hashicorp/aws"
              version = "~> 5.0"
            }
            google = {
              source  = "hashicorp/google"
              version = "~> 5.0"
            }
          }
        }
        """;

        var result = await _extractor.ExtractAsync(BuildArchive(("main.tf", versionsTf)));

        Assert.Contains("aws", result.RequiredProviders);
        Assert.Contains("google", result.RequiredProviders);
    }

    [Fact]
    public async Task Extract_ParsesResourceTypes_Deduplicated()
    {
        const string mainTf = """
        resource "aws_instance" "web" {}
        resource "aws_instance" "db" {}
        resource "aws_s3_bucket" "assets" {}
        """;

        var result = await _extractor.ExtractAsync(BuildArchive(("main.tf", mainTf)));

        Assert.Equal(new[] { "aws_instance", "aws_s3_bucket" }, result.ResourceTypes);
    }

    [Fact]
    public async Task Extract_IgnoresCommentedOutBlocks()
    {
        const string mainTf = """
        resource "aws_instance" "web" {}
        # resource "aws_commented" "x" {}
        /* variable "ignored" { type = string } */
        variable "real" { type = string }
        """;

        var result = await _extractor.ExtractAsync(BuildArchive(("main.tf", mainTf)));

        Assert.DoesNotContain("aws_commented", result.ResourceTypes);
        Assert.DoesNotContain(result.InputVariables, v => v.Name == "ignored");
        Assert.Contains(result.InputVariables, v => v.Name == "real");
    }

    // ---- 14.3: README extraction ----

    [Fact]
    public async Task Extract_ReturnsReadmeContent_WhenPresent()
    {
        const string readme = "# My Module\n\nUsage instructions here.";

        var result = await _extractor.ExtractAsync(BuildArchive(
            ("main.tf", "resource \"aws_vpc\" \"main\" {}"),
            ("README.md", readme)));

        Assert.Equal(readme, result.Readme);
    }

    [Fact]
    public async Task Extract_ReadmeIsNull_WhenAbsent()
    {
        var result = await _extractor.ExtractAsync(BuildArchive(("main.tf", "resource \"aws_vpc\" \"main\" {}")));

        Assert.Null(result.Readme);
    }

    // ---- 13.2: valid root module validation ----

    [Fact]
    public async Task Extract_Throws_WhenNoTfFilePresent()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _extractor.ExtractAsync(BuildArchive(("README.md", "# no terraform here"))));

        Assert.Contains("root module", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Extract_Throws_WhenTfFileOnlyInSubdirectory()
    {
        // .tf files exist but not at the archive root, so this is not a valid root module.
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => _extractor.ExtractAsync(BuildArchive(
                ("examples/basic/main.tf", "resource \"aws_vpc\" \"main\" {}"))));

        Assert.Contains("root module", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Extract_Succeeds_WithRootTfFile_EvenWhenNamedOtherThanMain()
    {
        var result = await _extractor.ExtractAsync(BuildArchive(("infra.tf", "resource \"aws_vpc\" \"main\" {}")));

        Assert.Contains("aws_vpc", result.ResourceTypes);
    }

    [Fact]
    public async Task Extract_HandlesLeadingDotSlashPaths()
    {
        // tar archives frequently prefix entries with "./".
        var result = await _extractor.ExtractAsync(BuildArchive(
            ("./main.tf", "resource \"aws_vpc\" \"main\" {}"),
            ("./README.md", "# readme")));

        Assert.Contains("aws_vpc", result.ResourceTypes);
        Assert.Equal("# readme", result.Readme);
    }

    // ---- helpers ----

    private static Stream BuildArchive(params (string Path, string Content)[] files)
    {
        var tarBuffer = new MemoryStream();
        using (var writer = new TarWriter(tarBuffer, leaveOpen: true))
        {
            foreach (var (path, content) in files)
            {
                var bytes = Encoding.UTF8.GetBytes(content);
                var entry = new PaxTarEntry(TarEntryType.RegularFile, path)
                {
                    DataStream = new MemoryStream(bytes)
                };
                writer.WriteEntry(entry);
            }
        }

        tarBuffer.Position = 0;

        var gzipBuffer = new MemoryStream();
        using (var gzip = new GZipStream(gzipBuffer, CompressionMode.Compress, leaveOpen: true))
        {
            tarBuffer.CopyTo(gzip);
        }

        gzipBuffer.Position = 0;
        return gzipBuffer;
    }
}
