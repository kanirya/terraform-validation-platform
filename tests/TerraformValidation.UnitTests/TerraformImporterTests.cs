using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for <see cref="TerraformImporter"/> and <see cref="HclParser"/>: resource-to-node
/// mapping, interpolation/depends_on edge mapping, unrecognized-type preservation, and located
/// abort on invalid HCL. Covers Requirements 8.1, 8.2, 8.3, 8.4, 8.5.
/// </summary>
public class TerraformImporterTests
{
    private static TerraformImporter NewImporter()
    {
        var schemaProvider = new ResourceSchemaProvider();
        var generator = new HclGenerator(schemaProvider, new TerraformFormatter(), NullLogger<HclGenerator>.Instance);
        return new(schemaProvider, generator, NullLogger<TerraformImporter>.Instance);
    }

    // --- Requirement 8.1: one node per resource block with mapped config ---

    [Fact]
    public void Import_CreatesOneNodePerResourceBlock_WithConfig()
    {
        const string hcl = """
            resource "aws_vpc" "main" {
              cidr_block = "10.0.0.0/16"
            }

            resource "aws_s3_bucket" "assets" {
              bucket = "my-assets"
            }
            """;

        var result = NewImporter().Import(hcl);

        Assert.True(result.Success);
        Assert.Null(result.Error);
        Assert.Equal(2, result.Nodes.Count);

        var vpc = Assert.Single(result.Nodes, n => n.ResourceType == "aws_vpc");
        Assert.Equal("main", vpc.TerraformName);
        var config = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(vpc.ConfigJson)!;
        Assert.Equal("10.0.0.0/16", config["cidr_block"].GetString());
    }

    // --- Requirement 8.2: interpolation becomes a reference edge (not a literal) ---

    [Fact]
    public void Import_Interpolation_CreatesReferenceEdge_AndDropsFromConfig()
    {
        const string hcl = """
            resource "aws_vpc" "main" {
              cidr_block = "10.0.0.0/16"
            }

            resource "aws_subnet" "web" {
              cidr_block = "10.0.1.0/24"
              vpc_id     = aws_vpc.main.id
            }
            """;

        var result = NewImporter().Import(hcl);

        Assert.True(result.Success);
        var vpc = result.Nodes.Single(n => n.ResourceType == "aws_vpc");
        var subnet = result.Nodes.Single(n => n.ResourceType == "aws_subnet");

        var edge = Assert.Single(result.Edges);
        Assert.Equal(DesignEdgeType.Reference, edge.EdgeType);
        Assert.Equal(subnet.Id, edge.SourceNodeId);
        Assert.Equal(vpc.Id, edge.TargetNodeId);

        // The interpolated attribute is represented as an edge, not a literal config value.
        var subnetConfig = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(subnet.ConfigJson)!;
        Assert.False(subnetConfig.ContainsKey("vpc_id"));
    }

    [Fact]
    public void Import_ListOfInterpolations_CreatesEdgePerReference()
    {
        const string hcl = """
            resource "aws_subnet" "a" { cidr_block = "10.0.1.0/24" }
            resource "aws_subnet" "b" { cidr_block = "10.0.2.0/24" }
            resource "aws_lb" "web" {
              subnets = [aws_subnet.a.id, aws_subnet.b.id]
            }
            """;

        var result = NewImporter().Import(hcl);

        Assert.True(result.Success);
        var lb = result.Nodes.Single(n => n.ResourceType == "aws_lb");
        var lbEdges = result.Edges.Where(e => e.SourceNodeId == lb.Id).ToList();
        Assert.Equal(2, lbEdges.Count);
        Assert.All(lbEdges, e => Assert.Equal(DesignEdgeType.Reference, e.EdgeType));
    }

    // --- Requirement 8.3: depends_on becomes a dependency edge ---

    [Fact]
    public void Import_DependsOn_CreatesDependencyEdge()
    {
        const string hcl = """
            resource "aws_sqs_queue" "events" {
              name = "events"
            }

            resource "aws_s3_bucket" "assets" {
              bucket     = "my-assets"
              depends_on = [aws_sqs_queue.events]
            }
            """;

        var result = NewImporter().Import(hcl);

        Assert.True(result.Success);
        var queue = result.Nodes.Single(n => n.ResourceType == "aws_sqs_queue");
        var bucket = result.Nodes.Single(n => n.ResourceType == "aws_s3_bucket");

        var edge = Assert.Single(result.Edges);
        Assert.Equal(DesignEdgeType.Dependency, edge.EdgeType);
        Assert.Equal(bucket.Id, edge.SourceNodeId);
        Assert.Equal(queue.Id, edge.TargetNodeId);

        var bucketConfig = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(bucket.ConfigJson)!;
        Assert.False(bucketConfig.ContainsKey("depends_on"));
    }

