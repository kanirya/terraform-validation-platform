using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.ValueObjects;
using AppCostEstimate = TerraformValidation.Application.DTOs.CostEstimate;
using AppEnvironmentConfig = TerraformValidation.Application.Configuration.EnvironmentConfig;

namespace TerraformValidation.Infrastructure.Analysis;

/// <summary>
/// Policy-evaluation engine backed by Open Policy Agent. Selected by configuration
/// (<see cref="Policy.Engine"/> == "opa") and slots in behind the existing
/// <see cref="IPolicyEngine"/> abstraction so callers and the UI are unchanged.
///
/// The engine feeds the Terraform plan JSON to the <c>opa</c>/<c>conftest</c> binary
/// (path from <see cref="Policy.OpaPath"/>) evaluating it against the Rego policies under
/// <see cref="Policy.PolicyPath"/>. Each Rego outcome maps to a <see cref="PolicySeverity"/>
/// (Advisory, SoftMandatory, HardMandatory) and the overall status is computed with the same
/// precedence rule the built-in <see cref="PolicyEngine"/> uses, so a hard-mandatory Rego failure
/// applies the identical enforcement outcome (Requirements 16.1, 16.2, 16.3, 16.5).
///
/// Graceful degradation is a hard guarantee: when the binary or policy directory is absent, or
/// when evaluation errors for any reason, the engine returns
/// <see cref="PolicyEvaluationResult.Skipped(Guid, string)"/> with a reason and never throws to
/// the caller, so a run is never failed solely because OPA was unavailable (Requirement 16.4).
/// </summary>
public sealed class OpaPolicyEngine : IPolicyEngine
{
    private const string DefaultBinary = "opa";

    private readonly Policy _options;
    private readonly ILogger<OpaPolicyEngine> _logger;

