using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Domain.ValueObjects;
using TerraformValidation.Infrastructure.Analysis;
using Xunit.Abstractions;
using AppEnvironmentConfig = TerraformValidation.Application.Configuration.EnvironmentConfig;
using PolicyOptions = TerraformValidation.Application.Configuration.Policy;

namespace TerraformValidation.Tests.Integration;

/// <summary>
/// End-to-end evaluation of a representative Terraform plan against sample Rego policies
/// using the real <see cref="OpaPolicyEngine"/> and a real <c>opa</c>/<c>conftest</c> binary
/// (Requirement 16.1).
///
/// The policy binary is an optional external dependency, so the binary-dependent tests detect
/// availability first and return early with a clear message when no binary is on PATH (or named
/// by the <c>OPA_TEST_BINARY</c> environment variable) instead of failing the suite. The
/// unavailable-engine test is deterministic and always runs, asserting the documented graceful
/// skip behaviour (Requirement 16.4).
/// </summary>
public class OpaPolicyEvaluationIntegrationTests
{
    private const string BinaryOverrideVariable = "OPA_TEST_BINARY";

    private readonly ITestOutputHelper _output;

    public OpaPolicyEvaluationIntegrationTests(ITestOutputHelper output)
    {
        _output = output;
    }

    // ------------------------------------------------------------------
    // Deterministic: no policy binary required
    // ------------------------------------------------------------------

