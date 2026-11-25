using System.Collections.Concurrent;
using Amazon.SecurityToken;
using Amazon.SecurityToken.Model;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Infrastructure.Aws;

public class CredentialManager : ICredentialManager
{
    private readonly IConfigManager _configManager;
    private readonly IStsService _stsService;
    private readonly FeatureFlagsConfig _featureFlags;
    private readonly LocalStackConfig _localStackConfig;
    private readonly ConcurrentDictionary<string, TemporaryCredentials> _activeCredentials = new();

    public CredentialManager(
        IConfigManager configManager,
        IStsService stsService,
        IOptions<FeatureFlagsConfig> featureFlags,
        IOptions<LocalStackConfig> localStackConfig)
    {
        _configManager = configManager;
        _stsService = stsService;
        _featureFlags = featureFlags.Value;
        _localStackConfig = localStackConfig.Value;
    }

    public async Task<TemporaryCredentials> AssumeRoleAsync(
        EnvironmentName envName, string runId, CancellationToken ct = default)
    {
        var sessionName = $"tfvp-{envName.Value}-{runId}";

        // In LocalStack mode, return dummy credentials directly
        if (_featureFlags.EnableLocalstack)
        {
            var dummyCreds = new TemporaryCredentials(
                AccessKeyId: "test",
                SecretAccessKey: "test",
                SessionToken: "test-session-token",
                Expiration: DateTime.UtcNow.AddHours(1),
                SessionName: sessionName,
                EnvironmentName: envName);
            _activeCredentials[sessionName] = dummyCreds;
            return dummyCreds;
        }

        var envConfig = _configManager.GetEnvironmentConfig(envName);
        var credentials = await _stsService.AssumeRoleAsync(
            envConfig.RoleArn, sessionName, 3600, ct);

        _activeCredentials[sessionName] = credentials;
        return credentials;
    }

    public Task RevokeCredentialsAsync(string sessionName, CancellationToken ct = default)
    {
        _activeCredentials.TryRemove(sessionName, out _);
        return Task.CompletedTask;
    }

    public async Task<PermissionCheckResult> ValidatePermissionsAsync(
        TemporaryCredentials credentials, string[] requiredActions, CancellationToken ct = default)
    {
        // In LocalStack mode, always return sufficient — LocalStack doesn't enforce IAM
        if (_featureFlags.EnableLocalstack)
        {
            return new PermissionCheckResult(Sufficient: true, MissingPermissions: []);
        }

        try
        {
            var stsConfig = new AmazonSecurityTokenServiceConfig();
            using var stsClient = new AmazonSecurityTokenServiceClient(
                credentials.AccessKeyId,
                credentials.SecretAccessKey,
                credentials.SessionToken,
                stsConfig);

            await stsClient.GetCallerIdentityAsync(new GetCallerIdentityRequest(), ct);
            return new PermissionCheckResult(Sufficient: true, MissingPermissions: []);
        }
        catch (Exception)
        {
            return new PermissionCheckResult(
                Sufficient: false,
                MissingPermissions: requiredActions.ToList());
        }
    }
}
