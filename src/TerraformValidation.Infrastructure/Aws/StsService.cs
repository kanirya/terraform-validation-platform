using Amazon.SecurityToken;
using Amazon.SecurityToken.Model;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Infrastructure.Aws;

public class StsService : IStsService
{
    private readonly IAmazonSecurityTokenService _stsClient;

    public StsService(IAmazonSecurityTokenService stsClient)
    {
        _stsClient = stsClient;
    }

    public async Task<TemporaryCredentials> AssumeRoleAsync(
        string roleArn, string sessionName, int durationSeconds, CancellationToken ct = default)
    {
        var request = new AssumeRoleRequest
        {
            RoleArn = roleArn,
            RoleSessionName = sessionName,
            DurationSeconds = durationSeconds
        };

        var response = await _stsClient.AssumeRoleAsync(request, ct);
        var creds = response.Credentials;

        // Parse environment name from session name format "tfvp-{env}-{runId}"
        var environmentName = ParseEnvironmentFromSession(sessionName);

        return new TemporaryCredentials(
            AccessKeyId: creds.AccessKeyId,
            SecretAccessKey: creds.SecretAccessKey,
            SessionToken: creds.SessionToken,
            Expiration: creds.Expiration ?? DateTime.UtcNow.AddHours(1),
            SessionName: sessionName,
            EnvironmentName: environmentName);
    }

    private static EnvironmentName ParseEnvironmentFromSession(string sessionName)
    {
        // Expected format: "tfvp-{env}-{runId}"
        var parts = sessionName.Split('-');
        if (parts.Length >= 2)
        {
            var envPart = parts[1];
            if (EnvironmentName.TryParse(envPart, out var envName) && envName is not null)
                return envName;
        }

        return EnvironmentName.Dev;
    }
}
