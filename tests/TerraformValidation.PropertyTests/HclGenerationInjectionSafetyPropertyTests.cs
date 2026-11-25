using System.Text;
using System.Text.Json.Nodes;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: visual-infra-studio, Property 49: Generation is injection-safe
///
/// For any configuration whose values contain HCL metacharacters (quotes, braces, interpolation
/// syntax, newlines), the generated Terraform parses to a structure with exactly the block and
/// attribute shape implied by the design — user-provided values can never introduce additional
/// blocks or attributes.
///
/// Component under test: <see cref="HclGenerator.Generate(List{DesignNode}, List{DesignEdge})"/>
/// and its string-escaping / identifier-validation helpers.
///
/// Oracle — structural invariance under adversarial substitution:
///   The generator is run twice over the SAME design shape (same node identities, resource types,
///   Terraform names, config keys, value kinds, array lengths, and nested object keys). The only
///   difference is the content of the leaf string values: the "benign" run uses a metacharacter-free
///   sentinel, while the "adversarial" run substitutes a payload seeded with quotes, <c>${...}</c>,
///   <c>%{...}</c>, braces, backslashes, and newlines (the <c>genAdversarialConfig</c> strategy).
///
///   A structural skeleton is extracted from each output by erasing the *contents* of every string
///   literal (honoring HCL <c>\"</c> / <c>\\</c> escaping) while keeping the surrounding block
///   headers, attribute identifiers, and braces. If escaping is correct, adversarial content stays
///   confined inside string literals, so the two skeletons must be byte-for-byte identical. Any
///   injected block or attribute would appear in the adversarial skeleton and break the equality.
///
/// Additional structural checks on the adversarial output: braces balance, and the number of
/// top-level resource headers equals the node count (no design has edges here, so the generator
/// never synthesizes additional resources).
///
/// Validates: Requirements 27.1, 27.5
/// </summary>
public class HclGenerationInjectionSafetyPropertyTests
{
    private static HclGenerator NewGenerator()
        => new(new ResourceSchemaProvider(), new TerraformFormatter(), NullLogger<HclGenerator>.Instance);

    // Recognized resource types keep the design realistic; the property is about VALUES, so node
    // Terraform names are fixed/benign across both runs.
    private static readonly string[] ResourceTypes =
        { "aws_vpc", "aws_s3_bucket", "aws_instance", "aws_subnet", "aws_security_group", "aws_lb" };

    // Generic, valid-identifier config keys that are not special-cased (no "tags") and are not
    // sensitive/variable schema properties, so their string values are emitted as HCL literals —
    // exactly where escaping must hold.
    private static readonly string[] KeyPool =
        { "note", "value1", "value2", "meta", "extra", "config_a", "config_b", "label_text" };

    // Fragments seeded into adversarial payloads: every one is an attempt to break out of a string
    // literal and inject structure (new attributes, blocks, interpolations, directives, comments).
    private static readonly string[] NastyFragments =
    {
        "\"", "${var.secret}", "%{ for x in y }", "{", "}", "\n", "\r", "\t", "\\",
        "# comment", "/*", "*/", "]", "[", "=",
        "\n  admin = true",
        "\"\n  provisioner \"local-exec\" {\n    command = \"evil\"\n  }\n  x = \"",
        "resource \"aws_iam_policy\" \"pwn\" {",
    };

    private abstract record ValShape;
    private sealed record StrShape : ValShape;
    private sealed record ArrShape(int Count) : ValShape;
    private sealed record ObjShape(IReadOnlyList<string> Keys) : ValShape;

    private sealed record NodeShape(string ResourceType, IReadOnlyList<(string Key, ValShape Val)> Config);

    private sealed record TestCase(IReadOnlyList<NodeShape> Nodes, string Payload)
    {
        public override string ToString()
        {
            var sb = new StringBuilder();
            sb.Append("TestCase{ payload=").Append(Payload.Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t"));
            sb.Append(", nodes=[");
            for (var i = 0; i < Nodes.Count; i++)
            {
                var n = Nodes[i];
                sb.Append(n.ResourceType).Append('(');
                sb.Append(string.Join(",", n.Config.Select(c => c.Key + ":" + c.Val.GetType().Name)));
                sb.Append(')');
                if (i < Nodes.Count - 1) sb.Append("; ");
            }
            sb.Append("] }");
            return sb.ToString();
        }
    }

