using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Application.DTOs;

public record RunRequest(
    EnvironmentName Environment,
    ExecutionMode Mode,
    string? TerraformVersion,
    Domain.Models.SourceReference? SourceRef,
    string InitiatedBy,
    Guid? WorkspaceId = null,
    bool RefreshFirst = false);

public record TemporaryCredentials(
    string AccessKeyId,
    string SecretAccessKey,
    string SessionToken,
    DateTime Expiration,
    string SessionName,
    EnvironmentName EnvironmentName);

public record PermissionCheckResult(bool Sufficient, List<string> MissingPermissions);
