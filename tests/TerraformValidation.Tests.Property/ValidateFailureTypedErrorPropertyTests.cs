using System.Text;
using System.Text.Json;
using FsCheck;
using FsCheck.Fluent;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Feature: platform-hardening, Property 20: Validate failure yields a typed error, never malformed diagnostics
///
/// For any condition in which <c>terraform validate</c> cannot produce a usable result — its stdout
/// is empty, free-form text, truncated mid-document, or otherwise unparseable — the parser returns
/// a typed error result identifying the failure and emits no partial or malformed diagnostic
/// objects. It never throws, so the caller (and therefore the run) is never failed by an exception.
///
/// Component under test: the pure parser
/// <see cref="TerraformValidateService.ParseValidateOutput(string)"/>.
///
/// Validates: Requirements 19.5
/// </summary>
[Trait("Feature", PlatformHardeningTags.Feature)]
public class ValidateFailureTypedErrorPropertyTests
{
    /// <summary>How an unusable stdout payload was produced. Kept on the scenario for labelling.</summary>
    private enum MalformedKind
    {
        /// <summary>Empty or whitespace-only stdout (validate produced nothing usable).</summary>
        Blank,

        /// <summary>Free-form, non-JSON text (e.g. a plain-text error, shell noise, HTML).</summary>
        FreeFormText,

        /// <summary>A structurally broken JSON fragment.</summary>
        BrokenFragment,

        /// <summary>A well-formed validate document truncated at an arbitrary offset.</summary>
        TruncatedDocument,

        /// <summary>A well-formed document followed by trailing garbage.</summary>
        TrailingGarbage,

        /// <summary>Random text from the default string generator.</summary>
        RandomText
    }

    private sealed record Scenario(MalformedKind Kind, string Stdout);

