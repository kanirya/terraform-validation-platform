using System.Text.RegularExpressions;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.Tests.Property;

// Feature: visual-infra-studio, Property 16: Generation emits one resource block per node with correct references
//
// For any design of recognized resource types, generation emits exactly one resource block per node;
// every edge representing a reference emits a Terraform interpolation (<type>.<name>.<attr>) from the
// referencing resource rather than a literal value; and every dependency-only edge emits a
// corresponding depends_on entry.
//
// Component under test: TerraformValidation.Infrastructure.Services.HclGenerator.Generate (task 2.1).
//
// **Validates: Requirements 7.1, 7.3, 7.4**
public class HclGenerationOneBlockPerNodePropertyTests
{
    private static HclGenerator NewGenerator()
        => new(new ResourceSchemaProvider(), new TerraformFormatter(), NullLogger<HclGenerator>.Instance);

    /// <summary>
    /// A source-to-target reference that the generator maps to an inline interpolation in the
    /// *source* block. Only Direct/List mappings whose reference type equals the target type are
    /// used, so the emitted token is exactly <c>{TargetType}.{targetName}.{RefAttr}</c> and no
    /// extra synthesized resources (routes, subnet groups, event-source mappings) appear. This
    /// keeps "exactly one block per node" and "interpolation, not literal" both checkable.
    /// </summary>
    private sealed record RefPair(string SourceType, string TargetType, string AttrName, string RefAttr, bool IsList);

    // Curated from HclGenerator's reference mapping table: Direct/List styles only, ReferenceType == TargetType.
    private static readonly RefPair[] ReferencePairs =
    {
        new("aws_instance", "aws_subnet", "subnet_id", "id", false),
        new("aws_instance", "aws_security_group", "vpc_security_group_ids", "id", true),
        new("aws_subnet", "aws_vpc", "vpc_id", "id", false),
        new("aws_security_group", "aws_vpc", "vpc_id", "id", false),
        new("aws_internet_gateway", "aws_vpc", "vpc_id", "id", false),
        new("aws_nat_gateway", "aws_subnet", "subnet_id", "id", false),
        new("aws_db_instance", "aws_security_group", "vpc_security_group_ids", "id", true),
        new("aws_lb", "aws_subnet", "subnets", "id", true),
        new("aws_lb", "aws_security_group", "security_groups", "id", true),
        new("aws_route_table", "aws_vpc", "vpc_id", "id", false),
        new("aws_ecs_service", "aws_ecs_cluster", "cluster", "arn", false),
        new("aws_lambda_function", "aws_iam_role", "role", "arn", false),
    };

    // Recognized resource types used for dependency-only edges (any recognized types are valid; a
    // dependency edge only ever yields a depends_on entry and never a synthesized resource).
    private static readonly string[] DependencyTypes =
    {
        "aws_s3_bucket", "aws_vpc", "aws_sqs_queue", "aws_sns_topic",
        "aws_dynamodb_table", "aws_iam_role", "aws_instance", "aws_lambda_function",
    };

    private abstract record ConnSpec;
    private sealed record RefConn(RefPair Pair) : ConnSpec;
    private sealed record DepConn(string SourceType, string TargetType) : ConnSpec;

    private static Gen<ConnSpec> ConnGen() =>
        Gen.OneOf(
            Gen.Elements(ReferencePairs).Select(p => (ConnSpec)new RefConn(p)),
            (from s in Gen.Elements(DependencyTypes)
             from t in Gen.Elements(DependencyTypes)
             select (ConnSpec)new DepConn(s, t)));

    // A design is a list of independent connections; the empty list (an empty design) is included.
    private static Gen<List<ConnSpec>> ScenarioGen() =>
        Gen.ListOf(ConnGen()).Select(items => items.ToList());

