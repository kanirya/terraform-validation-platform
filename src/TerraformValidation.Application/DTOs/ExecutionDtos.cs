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
    bool RefreshFirst = false);

public record ExecutionResult(
    Guid RunId,
    ExecutionStatus Status,
    PlanArtifactData? PlanArtifact,
    List<ExecutionLogEntry> Logs,
    ExecutionError? Error,
    int DurationMs,
    string? TerraformVersion,
    Dictionary<string, string>? ProviderVersions,
    string? PlanJson = null);

public enum ExecutionStatus { Success, Failed, TimedOut, PartialFailure }

public record RetryConfig(int MaxAttempts, List<string> RetryableStages, int BackoffMs);

public record PlanArtifactData(Guid ArtifactId, string StorageBackend, string? S3Key, string? S3Bucket, long SizeBytes);
