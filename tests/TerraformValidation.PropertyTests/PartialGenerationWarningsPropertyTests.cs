using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: visual-infra-studio, Property 19: Partial generation preserves valid nodes and warns on unresolved
///
/// For any design containing nodes with unresolved required properties, generation still emits
/// blocks for all other nodes and returns a warning identifying each node that has unresolved
/// required properties.
///
/// Component: <see cref="HclGenerator"/> (partial-generation mode).
/// Validates: Requirements 7.11
/// </summary>
public class PartialGenerationWarningsPropertyTests
{
    private static HclGenerator NewGenerator()
        => new(new ResourceSchemaProvider(), new TerraformFormatter(), NullLogger<HclGenerator>.Instance);

    // Resource types whose schema declares at least one REQUIRED property that has no default,
    // is not extracted to a variable, and is not sensitive. With an empty config, that property
    // is therefore unresolved and must produce a per-node warning.
    private static readonly string[] UnresolvedTypes =
    {
        "aws_s3_bucket",      // bucket
        "aws_ecs_cluster",    // name
        "aws_security_group", // name
        "aws_dynamodb_table", // name, hash_key
        "aws_subnet",         // cidr_block
        "aws_iam_role",       // name
        "aws_iam_policy",     // name
    };

    // Resource types that generate cleanly from an empty config: every required property either
    // has a default (aws_vpc.cidr_block) or the type declares no required properties at all.
    private static readonly string[] ValidTypes =
    {
        "aws_vpc",              // cidr_block has a default
        "aws_internet_gateway", // no required properties
        "aws_route_table",      // no required properties
    };

    private sealed record NodeSpec(string ResourceType, bool Unresolved);

    private sealed record Scenario(IReadOnlyList<NodeSpec> Nodes);

    // A design that always contains at least one node with an unresolved required property,
    // mixed with zero or more nodes that generate cleanly.
    private static Gen<Scenario> ScenarioGen() =>
        from unresolvedCount in Gen.Choose(1, 5)
        from validCount in Gen.Choose(0, 5)
        from unresolved in Gen.ListOf(Gen.Elements(UnresolvedTypes).Select(t => new NodeSpec(t, true)), unresolvedCount)
        from valid in Gen.ListOf(Gen.Elements(ValidTypes).Select(t => new NodeSpec(t, false)), validCount)
        select new Scenario(unresolved.Concat(valid).ToList());

    [Property(MaxTest = 200)]
    [Trait("Category", "PropertyBasedTest")]
    [Trait("Property", "Property 19")]
    public Property PartialGeneration_PreservesEveryNode_AndWarnsOncePerUnresolvedNode()
    {
        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            var gen = NewGenerator();
            var designId = Guid.NewGuid();

            // Build nodes with unique Terraform names so each node's block header and each warning
            // identifier ("{type}.{name}") uniquely identifies exactly one node. Empty config means
            // unresolved-type nodes have missing required properties.
            var nodes = new List<DesignNode>();
            for (var i = 0; i < scenario.Nodes.Count; i++)
            {
                var spec = scenario.Nodes[i];
                nodes.Add(new DesignNode
                {
                    Id = Guid.NewGuid(),
                    DesignId = designId,
                    ResourceType = spec.ResourceType,
                    Label = $"node_{i}",
                    TerraformName = $"res_{i}",
                    ConfigJson = "{}"
                });
            }

            var result = gen.Generate(nodes, new List<DesignEdge>());
            var main = result.Files["main.tf"];
            var warnings = result.Warnings;

            // 1) Generation still emits a resource block for EVERY node (valid ones are preserved
            //    even though sibling nodes are unresolved).
            var allBlocksEmitted = true;
            for (var i = 0; i < scenario.Nodes.Count; i++)
            {
                var header = $"resource \"{scenario.Nodes[i].ResourceType}\" \"res_{i}\" {{";
                if (!main.Contains(header, StringComparison.Ordinal))
                {
                    allBlocksEmitted = false;
                    break;
                }
            }

            // 2) Each node with unresolved required properties is identified by a warning.
            var everyUnresolvedWarned = true;
            // 3) No valid node is falsely reported as having a missing required property.
            var noValidNodeFalselyWarned = true;

            for (var i = 0; i < scenario.Nodes.Count; i++)
            {
                var spec = scenario.Nodes[i];
                var identifier = $"{spec.ResourceType}.res_{i}";

                var warnedAsMissing = warnings.Any(w =>
                    w.Contains("Required property", StringComparison.Ordinal) &&
                    w.Contains(identifier, StringComparison.Ordinal));

                if (spec.Unresolved && !warnedAsMissing)
                {
                    everyUnresolvedWarned = false;
                }

                if (!spec.Unresolved && warnedAsMissing)
                {
                    noValidNodeFalselyWarned = false;
                }
            }

            return (allBlocksEmitted && everyUnresolvedWarned && noValidNodeFalselyWarned)
                .Label(
                    $"nodes={scenario.Nodes.Count} " +
                    $"allBlocksEmitted={allBlocksEmitted} " +
                    $"everyUnresolvedWarned={everyUnresolvedWarned} " +
                    $"noValidNodeFalselyWarned={noValidNodeFalselyWarned} " +
                    $"warnings=[{string.Join(" | ", warnings)}]");
        });
    }
}