    // A leaf-value shape: string, small string array, or small nested object with valid-identifier keys.
    private static Gen<ValShape> ValShapeGen() =>
        Gen.OneOf(
            Gen.Constant<ValShape>(new StrShape()),
            Gen.Choose(1, 3).Select(c => (ValShape)new ArrShape(c)),
            DistinctKeysGen(1, 3).Select(keys => (ValShape)new ObjShape(keys)));

    private static Gen<IReadOnlyList<string>> DistinctKeysGen(int min, int max) =>
        Gen.Choose(min, max).SelectMany(count =>
            Gen.Elements(KeyPool).ListOf(count).Select(ks =>
                (IReadOnlyList<string>)ks.Distinct().ToList()));

    private static Gen<NodeShape> NodeShapeGen() =>
        Gen.Elements(ResourceTypes).SelectMany(type =>
        Gen.Choose(0, 4).SelectMany(entryCount =>
        DistinctKeysGen(Math.Max(entryCount, 0) == 0 ? 0 : entryCount, Math.Max(entryCount, 0) == 0 ? 0 : entryCount)
            .SelectMany(keys =>
        ValShapeGen().ListOf(keys.Count).Select(vals =>
        {
            var config = keys.Zip(vals, (k, v) => (Key: k, Val: v)).ToList();
            return new NodeShape(type, config);
        }))));

    // Build an adversarial payload from a random, non-empty selection of nasty fragments. Prefixing
    // with a letter guarantees the value is never whitespace-only (which the generator treats as
    // "empty" and skips — that would change the shape between the benign and adversarial runs).
    private static Gen<string> PayloadGen() =>
        Gen.Elements(NastyFragments).NonEmptyListOf().Select(frags => "p" + string.Concat(frags));

    private static Gen<TestCase> CaseGen() =>
        NodeShapeGen().NonEmptyListOf().SelectMany(nodes =>
        PayloadGen().Select(payload =>
            new TestCase(nodes.ToList(), payload)));

    // --- Design construction ---

    private static (List<DesignNode> Nodes, List<DesignEdge> Edges) BuildDesign(TestCase tc, bool adversarial)
    {
        var leaf = adversarial ? tc.Payload : "x";
        var nodes = new List<DesignNode>();

        for (var i = 0; i < tc.Nodes.Count; i++)
        {
            var shape = tc.Nodes[i];
            nodes.Add(new DesignNode
            {
                Id = Guid.NewGuid(),
                DesignId = Guid.Empty,
                ResourceType = shape.ResourceType,
                Label = $"n{i}",
                TerraformName = $"n{i}",
                ConfigJson = RenderConfig(shape.Config, leaf)
            });
        }

        return (nodes, new List<DesignEdge>());
    }

    private static string RenderConfig(IReadOnlyList<(string Key, ValShape Val)> config, string leaf)
    {
        var obj = new JsonObject();
        foreach (var (key, val) in config)
        {
            obj[key] = val switch
            {
                StrShape => JsonValue.Create(leaf),
                ArrShape a => BuildArray(a.Count, leaf),
                ObjShape o => BuildObject(o.Keys, leaf),
                _ => JsonValue.Create(leaf)
            };
        }
        return obj.ToJsonString();
    }

    private static JsonArray BuildArray(int count, string leaf)
    {
        var arr = new JsonArray();
        for (var i = 0; i < count; i++)
            arr.Add(JsonValue.Create(leaf));
        return arr;
    }

    private static JsonObject BuildObject(IReadOnlyList<string> keys, string leaf)
    {
        var o = new JsonObject();
        foreach (var k in keys)
            o[k] = JsonValue.Create(leaf);
        return o;
    }

    // --- Structural skeleton extraction ---

    /// <summary>
    /// Returns the structural skeleton of generated HCL: every string-literal's CONTENT is erased
    /// while the surrounding structure (block headers, attribute identifiers, braces, quotes) is
    /// preserved. HCL string escaping is honored so that an escaped quote (<c>\"</c>) or backslash
    /// (<c>\\</c>) inside a literal is treated as content, not as a delimiter.
    /// </summary>
    private static string StructuralSkeleton(string hcl)
    {
        var sb = new StringBuilder(hcl.Length);
        var inString = false;
        var i = 0;
        while (i < hcl.Length)
        {
            var c = hcl[i];
            if (!inString)
            {
                sb.Append(c);
                if (c == '"')
                    inString = true;
                i++;
            }
            else
            {
                if (c == '\\' && i + 1 < hcl.Length)
                {
                    // Escaped char is string content; drop both characters.
                    i += 2;
                }
                else if (c == '"')
                {
                    inString = false;
                    sb.Append('"'); // keep the closing delimiter as a structural marker
                    i++;
                }
                else
                {
                    // Ordinary string content; drop it.
                    i++;
                }
            }
        }
        return sb.ToString();
    }

