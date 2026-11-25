using TerraformValidation.Application.DTOs;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Application.Interfaces;

public interface ICredentialManager
{
    Task<TemporaryCredentials> AssumeRoleAsync(EnvironmentName envName, string runId, CancellationToken ct = default);
    Task RevokeCredentialsAsync(string sessionName, CancellationToken ct = default);
    Task<PermissionCheckResult> ValidatePermissionsAsync(TemporaryCredentials credentials, string[] requiredActions, CancellationToken ct = default);
}
