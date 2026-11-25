using System.Text.Json;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Feature: visual-infra-studio, Property 18: Generated output is terraform fmt-stable
///
/// *For any* design, the generated Terraform is idempotent under formatting: formatting the
/// generated output again produces byte-identical output (i.e., generation already yields
/// canonical <c>terraform fmt</c> form).
///
/// Validates: Requirements 7.6, 8.8.
///
/// The test drives the real <see cref="HclGenerator"/> / <see cref="TerraformFormatter"/>
/// (tasks 2.1/2.2) over randomized designs across every generation mode (separate/single file,
/// module packaging, backend config) and asserts that re-formatting each generated file yields
/// the exact same bytes.
/// </summary>
public class TerraformFmtStabilityPropertyTests
{
    private static HclGenerator NewGenerator()
        => new(new ResourceSchemaProvider(), new TerraformFormatter(), NullLogger<HclGenerator>.Instance);

    private static readonly TerraformFormatter Formatter = new();

    // Recognized resource types the generator understands; keeps designs realistic.
    private static readonly string[] ResourceTypes =
    {
        "aws_vpc", "aws_subnet", "aws_security_group", "aws_instance", "aws_s3_bucket",
        "aws_db_instance", "aws_lambda_function", "aws_iam_role", "aws_sqs_queue",
        "aws_sns_topic", "aws_lb", "aws_route_table", "aws_internet_gateway",
        "aws_nat_gateway", "aws_dynamodb_table",
    };

    private const string EdgeReference = "reference";
    private const string EdgeDependency = "dependency";

    // Feature: visual-infra-studio, Property 18: Generated output is terraform fmt-stable
    [Property(MaxTest = 100)]
    [Trait("Feature", "visual-infra-studio")]
    [Trait("Property", "18")]
    public FsCheck.Property GeneratedOutputIsTerraformFmtStable()
    {
        return Prop.ForAll(Arb.From(DesignGen()), design =>
        {
            var generator = NewGenerator();
            var result = generator.Generate(design.Nodes, design.Edges, design.Options);

            foreach (var (fileName, content) in result.Files)
            {
                var reformatted = Formatter.Format(content);
                if (!string.Equals(reformatted, content, StringComparison.Ordinal))
                {
                    return false
                        .Label($"File '{fileName}' is not fmt-stable.\n" +
                               $"--- generated ---\n{content}\n" +
                               $"--- reformatted ---\n{reformatted}\n");
                }
            }

            return true.ToProperty();
        });
    }

    // ---------------------------------------------------------------------------------------
    // Generators
    // ---------------------------------------------------------------------------------------

    private sealed record Design(List<DesignNode> Nodes, List<DesignEdge> Edges, HclGenerationOptions Options);

    private static Gen<Design> DesignGen() =>
        from nodes in NodeSpecsGen()
        from edges in EdgesGen(nodes)
        from options in OptionsGen()
        select new Design(nodes, edges, options);

    /// <summary>1..6 nodes with recognized types, valid unique names, and varied configs.</summary>
    private static Gen<List<DesignNode>> NodeSpecsGen() =>
        from count in Gen.Choose(1, 6)
        from types in Gen.ArrayOf(Gen.Elements(ResourceTypes), count)
        from configs in Gen.ArrayOf(ConfigJsonGen(), count)
        select Enumerable.Range(0, count)
            .Select(i => new DesignNode
            {
                Id = Guid.NewGuid(),
                DesignId = Guid.Empty,
                ResourceType = types[i],
                Label = $"node_{i}",
                TerraformName = $"res_{i}",
                ConfigJson = configs[i],
            })
            .ToList();

    /// <summary>0..8 edges between distinct nodes, split across reference and dependency types.</summary>
    private static Gen<List<DesignEdge>> EdgesGen(List<DesignNode> nodes)
    {
        if (nodes.Count < 2)
        {
            return Gen.Constant(new List<DesignEdge>());
        }

        var edgeGen =
            from srcIdx in Gen.Choose(0, nodes.Count - 1)
            from offset in Gen.Choose(1, nodes.Count - 1)
            from edgeType in Gen.Elements(EdgeReference, EdgeDependency)
            select new DesignEdge
            {
                Id = Guid.NewGuid(),
                DesignId = Guid.Empty,
                SourceNodeId = nodes[srcIdx].Id,
                TargetNodeId = nodes[(srcIdx + offset) % nodes.Count].Id, // distinct from source
                EdgeType = edgeType,
            };

        return from n in Gen.Choose(0, 8)
               from edges in Gen.ArrayOf(edgeGen, n)
               select edges.ToList();
    }