    // ---------------------------------------------------------------------------------------
    // Property
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Unparseable validate output yields <c>Success == false</c>, a non-empty typed error message,
    /// and an empty diagnostics collection — never a partially mapped diagnostic, never an
    /// exception (Requirement 19.5).
    /// </summary>
    [PlatformHardeningProperty]
    [Trait(PlatformHardeningTags.TraitName, "Property 20")]
    public FsCheck.Property UnparseableValidateOutput_YieldsTypedErrorAndNoDiagnostics()
    {
        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            // Guards against a vacuous property: the generator must only offer stdout that
            // genuinely cannot be parsed, otherwise this scenario is not a validate failure.
            var genuinelyUnparseable = !IsParseableJson(scenario.Stdout);

            ValidateResult result;
            try
            {
                result = TerraformValidateService.ParseValidateOutput(scenario.Stdout);
            }
            catch (Exception ex)
            {
                // An exception escaping the parser would surface as a failed request rather than a
                // typed error result (Requirement 19.5).
                return false.Label(
                    $"kind={scenario.Kind} stdout={Describe(scenario.Stdout)} threw " +
                    $"{ex.GetType().Name}: {ex.Message}");
            }

            var failed = !result.Success;
            var hasTypedError = !string.IsNullOrWhiteSpace(result.Error);
            var noDiagnostics = result.Diagnostics is not null && result.Diagnostics.Count == 0;

            return (genuinelyUnparseable && failed && hasTypedError && noDiagnostics)
                .Label($"kind={scenario.Kind} stdout={Describe(scenario.Stdout)} => " +
                       $"unparseable={genuinelyUnparseable} success={result.Success} " +
                       $"error='{result.Error}' diagnostics={result.Diagnostics?.Count}");
        });
    }

    // ---------------------------------------------------------------------------------------
    // Generators
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Every branch is filtered through <see cref="IsParseableJson"/> so only genuinely
    /// unparseable stdout reaches the property.
    /// </summary>
    private static Gen<Scenario> ScenarioGen() =>
        Gen.Frequency(
            (1, Tag(MalformedKind.Blank, BlankGen())),
            (2, Tag(MalformedKind.FreeFormText, Gen.Elements(FreeFormText))),
            (2, Tag(MalformedKind.BrokenFragment, Gen.Elements(BrokenFragments))),
            (3, Tag(MalformedKind.TruncatedDocument, TruncatedDocumentGen())),
            (1, Tag(MalformedKind.TrailingGarbage, TrailingGarbageGen())),
            (1, Tag(MalformedKind.RandomText, RandomTextGen())));

    private static Gen<Scenario> Tag(MalformedKind kind, Gen<string> gen) =>
        gen.Where(s => !IsParseableJson(s)).Select(s => new Scenario(kind, s));

    private static Gen<string> BlankGen() =>
        Gen.Elements("", " ", "\t", "\r\n", "   \n\t  ");

    /// <summary>Plain-text output terraform (or a wrapper/shell) can emit instead of JSON.</summary>
    private static readonly string[] FreeFormText =
    {
        "Error: Could not load plugin",
        "terraform: command not found",
        "Terraform initialized in an empty directory!",
        "\u001b[31mError:\u001b[0m Failed to read module directory",
        "<html><body>502 Bad Gateway</body></html>",
        "Segmentation fault (core dumped)",
        "Error acquiring the state lock",
        "no configuration files"
    };

    /// <summary>Structurally broken JSON: unterminated containers, bad quoting, stray tokens.</summary>
    private static readonly string[] BrokenFragments =
    {
        "{",
        "}",
        "[",
        "{\"diagnostics\":",
        "{\"diagnostics\": [",
        "{\"diagnostics\": [{",
        "{\"diagnostics\": [{\"severity\": \"error\"",
        "{\"diagnostics\": [{\"severity\": error}]}",
        "{'diagnostics': []}",
        "{\"valid\": true,}",
        "{\"valid\": tru}",
        "{\"valid\" true}",
        "{ /* comment */ \"valid\": true }",
        "}{",
        "{\"diagnostics\": [] }}"
    };

    /// <summary>
    /// A realistic validate document cut short at an arbitrary offset, modelling a truncated or
    /// interrupted stdout stream. Offsets that happen to leave a parseable prefix (for example a
    /// truncation inside the leading whitespace of a document, or right after a complete value) are
    /// filtered out by <see cref="Tag"/>.
    /// </summary>
    private static Gen<string> TruncatedDocumentGen() =>
        Gen.Elements(RealisticDocuments).SelectMany(doc =>
            Gen.Choose(0, Math.Max(0, doc.Length - 1)).Select(cut => doc[..cut]));

    /// <summary>A complete document followed by trailing content, which JSON does not permit.</summary>
    private static Gen<string> TrailingGarbageGen() =>
        Gen.Elements(RealisticDocuments).SelectMany(doc =>
            Gen.Elements(
                "trailing noise",
                "{}",
                "]",
                "Error: exit status 1",
                "\0")
            .Select(suffix => doc + "\n" + suffix));

    /// <summary>
    /// Free-form random strings from the default generator, keeping only the ones that are not
    /// accidentally valid JSON (which the default generator does produce, e.g. bare numbers).
    /// </summary>
    private static Gen<string> RandomTextGen() =>
        ArbMap.Default.GeneratorFor<string>().Where(s => s is not null);

    /// <summary>Well-formed <c>terraform validate -json</c> documents used as truncation sources.</summary>
    private static readonly string[] RealisticDocuments =
    {
        "{\"format_version\":\"1.0\",\"valid\":true,\"error_count\":0,\"warning_count\":0,\"diagnostics\":[]}",
        "{\"format_version\":\"1.0\",\"valid\":false,\"error_count\":1,\"warning_count\":0,\"diagnostics\":[" +
        "{\"severity\":\"error\",\"summary\":\"Unsupported argument\"," +
        "\"detail\":\"An argument named \\\"foo\\\" is not expected here.\"," +
        "\"range\":{\"filename\":\"main.tf\",\"start\":{\"line\":12,\"column\":3,\"byte\":180}," +
        "\"end\":{\"line\":12,\"column\":6,\"byte\":183}}}]}",
        "{\"format_version\":\"1.0\",\"valid\":false,\"error_count\":2,\"warning_count\":1,\"diagnostics\":[" +
        "{\"severity\":\"warning\",\"summary\":\"Deprecated attribute\"," +
        "\"range\":{\"filename\":\"modules/vpc/main.tf\",\"start\":{\"line\":4,\"column\":1,\"byte\":40}," +
        "\"end\":{\"line\":4,\"column\":9,\"byte\":48}}}," +
        "{\"severity\":\"error\",\"summary\":\"Missing required argument\"," +
        "\"detail\":\"The argument \\\"region\\\" is required.\"}]}"
    };

    // ---------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// True when <paramref name="stdout"/> is a JSON document the parser can read, i.e. NOT a
    /// validate failure. Used to keep the generator honest.
    /// </summary>
    private static bool IsParseableJson(string stdout)
    {
        try
        {
            using var _ = JsonDocument.Parse(stdout);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Renders control characters so counterexample labels stay readable.</summary>
    private static string Describe(string value)
    {
        var sb = new StringBuilder("\"");
        foreach (var c in value.Length <= 120 ? value : value[..120])
        {
            sb.Append(char.IsControl(c) ? $"\\u{(int)c:X4}" : c.ToString());
        }

        if (value.Length > 120)
            sb.Append("...");

        return sb.Append('"').ToString();
    }
}