    /// <summary>
    /// Runs on every machine: an engine pointed at a nonexistent Rego policy path, and an engine
    /// with real policies but a nonexistent binary, both record the evaluation as skipped with a
    /// reason rather than failing the run.
    /// </summary>
    [Fact]
    public async Task UnavailableEngine_YieldsSkippedResult_WithoutBinary()
    {
        using var plan = LoadPlan("plan-violations.json");

        var missingPolicyPath = Path.Combine(Path.GetTempPath(), $"opa-missing-{Guid.NewGuid():N}", "policies");
        var missingBinary = Path.Combine(Path.GetTempPath(), $"opa-nobin-{Guid.NewGuid():N}.missing");

        var scenarios = new (string Name, PolicyOptions Options)[]
        {
            ("no policy path configured", new PolicyOptions { Engine = "opa", PolicyPath = null, OpaPath = null }),
            ("policy path absent from disk", new PolicyOptions { Engine = "opa", PolicyPath = missingPolicyPath, OpaPath = missingBinary }),
            ("policies present but binary missing", new PolicyOptions { Engine = "opa", PolicyPath = PolicyDirectory, OpaPath = missingBinary })
        };

        foreach (var (name, options) in scenarios)
        {
            var engine = new OpaPolicyEngine(Options.Create(options), NullLogger<OpaPolicyEngine>.Instance);

            var result = await engine.EvaluateAsync(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), plan, costEstimate: null);

            Assert.Equal(PolicyEvaluationResult.StatusSkipped, result.OverallStatus);
            Assert.Empty(result.RuleEvaluations);
            Assert.Equal(0, result.TotalRules);
            Assert.Equal(0, result.FailedHardMandatoryCount);
            Assert.DoesNotContain("failed", result.OverallStatus, StringComparison.OrdinalIgnoreCase);

            // The legacy contract stays compliant so the run is never failed by OPA alone.
            var legacy = await engine.EvaluateAsync(plan, new AppEnvironmentConfig { Name = "prod" });
            Assert.True(legacy.Compliant, $"scenario '{name}' should stay compliant");
            Assert.Empty(legacy.Violations);
        }
    }

    // ------------------------------------------------------------------
    // Binary-dependent: real Rego evaluation
    // ------------------------------------------------------------------

    /// <summary>
    /// Evaluates the violating plan against the sample policies: the <c>deny</c> rule must surface
    /// as a hard-mandatory failure driving the overall status to <c>hard_mandatory_failed</c>, and
    /// the <c>warn</c> rule must surface as an advisory failure
    /// (Requirements 16.1, 16.2, 16.3, 16.5).
    /// </summary>
    [Fact]
    public async Task RepresentativePlan_EvaluatedAgainstSampleRego_MapsDenyToHardMandatoryAndWarnToAdvisory()
    {
        var binary = ResolvePolicyBinary();
        if (binary is null)
        {
            _output.WriteLine(SkipMessage);
            return;
        }

        _output.WriteLine($"Evaluating with policy binary: {binary}");

        var engine = BuildEngine(binary);
        using var plan = LoadPlan("plan-violations.json");

        var result = await engine.EvaluateAsync(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), plan, costEstimate: null);

        _output.WriteLine($"Overall status: {result.OverallStatus}; hard={result.FailedHardMandatoryCount}, " +
                          $"soft={result.FailedSoftMandatoryCount}, advisory={result.FailedAdvisoryCount}");

        Assert.NotEqual(PolicyEvaluationResult.StatusSkipped, result.OverallStatus);

        // deny -> hard-mandatory failure, and hard-mandatory wins the status precedence.
        Assert.Equal(1, result.FailedHardMandatoryCount);
        Assert.Equal("hard_mandatory_failed", result.OverallStatus);

        // warn -> advisory failure, reported alongside the hard failure.
        Assert.Equal(1, result.FailedAdvisoryCount);
        Assert.Equal(0, result.FailedSoftMandatoryCount);

        var failures = result.RuleEvaluations.Where(r => !r.Passed).ToList();
        Assert.Equal(2, failures.Count);

        var hardFailure = Assert.Single(failures, r => r.Severity == nameof(PolicySeverity.HardMandatory));
        Assert.Contains("server-side encryption", hardFailure.ViolationDescription ?? string.Empty,
            StringComparison.OrdinalIgnoreCase);

        var advisoryFailure = Assert.Single(failures, r => r.Severity == nameof(PolicySeverity.Advisory));
        Assert.Contains("Owner tag", advisoryFailure.ViolationDescription ?? string.Empty,
            StringComparison.OrdinalIgnoreCase);

        // The legacy contract treats the hard-mandatory Rego failure as non-compliant, exactly as
        // the built-in engine does (Requirement 16.5).
        var legacy = await engine.EvaluateAsync(plan, new AppEnvironmentConfig { Name = "prod" });
        Assert.False(legacy.Compliant);
        Assert.NotEmpty(legacy.Violations);
    }

    /// <summary>
    /// A plan that satisfies both sample policies evaluates to the existing <c>passed</c> status
    /// with no failures of any severity (Requirements 16.1, 16.3).
    /// </summary>
    [Fact]
    public async Task CompliantPlan_EvaluatedAgainstSampleRego_Passes()
    {
        var binary = ResolvePolicyBinary();
        if (binary is null)
        {
            _output.WriteLine(SkipMessage);
            return;
        }

        var engine = BuildEngine(binary);
        using var plan = LoadPlan("plan-compliant.json");

        var result = await engine.EvaluateAsync(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), plan, costEstimate: null);

        _output.WriteLine($"Overall status: {result.OverallStatus}");

        Assert.Equal("passed", result.OverallStatus);
        Assert.Equal(0, result.FailedHardMandatoryCount);
        Assert.Equal(0, result.FailedSoftMandatoryCount);
        Assert.Equal(0, result.FailedAdvisoryCount);
        Assert.DoesNotContain(result.RuleEvaluations, r => !r.Passed);

        var legacy = await engine.EvaluateAsync(plan, new AppEnvironmentConfig { Name = "prod" });
        Assert.True(legacy.Compliant);
        Assert.Empty(legacy.Violations);
    }

    /// <summary>
    /// Always-running diagnostic that records whether the binary-dependent assertions above ran or
    /// were skipped, so a green suite is never mistaken for full coverage.
    /// </summary>
    [Fact]
    public void PolicyBinaryAvailability_IsReported()
    {
        var binary = ResolvePolicyBinary();
        _output.WriteLine(binary is null
            ? "opa/conftest NOT available - binary-dependent OPA evaluation tests returned early."
            : $"opa/conftest available at '{binary}' - binary-dependent OPA evaluation tests executed.");

        // Fixtures must always be present regardless of binary availability.
        Assert.True(Directory.Exists(PolicyDirectory), $"missing Rego fixtures at {PolicyDirectory}");
        Assert.True(File.Exists(Path.Combine(PolicyDirectory, "terraform.rego")));
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private static string SkipMessage =>
        $"Skipped: no 'opa' or 'conftest' binary found on PATH and {BinaryOverrideVariable} is unset. " +
        "Install OPA/Conftest (or set the variable to a binary path) to exercise real Rego evaluation.";

    private static string FixtureRoot => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Opa");

    private static string PolicyDirectory => Path.Combine(FixtureRoot, "policies");

    private static OpaPolicyEngine BuildEngine(string binary)
    {
        var options = new PolicyOptions
        {
            Engine = "opa",
            OpaPath = binary,
            PolicyPath = PolicyDirectory
        };

        return new OpaPolicyEngine(Options.Create(options), NullLogger<OpaPolicyEngine>.Instance);
    }

    private static JsonDocument LoadPlan(string fileName)
    {
        var path = Path.Combine(FixtureRoot, "plans", fileName);
        Assert.True(File.Exists(path), $"missing plan fixture at {path}");
        return JsonDocument.Parse(File.ReadAllText(path));
    }

    /// <summary>
    /// Resolves a usable policy binary: an explicit <c>OPA_TEST_BINARY</c> override first, then
    /// <c>opa</c> and <c>conftest</c> looked up on PATH. Returns null when none is available.
    /// </summary>
    private static string? ResolvePolicyBinary()
    {
        var overridePath = Environment.GetEnvironmentVariable(BinaryOverrideVariable);
        if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
            return overridePath;

        foreach (var name in new[] { "opa", "conftest" })
        {
            var resolved = FindOnPath(name);
            if (resolved is not null)
                return resolved;
        }

        return null;
    }

    private static string? FindOnPath(string command)
    {
        var pathVariable = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathVariable))
            return null;

        var extensions = OperatingSystem.IsWindows()
            ? new[] { ".exe", ".cmd", ".bat", string.Empty }
            : new[] { string.Empty };

        foreach (var rawDirectory in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = rawDirectory.Trim('"');
            if (directory.Length == 0)
                continue;

            foreach (var extension in extensions)
            {
                string candidate;
                try
                {
                    candidate = Path.Combine(directory, command + extension);
                }
                catch (ArgumentException)
                {
                    // Malformed PATH entry; ignore it.
                    break;
                }

                if (File.Exists(candidate))
                    return candidate;
            }
        }

        return null;
    }
}
