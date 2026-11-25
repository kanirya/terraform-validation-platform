using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for the extended <see cref="HclGenerator"/>: file separation, dependency-edge
/// <c>depends_on</c> emission, sensitive-variable extraction, generation options (module packaging,
/// backend config, single-file mode), partial-generation warnings, and injection-safe encoding.
/// Covers Requirements 7.1, 7.2, 7.3, 7.4, 7.5, 7.9, 7.10, 7.11, 27.1, 27.2.
/// </summary>
public class HclGeneratorTests
{
    private static HclGenerator NewGenerator()
        => new(new ResourceSchemaProvider(), new TerraformFormatter(), NullLogger<HclGenerator>.Instance);

    private static DesignNode Node(string type, string name, string configJson = "{}", Guid? id = null) => new()
    {
        Id = id ?? Guid.NewGuid(),
        DesignId = Guid.NewGuid(),
        ResourceType = type,
        Label = name,
        TerraformName = name,
        ConfigJson = configJson
    };

    private static DesignEdge Edge(DesignNode source, DesignNode target, string edgeType) => new()
    {
        Id = Guid.NewGuid(),
        SourceNodeId = source.Id,
        TargetNodeId = target.Id,
        EdgeType = edgeType
    };

    // --- Requirement 7.2 / 7.10: file separation ---

    [Fact]
    public void Generate_SplitsOutputIntoFiveFiles()
    {
        var gen = NewGenerator();
        var vpc = Node("aws_vpc", "main", "{\"cidr_block\":\"10.0.0.0/16\"}");

        var result = gen.Generate(new List<DesignNode> { vpc }, new List<DesignEdge>());

        Assert.Contains("main.tf", result.Files.Keys);
        Assert.Contains("variables.tf", result.Files.Keys);
        Assert.Contains("outputs.tf", result.Files.Keys);
        Assert.Contains("providers.tf", result.Files.Keys);
        Assert.Contains("terraform.tf", result.Files.Keys);

        // Resources live in main.tf; provider config lives in providers.tf.
        Assert.Contains("resource \"aws_vpc\" \"main\"", result.Files["main.tf"]);
        Assert.Contains("provider \"aws\"", result.Files["providers.tf"]);
        Assert.Contains("required_providers", result.Files["providers.tf"]);
        Assert.Contains("required_version", result.Files["terraform.tf"]);
    }

    // --- Requirement 7.1: one resource block per node ---

    [Fact]
    public void Generate_EmitsOneResourceBlockPerNode()
    {
        var gen = NewGenerator();
        var nodes = new List<DesignNode>
        {
            Node("aws_vpc", "main", "{\"cidr_block\":\"10.0.0.0/16\"}"),
            Node("aws_s3_bucket", "assets", "{\"bucket\":\"my-assets\"}")
        };

        var main = gen.Generate(nodes, new List<DesignEdge>()).Files["main.tf"];

        Assert.Equal(1, CountOccurrences(main, "resource \"aws_vpc\" \"main\""));
        Assert.Equal(1, CountOccurrences(main, "resource \"aws_s3_bucket\" \"assets\""));
    }

    // --- Requirement 7.3: reference edges keep interpolation ---

    [Fact]
    public void Generate_ReferenceEdge_EmitsInterpolationNotLiteral()
    {
        var gen = NewGenerator();
        var vpc = Node("aws_vpc", "main", "{\"cidr_block\":\"10.0.0.0/16\"}");
        var subnet = Node("aws_subnet", "web", "{\"cidr_block\":\"10.0.1.0/24\"}");
        var edge = Edge(subnet, vpc, "reference");

        var main = gen.Generate(new List<DesignNode> { vpc, subnet }, new List<DesignEdge> { edge }).Files["main.tf"];

        // Formatting may align the '=' with extra spaces; compare on collapsed whitespace.
        Assert.Contains("vpc_id = aws_vpc.main.id", CollapseSpaces(main));
    }

    // --- Requirement 7.4: dependency edges emit depends_on ---

