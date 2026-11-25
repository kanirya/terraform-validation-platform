using System.Text.Json;
using FsCheck;
using FsCheck.Fluent;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Feature: platform-hardening, Property 19: Validate diagnostic shape
///
/// For any <c>terraform validate -json</c> output, each mapped diagnostic carries all required
/// fields (<c>uri</c>, <c>path</c>, <c>severity</c>, <c>message</c>, optional <c>source</c>,
/// <c>line</c>, <c>column</c>, <c>startLineNumber</c>, <c>startColumn</c>, <c>endLineNumber</c>,
/// <c>endColumn</c>) with <c>line == startLineNumber</c>, <c>column == startColumn</c>, all
/// positions 1-based, and a severity in {error, warning, info, hint}. When validate reports no
/// problems (empty or absent <c>diagnostics</c> array) the mapped collection is empty.
///
/// Component under test: the pure parser
/// <see cref="TerraformValidateService.ParseValidateOutput(string)"/>.
///
/// Validates: Requirements 19.2, 19.4
/// </summary>
public class ValidateDiagnosticShapePropertyTests
{
    private static readonly string[] NormalizedSeverities = { "error", "warning", "info", "hint" };

    /// <summary>Severity values terraform emits, plus casing variants, unknown values, and absence.</summary>
    private static readonly string?[] SeverityInputs =
    {
        "error", "warning", "info", "hint",
        "ERROR", "Warning", "Info", "HiNt",
        "fatal", "", null
    };

    private static readonly string[] Summaries =
    {
        "Unsupported argument",
        "Missing required argument",
        "Invalid reference: \"var.does_not_exist\"",
        ""
    };

    private static readonly string?[] Details =
    {
        "An argument named \"foo\" is not expected here.",
        "The argument \"region\" is required, but no definition was found.",
        "",
        null
    };

    private static readonly string?[] Filenames =
    {
        "main.tf",
        "modules/vpc/main.tf",
        @"modules\vpc\variables.tf",
        "/abs/path/main.tf",
        "",
        null
    };

    // ---------------------------------------------------------------------------------------
    // Properties
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Diagnostics present: every mapped diagnostic aliases the range start, is 1-based, has a
    /// normalized severity, non-null required fields, an end position at or after the start, and
    /// the mapped count equals the input count (Requirement 19.2).
    /// </summary>
    [PlatformHardeningProperty]
    [Trait(PlatformHardeningTags.TraitName, "Property 19")]
    public FsCheck.Property MappedDiagnostics_MatchTheFrontendDiagnosticContract()
    {
        return Prop.ForAll(Arb.From(NonEmptyDiagnosticsGen()), diagnostics =>
        {
            var json = BuildJson(diagnostics, includeDiagnosticsProperty: true);
            var result = TerraformValidateService.ParseValidateOutput(json);

            var runnable = result.Success && result.Error is null;
            var countMatches = result.Diagnostics.Count == diagnostics.Length;
            var everyDiagnosticIsWellShaped = result.Diagnostics.All(IsWellShaped);

            return (runnable && countMatches && everyDiagnosticIsWellShaped)
                .ToProperty()
                .Label($"json={json} => success={result.Success}, count={result.Diagnostics.Count}/{diagnostics.Length}");
        });
    }

    /// <summary>
    /// No problems reported: an empty or absent <c>diagnostics</c> array yields a successful result
    /// with an empty diagnostics collection and no error (Requirement 19.4).
    /// </summary>
    [PlatformHardeningProperty]
    [Trait(PlatformHardeningTags.TraitName, "Property 19")]
    public FsCheck.Property CleanOutput_YieldsSuccessWithEmptyDiagnostics()
    {
        // Either "diagnostics": [] or no diagnostics property at all.
        var cleanGen = Gen.Elements(true, false);

        return Prop.ForAll(Arb.From(cleanGen), includeEmptyArray =>
        {
            var json = BuildJson(Array.Empty<DiagnosticSpec>(), includeDiagnosticsProperty: includeEmptyArray);
            var result = TerraformValidateService.ParseValidateOutput(json);

            return (result.Success && result.Diagnostics.Count == 0 && result.Error is null)
                .ToProperty()
                .Label($"json={json} => success={result.Success}, count={result.Diagnostics.Count}, error={result.Error}");
        });
    }

    private static bool IsWellShaped(ValidateDiagnostic d) =>
        // line/column alias the range start (Requirement 19.2)
        d.Line == d.StartLineNumber
        && d.Column == d.StartColumn
        // all positions are 1-based
        && d.StartLineNumber >= 1
        && d.StartColumn >= 1
        && d.EndLineNumber >= 1
        && d.EndColumn >= 1
        // the range never ends before it starts
        && d.EndLineNumber >= d.StartLineNumber
        // severity is normalized to the frontend's set
        && NormalizedSeverities.Contains(d.Severity)
        // required fields are always present (never null)
        && d.Uri is not null
        && d.Path is not null
        && d.Message is not null
        && d.Source == "terraform";

    // ---------------------------------------------------------------------------------------
    // Generators
    // ---------------------------------------------------------------------------------------

    /// <summary>1..6 diagnostics, mirroring what validate emits for a broken configuration.</summary>
    private static Gen<DiagnosticSpec[]> NonEmptyDiagnosticsGen() =>
        Gen.Choose(1, 6).SelectMany(count =>
            Gen.ListOf(DiagnosticGen(), count).Select(list => list.ToArray()));