    // --- Requirement 8.4: unrecognized resource types import as flagged generic nodes ---

    [Fact]
    public void Import_UnrecognizedType_PreservesRawConfig_AndFlagsNode()
    {
        const string hcl = """
            resource "aws_totally_unknown_thing" "widget" {
              some_setting = "value"
              count_setting = 3
            }
            """;

        var result = NewImporter().Import(hcl);

        Assert.True(result.Success);
        var node = Assert.Single(result.Nodes);
        Assert.Equal("aws_totally_unknown_thing", node.ResourceType);

        var config = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(node.ConfigJson)!;
        Assert.True(config[TerraformImporter.UnrecognizedMarkerKey].GetBoolean());
        Assert.Equal("value", config["some_setting"].GetString());
        Assert.Equal(3, config["count_setting"].GetInt32());

        var warning = Assert.Single(result.Warnings);
        Assert.Equal("aws_totally_unknown_thing", warning.ResourceType);
    }

    // --- Requirement 8.5: invalid HCL aborts with a located error and no partial state ---

    [Fact]
    public void Import_InvalidHcl_AbortsWithLocatedError_AndNoNodes()
    {
        const string hcl = """
            resource "aws_vpc" "main" {
              cidr_block = "10.0.0.0/16"
            """; // missing closing brace

        var result = NewImporter().Import(hcl);

        Assert.False(result.Success);
        Assert.NotNull(result.Error);
        Assert.Empty(result.Nodes);
        Assert.Empty(result.Edges);
        Assert.True(result.Error!.Line >= 1);
        Assert.True(result.Error.Column >= 1);
    }

    [Fact]
    public void Import_HandlesCommentsTagsAndNestedObjects()
    {
        const string hcl = """
            # a leading comment
            resource "aws_instance" "web" {
              instance_type = "t3.micro" // inline comment
              tags = {
                Name = "web"
                Env  = "prod"
              }
            }
            """;

        var result = NewImporter().Import(hcl);

        Assert.True(result.Success);
        var node = Assert.Single(result.Nodes);
        var config = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(node.ConfigJson)!;
        Assert.Equal("t3.micro", config["instance_type"].GetString());
        Assert.Equal(JsonValueKind.Object, config["tags"].ValueKind);
        Assert.Equal("web", config["tags"].GetProperty("Name").GetString());
    }

    // --- Round-trip smoke test against the generator (design Property 21 direction) ---

    [Fact]
    public void GenerateThenImport_RoundTripsRecognizedNodesAndEdges()
    {
        var generator = new HclGenerator(new ResourceSchemaProvider(), new TerraformFormatter(), NullLogger<HclGenerator>.Instance);

        var vpc = new DesignNode { Id = Guid.NewGuid(), ResourceType = "aws_vpc", Label = "main", TerraformName = "main", ConfigJson = "{\"cidr_block\":\"10.0.0.0/16\"}" };
        var subnet = new DesignNode { Id = Guid.NewGuid(), ResourceType = "aws_subnet", Label = "web", TerraformName = "web", ConfigJson = "{\"cidr_block\":\"10.0.1.0/24\"}" };
        var edge = new DesignEdge { Id = Guid.NewGuid(), SourceNodeId = subnet.Id, TargetNodeId = vpc.Id, EdgeType = DesignEdgeType.Reference };

        var generated = generator.Generate(new List<DesignNode> { vpc, subnet }, new List<DesignEdge> { edge });
        var main = generated.Files["main.tf"];

        var result = NewImporter().Import(main);

        Assert.True(result.Success);
        Assert.Equal(2, result.Nodes.Count);
        var importedVpc = result.Nodes.Single(n => n.ResourceType == "aws_vpc");
        var importedSubnet = result.Nodes.Single(n => n.ResourceType == "aws_subnet");

        var refEdge = Assert.Single(result.Edges, e => e.EdgeType == DesignEdgeType.Reference);
        Assert.Equal(importedSubnet.Id, refEdge.SourceNodeId);
        Assert.Equal(importedVpc.Id, refEdge.TargetNodeId);
    }
}
