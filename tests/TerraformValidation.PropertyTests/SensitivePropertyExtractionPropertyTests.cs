using System.Text.Json;
using System.Text.RegularExpressions;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Property 17: Sensitive properties become sensitive variables, never literals.
///
/// For any design, each property marked sensitive by its Resource Schema is emitted as an input
/// variable declared <c>sensitive = true</c>, and its literal value never appears in any generated
/// resource block.
///
/// Component under test: <see cref="HclGenerator"/> (schema-driven Terraform generation).
///
/// **Validates: Requirements 7.5, 27.2**
///
/// Tag: Feature: visual-infra-studio, Property 17: Sensitive properties become sensitive variables, never literals
/// </summary>
[Trait("Feature", "visual-infra-studio")]
[Trait("Property", "17-Sensitive-Properties-Become-Sensitive-Variables")]
public class SensitivePropertyExtractionPropertyTests
{
    private static HclGenerator NewGenerator()
        => new(new ResourceSchemaProvider(), new TerraformFormatter(), NullLogger<HclGenerator>.Instance);

    // Resource types whose schema declares at least one sensitive property. Discovered from the
    // live schema provider so the property tracks "each property marked sensitive by its Resource
    // Schema" rather than a hard-coded list.
    private static readonly List<ResourceSchema> SensitiveSchemas =
        new ResourceSchemaProvider()
            .GetAllSchemas()
            .Where(s => s.Properties.Any(p => p.Sensitive))
            .ToList();

    private sealed record NodeSpec(string ResourceType, string Name, IReadOnlyDictionary<string, string> Secrets);

    // Feature: visual-infra-studio, Property 17: Sensitive properties become sensitive variables, never literals
    [Property(MaxTest = 200, QuietOnSuccess = true)]
    public Property SensitiveProperties_BecomeSensitiveVariables_NeverLiterals()
    {
        return Prop.ForAll(Arb.From(DesignGen()), specs =>
        {
            var gen = NewGenerator();
            var nodes = specs.Select(BuildNode).ToList();

            var result = gen.Generate(nodes, new List<DesignEdge>());
            var allContent = string.Join("\n", result.Files.Values);
            var mainCollapsed = CollapseSpaces(result.Files["main.tf"]);
            var variables = result.Files["variables.tf"];

            foreach (var spec in specs)
            {
                foreach (var (propName, secret) in spec.Secrets)
                {
                    var varName = $"{spec.Name}_{propName}";

                    // (1) The resource block wires the sensitive property to its variable, not a literal.
                    if (!mainCollapsed.Contains($"{propName} = var.{varName}", StringComparison.Ordinal))
                        return false.Label($"resource block missing sensitive-variable reference 'var.{varName}'");

                    // (2) A matching input variable is declared, marked sensitive, and carries no default.
                    var block = ExtractBlock(variables, $"variable \"{varName}\"");
                    if (block.Length == 0)
                        return false.Label($"variables.tf missing variable block for '{varName}'");

                    var collapsedBlock = CollapseSpaces(block);
                    if (!collapsedBlock.Contains("sensitive = true", StringComparison.Ordinal))
                        return false.Label($"variable '{varName}' is not declared sensitive = true");
                    if (collapsedBlock.Contains("default =", StringComparison.Ordinal))
                        return false.Label($"variable '{varName}' emitted a default value");

                    // (3) The literal secret value never appears anywhere in the generated output.
                    if (allContent.Contains(secret, StringComparison.Ordinal))
                        return false.Label($"literal secret for '{varName}' leaked into generated output");
                }
            }

            return true.Label("all sensitive properties extracted to sensitive variables with no literals");
        });
    }

    // ----- Model construction -----

    private static DesignNode BuildNode(NodeSpec spec)
    {
        var config = spec.Secrets.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        return new DesignNode
        {
            Id = Guid.NewGuid(),
            DesignId = Guid.NewGuid(),
            ResourceType = spec.ResourceType,
            Label = spec.Name,
            TerraformName = spec.Name,
            ConfigJson = JsonSerializer.Serialize(config)
        };
    }

    // ----- Generators -----

    private const string Lower = "abcdefghijklmnopqrstuvwxyz";
    private const string LowerDigitUnderscore = "abcdefghijklmnopqrstuvwxyz0123456789_";
    private const string Upper = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    // Deliberately adversarial: quotes, backslash, whitespace/newlines, and Terraform
    // interpolation/directive markers, so the "never a literal" guarantee is exercised against
    // values that also try to break out of a string.
    private static readonly char[] AdversarialChars =
        "abcdefghijklmnopqrstuvwxyz0123456789 \t\n\"\\${}%".ToCharArray();

    private static Gen<List<NodeSpec>> DesignGen() =>
        from count in Gen.Choose(1, 3)
        from specs in Gen.ArrayOf(NodeSpecGen(), count)
        select MakeNamesUnique(specs);

    private static Gen<NodeSpec> NodeSpecGen() =>
        from schemaIndex in Gen.Choose(0, SensitiveSchemas.Count - 1)
        from baseName in NameGen()
        from sentinel in SentinelGen()
        from suffix in SuffixGen()
        select BuildSpec(SensitiveSchemas[schemaIndex], baseName, sentinel, suffix);

    private static NodeSpec BuildSpec(ResourceSchema schema, string name, string sentinel, string suffix)
    {
        // Each sensitive property gets a distinctive value prefixed with an unguessable uppercase
        // sentinel the generator can never emit, so a leak can be detected without false positives
        // from tiny coincidental substrings.
        var secrets = schema.Properties
            .Where(p => p.Sensitive)
            .ToDictionary(p => p.Name, p => $"{sentinel}_{p.Name}_{suffix}", StringComparer.Ordinal);
        return new NodeSpec(schema.ResourceType, name, secrets);
    }

    // Valid, lower-case Terraform identifier so SanitizeName leaves it unchanged and the expected
    // variable name is deterministic.
    private static Gen<string> NameGen() =>
        from first in Gen.Elements(Lower.ToCharArray())
        from length in Gen.Choose(0, 10)
        from rest in Gen.ArrayOf(Gen.Elements(LowerDigitUnderscore.ToCharArray()), length)
        select first + new string(rest);

    private static Gen<string> SentinelGen() =>
        from length in Gen.Choose(6, 16)
        from chars in Gen.ArrayOf(Gen.Elements(Upper.ToCharArray()), length)
        select new string(chars);

    private static Gen<string> SuffixGen() =>
        from length in Gen.Choose(0, 24)
        from chars in Gen.ArrayOf(Gen.Elements(AdversarialChars), length)
        select new string(chars);

    private static List<NodeSpec> MakeNamesUnique(NodeSpec[] specs)
        => specs.Select((s, i) => s with { Name = $"{s.Name}_{i}" }).ToList();

    // ----- Helpers -----

    /// <summary>Collapses runs of spaces to one so assertions tolerate <c>terraform fmt</c> '=' alignment.</summary>
    private static string CollapseSpaces(string content)
        => Regex.Replace(content, " {2,}", " ");

    /// <summary>Extracts the single variable block starting at <paramref name="header"/> (blocks have no nested braces).</summary>
    private static string ExtractBlock(string content, string header)
    {
        var start = content.IndexOf(header, StringComparison.Ordinal);
        if (start == -1) return string.Empty;
        var end = content.IndexOf('}', start);
        return end == -1 ? content[start..] : content[start..(end + 1)];
    }
}