    private static Gen<HclGenerationOptions> OptionsGen() =>
        from separateFiles in Gen.Elements(true, false)
        from asModule in Gen.Elements(true, false)
        from withBackend in Gen.Elements(true, false)
        select new HclGenerationOptions(
            SeparateFiles: separateFiles,
            AsModule: asModule,
            Backend: withBackend
                ? new BackendConfig("s3", new Dictionary<string, string>
                {
                    ["bucket"] = "tf-state",
                    ["key"] = "studio/main.tfstate",
                    ["region"] = "us-east-1",
                })
                : null);

    /// <summary>A config object with 0..5 varied properties, sometimes including a nested tags block.</summary>
    private static Gen<string> ConfigJsonGen() =>
        from entryCount in Gen.Choose(0, 5)
        from keys in Gen.ArrayOf(IdentifierGen(), entryCount)
        from values in Gen.ArrayOf(ConfigValueGen(), entryCount)
        from includeTags in Gen.Elements(true, false)
        from tags in TagsGen()
        select BuildConfigJson(keys, values, includeTags, tags);

    private static string BuildConfigJson(string[] keys, object?[] values, bool includeTags, Dictionary<string, string> tags)
    {
        var map = new Dictionary<string, object?>(StringComparer.Ordinal);
        for (var i = 0; i < keys.Length && i < values.Length; i++)
        {
            map[keys[i]] = values[i]; // duplicate keys collapse, which is fine
        }

        if (includeTags && tags.Count > 0)
        {
            map["tags"] = tags;
        }

        return JsonSerializer.Serialize(map);
    }

    /// <summary>Valid HCL identifiers so values survive generation rather than being skipped.</summary>
    private static Gen<string> IdentifierGen() =>
        from lead in Gen.Elements("abcdefghijklmnopqrstuvwxyz".ToCharArray())
        from len in Gen.Choose(0, 10)
        from rest in Gen.ArrayOf(Gen.Elements("abcdefghijklmnopqrstuvwxyz0123456789_".ToCharArray()), len)
        select lead + new string(rest);

    /// <summary>String/number/bool/array values, including strings that stress the escaper.</summary>
    private static Gen<object?> ConfigValueGen() =>
        Gen.OneOf(
            StringValueGen().Select(s => (object?)s),
            Gen.Choose(0, 65535).Select(n => (object?)n),
            Gen.Elements(true, false).Select(b => (object?)b),
            StringArrayGen().Select(a => (object?)a),
            IntArrayGen().Select(a => (object?)a));

    private static Gen<string[]> StringArrayGen() =>
        from n in Gen.Choose(0, 3)
        from items in Gen.ArrayOf(StringValueGen(), n)
        select items;

    private static Gen<object[]> IntArrayGen() =>
        from n in Gen.Choose(0, 3)
        from items in Gen.ArrayOf(Gen.Choose(0, 1000), n)
        select items.Cast<object>().ToArray();

    /// <summary>Strings including tricky content: quotes, backslashes, interpolation/directive markers, whitespace.</summary>
    private static Gen<string> StringValueGen() =>
        Gen.Elements(
            "simple",
            "with space",
            "10.0.0.0/16",
            "quote\"inside",
            "back\\slash",
            "interp${aws_vpc.main.id}",
            "directive%{if true}",
            "line\nbreak",
            "tab\ttab",
            "trailing   ",
            "");

    private static Gen<Dictionary<string, string>> TagsGen() =>
        from count in Gen.Choose(0, 3)
        from keys in Gen.ArrayOf(IdentifierGen(), count)
        from vals in Gen.ArrayOf(StringValueGen(), count)
        select BuildTagMap(keys, vals);

    private static Dictionary<string, string> BuildTagMap(string[] keys, string[] vals)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < keys.Length && i < vals.Length; i++)
        {
            map[keys[i]] = vals[i];
        }
        return map;
    }
}