    public OpaPolicyEngine(IOptions<Policy> options, ILogger<OpaPolicyEngine> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    // -----------------------------------------------------------------------
    // New data-driven evaluation (Rego-backed)
    // -----------------------------------------------------------------------
    public async Task<PolicyEvaluationResult> EvaluateAsync(
        Guid runId, Guid? workspaceId, Guid organizationId,
        JsonDocument planJson, AppCostEstimate? costEstimate,
        CancellationToken ct = default)
    {
        return await EvaluatePlanAsync(runId, planJson, ct);
    }

    public async Task<PolicyEvaluationResult> DryRunAsync(
        Guid policySetId, JsonDocument planJson, AppCostEstimate? costEstimate,
        CancellationToken ct = default)
    {
        // OPA policies are file/bundle based rather than persisted policy sets, so a dry run
        // evaluates the plan against the configured Rego policies just like a normal run.
        return await EvaluatePlanAsync(Guid.Empty, planJson, ct);
    }

    /// <summary>
    /// Core evaluation path shared by <see cref="EvaluateAsync"/> and <see cref="DryRunAsync"/>.
    /// Any unavailability or error results in a <see cref="PolicyEvaluationResult.Skipped(Guid, string)"/>;
    /// the run is never failed solely due to OPA (Requirement 16.4).
    /// </summary>
    private async Task<PolicyEvaluationResult> EvaluatePlanAsync(
        Guid runId, JsonDocument planJson, CancellationToken ct)
    {
        if (!TryGetPolicyDirectory(out var policyDir, out var unavailableReason))
        {
            _logger.LogInformation("OPA policy evaluation skipped for run {RunId}: {Reason}", runId, unavailableReason);
            return PolicyEvaluationResult.Skipped(runId, unavailableReason);
        }

        var binary = string.IsNullOrWhiteSpace(_options.OpaPath) ? DefaultBinary : _options.OpaPath!;
        var useConftest = IsConftest(binary);

        try
        {
            var outcomes = useConftest
                ? await RunConftestAsync(binary, policyDir, planJson, ct)
                : await RunOpaEvalAsync(binary, policyDir, planJson, ct);

            return MapOutcomes(outcomes);
        }
        catch (Exception ex)
        {
            // Any evaluation error => skipped with a reason, never throw to the caller
            // (Requirement 16.4).
            _logger.LogWarning(ex, "OPA policy evaluation failed for run {RunId}; recording skipped", runId);
            return PolicyEvaluationResult.Skipped(runId, $"OPA evaluation error: {ex.Message}");
        }
    }

    // -----------------------------------------------------------------------
    // Result mapping (pure, deterministic — exercised by Property 17)
    // -----------------------------------------------------------------------

    /// <summary>
    /// Maps a set of Rego outcomes into the existing <see cref="PolicyEvaluationResult"/> contract.
    /// Failures are bucketed by <see cref="PolicySeverity"/> and the overall status is derived with
    /// the same precedence the built-in <see cref="PolicyEngine"/> applies:
    /// <c>hard_mandatory_failed</c> &gt; <c>soft_mandatory_failed</c> &gt; <c>advisory_failed</c> &gt;
    /// <c>passed</c>. This guarantees a hard-mandatory Rego failure yields the identical enforcement
    /// outcome as the existing engine (Requirements 16.2, 16.3, 16.5).
    /// </summary>
    internal static PolicyEvaluationResult MapOutcomes(IReadOnlyList<RegoOutcome> outcomes)
    {
        var ruleEvaluations = outcomes
            .Select(o => new PolicyRuleEvaluation(
                PolicySetId: Guid.Empty,
                PolicySetName: "opa",
                RuleId: Guid.Empty,
                RuleName: o.PolicyName,
                ConditionType: "rego",
                Severity: o.Severity.ToString(),
                Passed: o.Passed,
                ViolationResource: o.Resource,
                ViolationDescription: o.Description))
            .ToList();

        var passed = ruleEvaluations.Count(r => r.Passed);
        var failedAdvisory = ruleEvaluations.Count(r => !r.Passed && r.Severity == nameof(PolicySeverity.Advisory));
        var failedSoft = ruleEvaluations.Count(r => !r.Passed && r.Severity == nameof(PolicySeverity.SoftMandatory));
        var failedHard = ruleEvaluations.Count(r => !r.Passed && r.Severity == nameof(PolicySeverity.HardMandatory));

        var overallStatus = failedHard > 0 ? "hard_mandatory_failed"
            : failedSoft > 0 ? "soft_mandatory_failed"
            : failedAdvisory > 0 ? "advisory_failed"
            : "passed";

        return new PolicyEvaluationResult(
            overallStatus, ruleEvaluations, ruleEvaluations.Count,
            passed, failedAdvisory, failedSoft, failedHard);
    }

    // -----------------------------------------------------------------------
    // conftest invocation + parsing
    // -----------------------------------------------------------------------

    /// <summary>
    /// Runs <c>conftest test &lt;plan.json&gt; --policy &lt;dir&gt; --all-namespaces --output json</c>.
    /// Conftest exits non-zero when it finds violations, so the exit code is not treated as an
    /// error; only a failure to start the process or unparsable output is an error (handled by the
    /// caller's skip path). Conftest's normalized output maps <c>deny</c>/<c>violation</c> rules to
    /// <c>failures</c> and <c>warn</c> rules to <c>warnings</c>.
    /// </summary>
    private async Task<List<RegoOutcome>> RunConftestAsync(
        string binary, string policyDir, JsonDocument planJson, CancellationToken ct)
    {
        var (stdout, _, _) = await RunProcessAsync(
            binary,
            planFile => new[] { "test", planFile, "--policy", policyDir, "--all-namespaces", "--output", "json" },
            planJson, ct);

        if (string.IsNullOrWhiteSpace(stdout))
            throw new InvalidOperationException("conftest produced no output");

        return ParseConftestOutput(stdout);
    }

    /// <summary>
    /// Parses <c>conftest --output json</c> results into <see cref="RegoOutcome"/>s. Each check
    /// result contributes: <c>successes</c> as passed outcomes, <c>warnings</c> as advisory
    /// failures, and <c>failures</c> as failures whose severity is read from the result metadata
    /// (defaulting to hard-mandatory). Pure/deterministic so it can be unit tested in isolation.
    /// </summary>
    internal static List<RegoOutcome> ParseConftestOutput(string json)
    {
        var outcomes = new List<RegoOutcome>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return outcomes;

        foreach (var check in doc.RootElement.EnumerateArray())
        {
            var ns = check.TryGetProperty("namespace", out var nsEl) && nsEl.ValueKind == JsonValueKind.String
                ? nsEl.GetString() ?? "main"
                : "main";

            // successes is an integer count of rules that passed.
            if (check.TryGetProperty("successes", out var succEl) && succEl.ValueKind == JsonValueKind.Number
                && succEl.TryGetInt32(out var successCount))
            {
                for (var i = 0; i < successCount; i++)
                    outcomes.Add(new RegoOutcome(ns, PolicySeverity.Advisory, Passed: true, null, null));
            }

            AppendResultEntries(check, "warnings", ns, PolicySeverity.Advisory, outcomes);
            AppendResultEntries(check, "failures", ns, PolicySeverity.HardMandatory, outcomes);
        }

        return outcomes;
    }

    private static void AppendResultEntries(
        JsonElement check, string property, string ns, PolicySeverity defaultSeverity, List<RegoOutcome> outcomes)
    {
        if (!check.TryGetProperty(property, out var entries) || entries.ValueKind != JsonValueKind.Array)
            return;

        foreach (var entry in entries.EnumerateArray())
        {
            var msg = entry.TryGetProperty("msg", out var msgEl) && msgEl.ValueKind == JsonValueKind.String
                ? msgEl.GetString()
                : null;

            var severity = defaultSeverity;
            string? resource = null;

            if (entry.TryGetProperty("metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object)
            {
                if (metadata.TryGetProperty("severity", out var sevEl) && sevEl.ValueKind == JsonValueKind.String)
                    severity = ParseSeverity(sevEl.GetString(), defaultSeverity);

                if (metadata.TryGetProperty("resource", out var resEl) && resEl.ValueKind == JsonValueKind.String)
                    resource = resEl.GetString();
            }

            outcomes.Add(new RegoOutcome(ns, severity, Passed: false, resource, msg));
        }
    }

    // -----------------------------------------------------------------------
    // opa eval invocation + parsing
    // -----------------------------------------------------------------------

    /// <summary>
    /// Runs <c>opa eval</c> against the conventional <c>data.terraform.deny</c> and
    /// <c>data.terraform.warn</c> rule sets. <c>deny</c> results map to failures (severity from
    /// each message's metadata, defaulting to hard-mandatory) and <c>warn</c> results map to
    /// advisory failures.
    /// </summary>
    private async Task<List<RegoOutcome>> RunOpaEvalAsync(
        string binary, string policyDir, JsonDocument planJson, CancellationToken ct)
    {
        var outcomes = new List<RegoOutcome>();

        var (denyStdout, _, _) = await RunProcessAsync(
            binary,
            planFile => new[] { "eval", "--format", "json", "--data", policyDir, "--input", planFile, "data.terraform.deny" },
            planJson, ct);
        outcomes.AddRange(ParseOpaEvalOutput(denyStdout, PolicySeverity.HardMandatory));

        var (warnStdout, _, _) = await RunProcessAsync(
            binary,
            planFile => new[] { "eval", "--format", "json", "--data", policyDir, "--input", planFile, "data.terraform.warn" },
            planJson, ct);
        outcomes.AddRange(ParseOpaEvalOutput(warnStdout, PolicySeverity.Advisory));

        return outcomes;
    }

    /// <summary>
    /// Parses an <c>opa eval --format json</c> document, extracting the evaluated expression value
    /// (expected to be an array of violation messages, each a string or an object carrying
    /// <c>msg</c>/<c>severity</c>/<c>resource</c>). Pure/deterministic.
    /// </summary>
    internal static List<RegoOutcome> ParseOpaEvalOutput(string json, PolicySeverity defaultSeverity)
    {
        var outcomes = new List<RegoOutcome>();
        if (string.IsNullOrWhiteSpace(json))
            return outcomes;

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Array)
            return outcomes;

        foreach (var resultItem in result.EnumerateArray())
        {
            if (!resultItem.TryGetProperty("expressions", out var expressions) || expressions.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var expression in expressions.EnumerateArray())
            {
                if (!expression.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
                    continue;

                foreach (var item in value.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        outcomes.Add(new RegoOutcome("terraform", defaultSeverity, Passed: false, null, item.GetString()));
                    }
                    else if (item.ValueKind == JsonValueKind.Object)
                    {
                        var msg = item.TryGetProperty("msg", out var msgEl) && msgEl.ValueKind == JsonValueKind.String
                            ? msgEl.GetString()
                            : item.GetRawText();

                        var severity = defaultSeverity;
                        if (item.TryGetProperty("severity", out var sevEl) && sevEl.ValueKind == JsonValueKind.String)
                            severity = ParseSeverity(sevEl.GetString(), defaultSeverity);

                        string? resource = item.TryGetProperty("resource", out var resEl) && resEl.ValueKind == JsonValueKind.String
                            ? resEl.GetString()
                            : null;

                        outcomes.Add(new RegoOutcome("terraform", severity, Passed: false, resource, msg));
                    }
                }
            }
        }

        return outcomes;
    }

    // -----------------------------------------------------------------------
    // Legacy methods (backward compatibility)
    // -----------------------------------------------------------------------

    /// <summary>
    /// Legacy evaluation returning the older <see cref="PolicyResult"/> shape. OPA failures map to
    /// <see cref="PolicyViolation"/>s; when OPA is unavailable this returns a compliant result with
    /// no violations so the run is never failed solely due to OPA unavailability.
    /// </summary>
    public async Task<PolicyResult> EvaluateAsync(
        JsonDocument planJson, AppEnvironmentConfig envConfig, CancellationToken ct = default)
    {
        var result = await EvaluatePlanAsync(Guid.Empty, planJson, ct);

        if (result.OverallStatus == PolicyEvaluationResult.StatusSkipped)
            return new PolicyResult(true, new List<PolicyViolation>(), 0);

        var violations = result.RuleEvaluations
            .Where(r => !r.Passed)
            .Select(r => new PolicyViolation(
                r.RuleName,
                r.ViolationResource ?? "plan",
                r.ViolationDescription ?? string.Empty,
                r.Severity))
            .ToList();

        var compliant = result.FailedHardMandatoryCount == 0 && result.FailedSoftMandatoryCount == 0;
        return new PolicyResult(compliant, violations, result.TotalRules);
    }

    public Task LoadPoliciesAsync(string policyDir, CancellationToken ct = default)
    {
        // OPA loads Rego policies from PolicyPath at evaluation time; there is no in-memory policy
        // cache to prime here. This is a no-op that preserves the interface contract.
        return Task.CompletedTask;
    }

    // -----------------------------------------------------------------------
    // Availability + process helpers
    // -----------------------------------------------------------------------

    /// <summary>
    /// Determines whether a Rego policy directory is configured and present. Absence yields a
    /// skip reason rather than an exception (Requirement 16.4).
    /// </summary>
    private bool TryGetPolicyDirectory(out string policyDir, out string unavailableReason)
    {
        policyDir = string.Empty;

        if (string.IsNullOrWhiteSpace(_options.PolicyPath))
        {
            unavailableReason = "OPA engine unavailable: no Rego policy path configured";
            return false;
        }

        if (!Directory.Exists(_options.PolicyPath) && !File.Exists(_options.PolicyPath))
        {
            unavailableReason = $"OPA engine unavailable: Rego policy path '{_options.PolicyPath}' not found";
            return false;
        }

        policyDir = _options.PolicyPath!;
        unavailableReason = string.Empty;
        return true;
    }

    private static bool IsConftest(string binary)
    {
        var name = Path.GetFileNameWithoutExtension(binary);
        return name.Contains("conftest", StringComparison.OrdinalIgnoreCase);
    }

    private static PolicySeverity ParseSeverity(string? raw, PolicySeverity fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return fallback;

        var normalized = raw.Replace("-", string.Empty).Replace("_", string.Empty).Replace(" ", string.Empty);
        return normalized.ToLowerInvariant() switch
        {
            "advisory" or "warn" or "warning" => PolicySeverity.Advisory,
            "soft" or "softmandatory" => PolicySeverity.SoftMandatory,
            "hard" or "hardmandatory" or "deny" or "violation" => PolicySeverity.HardMandatory,
            _ => fallback
        };
    }

    /// <summary>
    /// Writes the plan JSON to a temp file and shells out to the policy binary. Arguments are passed
    /// via <see cref="ProcessStartInfo.ArgumentList"/> (never interpolated into a shell string). The
    /// exit code is returned to the caller rather than thrown on, because tools like conftest exit
    /// non-zero when policy violations exist.
    /// </summary>
    private static async Task<(string Stdout, string Stderr, int ExitCode)> RunProcessAsync(
        string binary, Func<string, IEnumerable<string>> buildArgs, JsonDocument planJson, CancellationToken ct)
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"opa-plan-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(tempPath, planJson.RootElement.GetRawText(), ct);

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = binary,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (var arg in buildArgs(tempPath))
                psi.ArgumentList.Add(arg);

            using var process = new Process { StartInfo = psi };
            process.Start();

            var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
            var stderrTask = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);

            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            return (stdout, stderr, process.ExitCode);
        }
        finally
        {
            try { File.Delete(tempPath); } catch { /* best effort cleanup */ }
        }
    }

    /// <summary>
    /// A single normalized Rego outcome decoupled from the specific tool (opa/conftest) that
    /// produced it, so the mapper (<see cref="MapOutcomes"/>) can be tested in isolation.
    /// </summary>
    internal readonly record struct RegoOutcome(
        string PolicyName,
        PolicySeverity Severity,
        bool Passed,
        string? Resource,
        string? Description);
}