    [Property(MaxTest = 100)]
    public FsCheck.Property Generation_EmitsOneBlockPerNode_WithReferencesAndDependsOn()
    {
        return Prop.ForAll(Arb.From(ScenarioGen()), conns =>
        {
            // --- Build the design: each connection contributes two freshly named nodes and one edge. ---
            var designId = Guid.NewGuid();
            var nodes = new List<DesignNode>();
            var edges = new List<DesignEdge>();
            var refExpectations = new List<(string SourceType, string SourceName, string TargetType, string TargetName, RefPair Pair)>();
            var depExpectations = new List<(string SourceType, string SourceName, string TargetType, string TargetName)>();
            var index = 0;

            DesignNode NewNode(string type)
            {
                var name = $"r{index++}"; // matches ^[a-z][a-z0-9_]*$, so SanitizeName leaves it unchanged
                var node = new DesignNode
                {
                    Id = Guid.NewGuid(),
                    DesignId = designId,
                    ResourceType = type,
                    Label = name,
                    TerraformName = name,
                    ConfigJson = "{}",
                };
                nodes.Add(node);
                return node;
            }

            foreach (var conn in conns)
            {
                switch (conn)
                {
                    case RefConn r:
                    {
                        var src = NewNode(r.Pair.SourceType);
                        var tgt = NewNode(r.Pair.TargetType);
                        edges.Add(new DesignEdge
                        {
                            Id = Guid.NewGuid(),
                            DesignId = designId,
                            SourceNodeId = src.Id,
                            TargetNodeId = tgt.Id,
                            EdgeType = "reference",
                        });
                        refExpectations.Add((src.ResourceType, src.TerraformName, tgt.ResourceType, tgt.TerraformName, r.Pair));
                        break;
                    }

                    case DepConn d:
                    {
                        var src = NewNode(d.SourceType);
                        var tgt = NewNode(d.TargetType);
                        edges.Add(new DesignEdge
                        {
                            Id = Guid.NewGuid(),
                            DesignId = designId,
                            SourceNodeId = src.Id,
                            TargetNodeId = tgt.Id,
                            EdgeType = "dependency",
                        });
                        depExpectations.Add((src.ResourceType, src.TerraformName, tgt.ResourceType, tgt.TerraformName));
                        break;
                    }
                }
            }

            var main = NewGenerator().Generate(nodes, edges).Files["main.tf"];
            var collapsed = CollapseSpaces(main);

            // (a) Requirement 7.1: exactly one resource block per node, and no others.
            Assert.Equal(nodes.Count, CountOccurrences(main, "resource \""));
            foreach (var node in nodes)
            {
                var header = $"resource \"{node.ResourceType}\" \"{node.TerraformName}\"";
                Assert.Equal(1, CountOccurrences(main, header));
            }

            // (b) Requirement 7.3: each reference edge emits an interpolation in the referencing
            //     (source) block, never a literal.
            foreach (var e in refExpectations)
            {
                var block = ExtractBlock(main, $"resource \"{e.SourceType}\" \"{e.SourceName}\"");
                var collapsedBlock = CollapseSpaces(block);
                var token = $"{e.TargetType}.{e.TargetName}.{e.Pair.RefAttr}";
                var expectedLine = e.Pair.IsList
                    ? $"{e.Pair.AttrName} = [{token}]"
                    : $"{e.Pair.AttrName} = {token}";

                Assert.Contains(expectedLine, collapsedBlock);
                // The reference is an interpolation, not a quoted literal value.
                Assert.DoesNotContain($"\"{token}\"", block);
            }

            // (c) Requirement 7.4: each dependency-only edge emits a depends_on entry in the source block.
            foreach (var e in depExpectations)
            {
                var block = ExtractBlock(main, $"resource \"{e.SourceType}\" \"{e.SourceName}\"");
                var collapsedBlock = CollapseSpaces(block);
                Assert.Contains($"depends_on = [{e.TargetType}.{e.TargetName}]", collapsedBlock);
            }

            return true;
        });
    }

    // --- Helpers ---

    /// <summary>Collapses runs of spaces to a single space so assertions tolerate
    /// <c>terraform fmt</c>-style '=' alignment padding (newlines are preserved).</summary>
    private static string CollapseSpaces(string content)
        => Regex.Replace(content, " {2,}", " ");

    private static int CountOccurrences(string haystack, string needle)
    {
        var count = 0;
        var i = 0;
        while ((i = haystack.IndexOf(needle, i, StringComparison.Ordinal)) != -1)
        {
            count++;
            i += needle.Length;
        }
        return count;
    }

    /// <summary>Returns the resource block beginning at <paramref name="header"/> up to and
    /// including its closing brace line. Blocks generated here are flat (empty config, so no
    /// nested braces), so the first line consisting solely of '}' terminates the block.</summary>
    private static string ExtractBlock(string content, string header)
    {
        var start = content.IndexOf(header, StringComparison.Ordinal);
        Assert.NotEqual(-1, start);
        var end = content.IndexOf("\n}", start, StringComparison.Ordinal);
        return end == -1 ? content[start..] : content[start..(end + 2)];
    }
}
