using System.Text.Json;
using FsCheck;
using FsCheck.Fluent;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Infrastructure.Analysis;
using AppEnvironmentConfig = TerraformValidation.Application.Configuration.EnvironmentConfig;
using PolicyOptions = TerraformValidation.Application.Configuration.Policy;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Property 18: OPA graceful-skip never fails the run.
///
/// For any plan JSON and any configuration in which the OPA engine is unavailable
/// (no policy path, a nonexistent policy path, or a nonexistent OPA/conftest binary),
/// <c>OpaPolicyEngine.EvaluateAsync</c>
/// must never throw and must always return a <see cref="PolicyEvaluationResult"/> whose
/// <c>OverallStatus</c> is <see cref="PolicyEvaluationResult.StatusSkipped"/> with zeroed counts
/// and no rule evaluations. The legacy <c>PolicyResult</c> overload must likewise report a
/// compliant result with no violations, so a run is never failed solely because OPA was
/// unavailable.
/// </summary>
public sealed class OpaGracefulSkipProperties : IDisposable
{
    /// <summary>
    /// A real, existing Rego policy directory. Used by the "binary unavailable" scenario so the
    /// policy-path check passes and unavailability is caused purely by the missing binary.
    /// </summary>
    private readonly string _existingPolicyDir;

    public OpaGracefulSkipProperties()
    {
        _existingPolicyDir = Path.Combine(Path.GetTempPath(), $"opa-prop18-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_existingPolicyDir);
        File.WriteAllText(
            Path.Combine(_existingPolicyDir, "policy.rego"),
            "package terraform\n\ndeny[msg] {\n  false\n  msg := \"never\"\n}\n");
    }

    public void Dispose()
    {
        try { Directory.Delete(_existingPolicyDir, recursive: true); } catch { /* best effort */ }
    }

    [PlatformHardeningProperty]
    [Trait(PlatformHardeningTags.TraitName, "Property 18")]
    public FsCheck.Property Unavailable_Opa_Always_Yields_Skipped_And_Never_Throws(
        int planSelector, int scenarioSelector, string? pathFragment, string? binaryFragment)
    {
        var options = BuildUnavailableOptions(scenarioSelector, pathFragment, binaryFragment);
        var engine = new OpaPolicyEngine(Options.Create(options), NullLogger<OpaPolicyEngine>.Instance);

        using var planJson = BuildPlanJson(planSelector, pathFragment);

        // 1. The data-driven evaluation path never throws and always records a skipped result.
        var result = engine
            .EvaluateAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), planJson, costEstimate: null)
            .GetAwaiter().GetResult();

        Assert.NotNull(result);
        Assert.Equal(PolicyEvaluationResult.StatusSkipped, result.OverallStatus);
        Assert.Empty(result.RuleEvaluations);
        Assert.Equal(0, result.TotalRules);
        Assert.Equal(0, result.PassedCount);
        Assert.Equal(0, result.FailedAdvisoryCount);
        Assert.Equal(0, result.FailedSoftMandatoryCount);
        Assert.Equal(0, result.FailedHardMandatoryCount);

        // The skipped status is none of the failing statuses, so the run is not failed by OPA.
        Assert.DoesNotContain("failed", result.OverallStatus, StringComparison.OrdinalIgnoreCase);

        // 2. The legacy overload reports a compliant result with no violations.
        var legacy = engine
            .EvaluateAsync(planJson, new AppEnvironmentConfig { Name = "prod" })
            .GetAwaiter().GetResult();

        Assert.NotNull(legacy);
        Assert.True(legacy.Compliant);
        Assert.Empty(legacy.Violations);
        Assert.Equal(0, legacy.EvaluatedRules);

        return true.ToProperty();
    }

    /// <summary>
    /// Builds a <see cref="PolicyOptions"/> instance that is guaranteed to leave the OPA engine
    /// unavailable, covering the three unavailability modes: unset/blank policy path, nonexistent
    /// policy path, and a present policy path paired with a nonexistent binary.
    /// </summary>
    private PolicyOptions BuildUnavailableOptions(int scenarioSelector, string? pathFragment, string? binaryFragment)
    {
        var scenario = Mod(scenarioSelector, 5);
        var missingBinary = MissingBinaryPath(binaryFragment);

        return scenario switch
        {
            // No Rego policy path configured at all.
            0 => new PolicyOptions { Engine = "opa", PolicyPath = null, OpaPath = null },
            1 => new PolicyOptions { Engine = "opa", PolicyPath = string.Empty, OpaPath = missingBinary },
            2 => new PolicyOptions { Engine = "opa", PolicyPath = "   ", OpaPath = string.Empty },

            // Policy path configured but absent from disk.
            3 => new PolicyOptions { Engine = "opa", PolicyPath = MissingPolicyPath(pathFragment), OpaPath = missingBinary },

            // Policies present, but the opa/conftest binary cannot be launched.
            _ => new PolicyOptions { Engine = "opa", PolicyPath = _existingPolicyDir, OpaPath = missingBinary }
        };
    }

    /// <summary>A path that cannot exist: a fresh GUID directory under a fresh GUID parent.</summary>
    private static string MissingPolicyPath(string? fragment)
        => Path.Combine(
            Path.GetTempPath(),
            $"opa-missing-{Guid.NewGuid():N}",
            $"policies-{Sanitize(fragment)}-{Guid.NewGuid():N}");

    /// <summary>An executable path that cannot resolve, on PATH or on disk.</summary>
    private static string MissingBinaryPath(string? fragment)
        => Path.Combine(
            Path.GetTempPath(),
            $"opa-nobin-{Guid.NewGuid():N}",
            $"opa-{Sanitize(fragment)}-{Guid.NewGuid():N}.missing");

    /// <summary>
    /// Builds arbitrary-but-valid plan JSON documents, mixing empty, flat, nested, and
    /// generated-string-bearing shapes so the property is exercised across plan content.
    /// </summary>
    private static JsonDocument BuildPlanJson(int planSelector, string? fragment)
    {
        var text = fragment ?? string.Empty;
        return Mod(planSelector, 5) switch
        {
            0 => JsonSerializer.SerializeToDocument(new { }),
            1 => JsonSerializer.SerializeToDocument(new { format_version = "1.2", terraform_version = "1.9.0" }),
            2 => JsonSerializer.SerializeToDocument(new
            {
                resource_changes = Array.Empty<object>()
            }),
            3 => JsonSerializer.SerializeToDocument(new
            {
                format_version = "1.2",
                resource_changes = new[]
                {
                    new
                    {
                        address = $"aws_s3_bucket.{text}",
                        type = "aws_s3_bucket",
                        change = new { actions = new[] { "create" }, after = new { bucket = text } }
                    }
                }
            }),
            _ => JsonSerializer.SerializeToDocument(new
            {
                variables = new Dictionary<string, object?> { ["name"] = text, ["count"] = planSelector },
                planned_values = new { root_module = new { resources = Array.Empty<object>() } }
            })
        };
    }

    private static int Mod(int value, int modulus)
        => ((value % modulus) + modulus) % modulus;

    /// <summary>Strips path-hostile characters from generated strings so paths stay well-formed.</summary>
    private static string Sanitize(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
            return "x";

        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(raw.Where(c => !invalid.Contains(c) && !char.IsControl(c)).Take(24).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? "x" : cleaned;
    }
}