    [Fact]
    public void Generate_DependencyEdge_EmitsDependsOn()
    {
        var gen = NewGenerator();
        var bucket = Node("aws_s3_bucket", "assets", "{\"bucket\":\"my-assets\"}");
        var queue = Node("aws_sqs_queue", "events", "{\"name\":\"events\"}");
        var edge = Edge(bucket, queue, "dependency");

        var main = gen.Generate(new List<DesignNode> { bucket, queue }, new List<DesignEdge> { edge }).Files["main.tf"];

        Assert.Contains("depends_on = [aws_sqs_queue.events]", main);
    }

    // --- Requirement 7.5 / 27.2: sensitive properties become sensitive variables, never literals ---

    [Fact]
    public void Generate_SensitiveProperty_BecomesSensitiveVariableWithNoLiteral()
    {
        var gen = NewGenerator();
        // Even if a caller smuggles a secret into config, it must never appear as a literal.
        var db = Node("aws_db_instance", "primary",
            "{\"identifier\":\"primary\",\"engine\":\"postgres\",\"username\":\"admin\",\"password\":\"sup3r-secret\"}");

        var result = gen.Generate(new List<DesignNode> { db }, new List<DesignEdge>());
        var main = result.Files["main.tf"];
        var variables = result.Files["variables.tf"];

        // The literal secret is nowhere in the output.
        Assert.DoesNotContain("sup3r-secret", main);
        Assert.DoesNotContain("sup3r-secret", variables);

        // The property is wired to a variable reference and declared sensitive with no default.
        Assert.Contains("password = var.primary_password", CollapseSpaces(main));
        Assert.Contains("variable \"primary_password\"", variables);
        Assert.Contains("sensitive = true", CollapseSpaces(variables));

        var varBlock = ExtractBlock(variables, "variable \"primary_password\"");
        Assert.DoesNotContain("default", varBlock);
    }

    // --- Requirement 7.9: module packaging ---

    [Fact]
    public void Generate_AsModule_OmitsProviderConfigAndBackendFile()
    {
        var gen = NewGenerator();
        var vpc = Node("aws_vpc", "main", "{\"cidr_block\":\"10.0.0.0/16\"}");
        var options = new HclGenerationOptions(AsModule: true);

        var result = gen.Generate(new List<DesignNode> { vpc }, new List<DesignEdge>(), options);

        // Module declares provider requirements but not a provider config block or a root backend file.
        Assert.Contains("required_providers", result.Files["providers.tf"]);
        Assert.DoesNotContain("provider \"aws\"", result.Files["providers.tf"]);
        Assert.False(result.Files.ContainsKey("terraform.tf"));
    }

    // --- Requirement 7.10: backend configuration ---

    [Fact]
    public void Generate_WithBackend_EmitsBackendBlockInTerraformFile()
    {
        var gen = NewGenerator();
        var vpc = Node("aws_vpc", "main", "{\"cidr_block\":\"10.0.0.0/16\"}");
        var backend = new BackendConfig("s3", new Dictionary<string, string>
        {
            ["bucket"] = "tf-state",
            ["key"] = "studio/main.tfstate",
            ["region"] = "us-east-1"
        });
        var options = new HclGenerationOptions(Backend: backend);

        var terraformTf = CollapseSpaces(gen.Generate(new List<DesignNode> { vpc }, new List<DesignEdge>(), options).Files["terraform.tf"]);

        Assert.Contains("backend \"s3\"", terraformTf);
        Assert.Contains("bucket = \"tf-state\"", terraformTf);
        Assert.Contains("key = \"studio/main.tfstate\"", terraformTf);
    }

    // --- Requirement 7.2: single-file mode ---

    [Fact]
    public void Generate_SeparateFilesFalse_ProducesSingleFile()
    {
        var gen = NewGenerator();
        var vpc = Node("aws_vpc", "main", "{\"cidr_block\":\"10.0.0.0/16\"}");
        var options = new HclGenerationOptions(SeparateFiles: false);

        var result = gen.Generate(new List<DesignNode> { vpc }, new List<DesignEdge>(), options);

        Assert.Single(result.Files);
        Assert.Contains("main.tf", result.Files.Keys);
        var content = result.Files["main.tf"];
        Assert.Contains("resource \"aws_vpc\" \"main\"", content);
        Assert.Contains("provider \"aws\"", content);
        Assert.Contains("variable \"region\"", content);
    }

