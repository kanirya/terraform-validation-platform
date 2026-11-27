using TerraformValidation.Domain.Models;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Application.DTOs;

public record ExecutionRequest(
    Guid RunId,
    Guid CorrelationId,
    EnvironmentName Environment,
    ExecutionMode Mode,
    string TerraformVersion,
    string SourceDir,
    int TimeoutMs,
    RetryConfig RetryConfig,
    string? TfvarsFilePath = null,
    Guid? WorkspaceId = null,
    bool RefreshFirst = false,
    ExecutionVariables? Variables = null);

/// <summary>
/// Variables resolved for a run (workspace variables merged with variable sets and environment
/// overrides). When supplied on an <see cref="ExecutionRequest"/>, engines use these instead of
/// reading workspace variables themselves. <see cref="SensitiveKeys"/> lists keys whose values must
/// never appear in logs or reports.
/// </summary>
public record ExecutionVariables(
    IReadOnlyDictionary<string, string> Terraform,
    IReadOnlyDictionary<string, string> Environment,
    IReadOnlySet<string> SensitiveKeys)
{
    public static ExecutionVariables Empty { get; } = new(
        new Dictionary<string, string>(),
        new Dictionary<string, string>(),
        new HashSet<string>(StringComparer.Ordinal));
}

public record ExecutionResult(
    Guid RunId,
    ExecutionStatus Status,
    PlanArtifactData? PlanArtifact,
    List<ExecutionLogEntry> Logs,
    ExecutionError? Error,
    int DurationMs,
    string? TerraformVersion,
    Dictionary<string, string>? ProviderVersions,
    string? PlanJson = null,
    ApplyOutcome? Apply = null);

/// <summary>Result of the automatic apply performed by local-apply (LocalStack) runs.</summary>
public record ApplyOutcome(bool Succeeded, string Output, string? Error);

public enum ExecutionStatus { Success, Failed, TimedOut, PartialFailure }

public record RetryConfig(int MaxAttempts, List<string> RetryableStages, int BackoffMs);

public record PlanArtifactData(Guid ArtifactId, string StorageBackend, string? S3Key, string? S3Bucket, long SizeBytes);
