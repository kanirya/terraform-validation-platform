using TerraformValidation.Application.DTOs;

namespace TerraformValidation.Application.Interfaces;

public interface IStsService
{
    Task<TemporaryCredentials> AssumeRoleAsync(string roleArn, string sessionName, int durationSeconds, CancellationToken ct = default);
}