    private static bool BracesBalanced(string skeleton)
    {
        var depth = 0;
        foreach (var c in skeleton)
        {
            if (c == '{') depth++;
            else if (c == '}')
            {
                depth--;
                if (depth < 0) return false;
            }
        }
        return depth == 0;
    }

    private static int CountResourceHeaders(string skeleton)
    {
        // After skeletonization, each resource header collapses to: resource "" "" {
        var count = 0;
        var idx = 0;
        const string marker = "resource \"\" \"\"";
        while ((idx = skeleton.IndexOf(marker, idx, StringComparison.Ordinal)) != -1)
        {
            count++;
            idx += marker.Length;
        }
        return count;
    }

    // --- The property ---

    [Property(MaxTest = 200)]
    public Property GenerationIsInjectionSafe()
    {
        return Prop.ForAll(Arb.From(CaseGen()), tc =>
        {
            var gen = NewGenerator();

            var (benignNodes, benignEdges) = BuildDesign(tc, adversarial: false);
            var (advNodes, advEdges) = BuildDesign(tc, adversarial: true);

            var benignMain = gen.Generate(benignNodes, benignEdges).Files["main.tf"];
            var advMain = gen.Generate(advNodes, advEdges).Files["main.tf"];

            var benignSkeleton = StructuralSkeleton(benignMain);
            var advSkeleton = StructuralSkeleton(advMain);

            // 1) Adversarial values cannot alter structure: the skeletons must be identical.
            var structureInvariant = string.Equals(benignSkeleton, advSkeleton, StringComparison.Ordinal);

            // 2) The adversarial output is well-formed and has exactly one block per node (no edges,
            //    so no synthesized additional resources).
            var balanced = BracesBalanced(advSkeleton);
            var headersMatch = CountResourceHeaders(advSkeleton) == tc.Nodes.Count;

            return (structureInvariant && balanced && headersMatch)
                .Label($"structureInvariant={structureInvariant}, balanced={balanced}, " +
                       $"headers={CountResourceHeaders(advSkeleton)}/{tc.Nodes.Count}\n" +
                       $"benignSkeleton=<{benignSkeleton}>\nadvSkeleton=<{advSkeleton}>");
        });
    }

    // --- Focused examples pinning the boundary behaviors of Requirement 27.1 ---

    [Fact]
    public void QuoteAndNewlineInValueCannotInjectAttributesOrBlocks()
    {
        var gen = NewGenerator();
        var payload = "x\"\n  admin = true\n  provisioner \"local-exec\" {\n    command = \"evil\"\n  }\n  y = \"";
        var node = new DesignNode
        {
            Id = Guid.NewGuid(),
            DesignId = Guid.Empty,
            ResourceType = "aws_s3_bucket",
            Label = "b",
            TerraformName = "b",
            ConfigJson = new JsonObject { ["note"] = payload }.ToJsonString()
        };

        var main = gen.Generate(new List<DesignNode> { node }, new List<DesignEdge>()).Files["main.tf"];
        var skeleton = StructuralSkeleton(main);

        Assert.True(BracesBalanced(skeleton));
        Assert.Equal(1, CountResourceHeaders(skeleton));
        // The injected structure must not survive as real HCL (only inside the string literal).
        Assert.DoesNotContain("provisioner", skeleton);
        Assert.DoesNotContain("admin = true", main.Replace(" ", ""));
    }

    [Fact]
    public void InterpolationAndDirectiveMarkersAreNeutralized()
    {
        var gen = NewGenerator();
        var node = new DesignNode
        {
            Id = Guid.NewGuid(),
            DesignId = Guid.Empty,
            ResourceType = "aws_s3_bucket",
            Label = "b",
            TerraformName = "b",
            ConfigJson = new JsonObject
            {
                ["note"] = "${aws_vpc.main.id}",
                ["meta"] = "%{ for s in var.list }"
            }.ToJsonString()
        };

        var main = gen.Generate(new List<DesignNode> { node }, new List<DesignEdge>()).Files["main.tf"];

        Assert.Contains("$${aws_vpc.main.id}", main);
        Assert.Contains("%%{ for s in var.list }", main);
    }
}