    private static Gen<DiagnosticSpec> DiagnosticGen() =>
        Gen.Elements(SeverityInputs).SelectMany(severity =>
        Gen.Elements(Summaries).SelectMany(summary =>
        Gen.Elements(Details).SelectMany(detail =>
        RangeGen().Select(range => new DiagnosticSpec(severity, summary, detail, range)))));

    /// <summary>
    /// A range that is absent, or present with an optional filename and start/end positions.
    /// The end position is always generated at or after the effective start so the generator only
    /// produces ranges terraform itself could emit.
    /// </summary>
    private static Gen<RangeSpec?> RangeGen() =>
        Gen.Choose(0, 4).SelectMany(bucket => bucket == 0
            ? Gen.Constant<RangeSpec?>(null)
            : Gen.Elements(Filenames).SelectMany(filename =>
                StartPositionGen().SelectMany(start =>
                    EndPositionGen(EffectiveLine(start), EffectiveColumn(start))
                        .Select(end => (RangeSpec?)new RangeSpec(filename, start, end)))));

    /// <summary>
    /// Start position: absent, present-but-without-numbers, valid 1-based numbers, or
    /// out-of-range numbers (which the mapper must clamp back to the 1-based default).
    /// </summary>
    private static Gen<PositionSpec?> StartPositionGen() =>
        Gen.Choose(0, 3).SelectMany(bucket => bucket switch
        {
            0 => Gen.Constant<PositionSpec?>(null),
            1 => Gen.Constant<PositionSpec?>(new PositionSpec(null, null)),
            2 => Gen.Choose(1, 500).SelectMany(line =>
                    Gen.Choose(1, 200).Select(column => (PositionSpec?)new PositionSpec(line, column))),
            _ => Gen.Choose(-3, 0).SelectMany(line =>
                    Gen.Choose(-3, 0).Select(column => (PositionSpec?)new PositionSpec(line, column))),
        });

    /// <summary>
    /// End position: absent, present-but-without-numbers (falls back to the start), or a position
    /// at/after the start.
    /// </summary>
    private static Gen<PositionSpec?> EndPositionGen(int startLine, int startColumn) =>
        Gen.Choose(0, 2).SelectMany(bucket => bucket switch
        {
            0 => Gen.Constant<PositionSpec?>(null),
            1 => Gen.Constant<PositionSpec?>(new PositionSpec(null, null)),
            _ => Gen.Choose(0, 5).SelectMany(lineDelta =>
                    Gen.Choose(0, 80).Select(columnDelta =>
                        (PositionSpec?)new PositionSpec(startLine + lineDelta, startColumn + columnDelta))),
        });

    /// <summary>Mirrors the mapper's 1-based fallback so generated end positions stay coherent.</summary>
    private static int EffectiveLine(PositionSpec? start) =>
        start?.Line is int line && line >= 1 ? line : 1;

    private static int EffectiveColumn(PositionSpec? start) =>
        start?.Column is int column && column >= 1 ? column : 1;

    // ---------------------------------------------------------------------------------------
    // JSON serialization of generated documents
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Renders a generated document in the shape of <c>terraform validate -json</c> output. When
    /// <paramref name="includeDiagnosticsProperty"/> is false the <c>diagnostics</c> property is
    /// omitted entirely (the "absent array" clean case).
    /// </summary>
    private static string BuildJson(DiagnosticSpec[] diagnostics, bool includeDiagnosticsProperty)
    {
        var root = new Dictionary<string, object?>
        {
            ["format_version"] = "1.0",
            ["valid"] = diagnostics.Length == 0,
            ["error_count"] = diagnostics.Length,
            ["warning_count"] = 0
        };

        if (includeDiagnosticsProperty)
            root["diagnostics"] = diagnostics.Select(ToJsonObject).ToArray();

        return JsonSerializer.Serialize(root);
    }

    private static Dictionary<string, object?> ToJsonObject(DiagnosticSpec spec)
    {
        var obj = new Dictionary<string, object?> { ["summary"] = spec.Summary };

        if (spec.Severity is not null)
            obj["severity"] = spec.Severity;

        if (spec.Detail is not null)
            obj["detail"] = spec.Detail;

        if (spec.Range is not null)
            obj["range"] = ToJsonObject(spec.Range);

        return obj;
    }

    private static Dictionary<string, object?> ToJsonObject(RangeSpec range)
    {
        var obj = new Dictionary<string, object?>();

        if (range.Filename is not null)
            obj["filename"] = range.Filename;

        if (range.Start is not null)
            obj["start"] = ToJsonObject(range.Start);

        if (range.End is not null)
            obj["end"] = ToJsonObject(range.End);

        return obj;
    }

    private static Dictionary<string, object?> ToJsonObject(PositionSpec position)
    {
        var obj = new Dictionary<string, object?>();

        if (position.Line is int line)
            obj["line"] = line;

        if (position.Column is int column)
            obj["column"] = column;

        // terraform also emits a byte offset; include it to keep the document realistic.
        obj["byte"] = 0;

        return obj;
    }

    private sealed record PositionSpec(int? Line, int? Column);

    private sealed record RangeSpec(string? Filename, PositionSpec? Start, PositionSpec? End);

    private sealed record DiagnosticSpec(string? Severity, string Summary, string? Detail, RangeSpec? Range);
}