    // --- Requirement 7.11: partial generation with per-node warnings ---

    [Fact]
    public void Generate_UnresolvedRequiredProperty_StillEmitsAndWarnsPerNode()
    {
        var gen = NewGenerator();
        // aws_s3_bucket requires "bucket"; leave it unset.
        var bucket = Node("aws_s3_bucket", "incomplete", "{}");
        var good = Node("aws_vpc", "main", "{\"cidr_block\":\"10.0.0.0/16\"}");

        var result = gen.Generate(new List<DesignNode> { bucket, good }, new List<DesignEdge>());

        // Valid node is still generated.
        Assert.Contains("resource \"aws_vpc\" \"main\"", result.Files["main.tf"]);
        // A warning identifies the node with the unresolved required property.
        Assert.Contains(result.Warnings, w => w.Contains("bucket") && w.Contains("incomplete"));
    }

    // --- Requirement 27.1: injection-safe generation ---

    [Fact]
    public void Generate_MaliciousStringValue_CannotInjectNewBlocks()
    {
        var gen = NewGenerator();
        // Attempt to break out of the string and inject a new attribute/block.
        var payload = "x\"\n  admin = true\n  provisioner \"local-exec\" {";
        var bucket = Node("aws_s3_bucket", "evil",
            $"{{\"bucket\":{System.Text.Json.JsonSerializer.Serialize(payload)}}}");

        var main = gen.Generate(new List<DesignNode> { bucket }, new List<DesignEdge>()).Files["main.tf"];

        // The injected structure must not appear as real HCL.
        Assert.DoesNotContain("provisioner \"local-exec\" {", main);
        Assert.DoesNotContain("\n  admin = true", main);
        // Exactly one resource block was produced.
        Assert.Equal(1, CountOccurrences(main, "resource \"aws_s3_bucket\""));
    }

    [Fact]
    public void Generate_InterpolationMarkerInValue_IsNeutralized()
    {
        var gen = NewGenerator();
        var bucket = Node("aws_s3_bucket", "b", "{\"bucket\":\"${aws_vpc.main.id}\"}");

        var main = gen.Generate(new List<DesignNode> { bucket }, new List<DesignEdge>()).Files["main.tf"];

        // The literal ${...} is escaped to $${...} so it is not evaluated as an interpolation.
        Assert.Contains("$${aws_vpc.main.id}", main);
    }

    [Fact]
    public void Generate_MaliciousResourceName_IsSanitized()
    {
        var gen = NewGenerator();
        var node = Node("aws_vpc", "main\" \"pwn", "{\"cidr_block\":\"10.0.0.0/16\"}");

        var main = gen.Generate(new List<DesignNode> { node }, new List<DesignEdge>()).Files["main.tf"];

        // Illegal characters in the name are replaced; the header stays a single valid block.
        Assert.Equal(1, CountOccurrences(main, "resource \"aws_vpc\""));
        Assert.DoesNotContain("\" \"pwn", main);
    }

    // --- Helpers ---

    /// <summary>Collapses runs of spaces to a single space so assertions are tolerant of
    /// <c>terraform fmt</c>-style '=' alignment padding.</summary>
    private static string CollapseSpaces(string content)
        => Regex.Replace(content, " {2,}", " ");

    private static int CountOccurrences(string haystack, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = haystack.IndexOf(needle, index, StringComparison.Ordinal)) != -1)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }

    private static string ExtractBlock(string content, string header)
    {
        var start = content.IndexOf(header, StringComparison.Ordinal);
        if (start == -1) return string.Empty;
        var end = content.IndexOf('}', start);
        return end == -1 ? content[start..] : content[start..(end + 1)];
    }
}
