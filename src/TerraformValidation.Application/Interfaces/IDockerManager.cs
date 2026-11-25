using TerraformValidation.Application.DTOs;

namespace TerraformValidation.Application.Interfaces;

public interface IDockerManager
{
    Task<RunnerInstance> CreateRunnerAsync(RunnerConfig config, CancellationToken ct = default);
    Task<CommandResult> ExecuteInRunnerAsync(RunnerInstance runner, string command, int timeoutMs, CancellationToken ct = default);
    Task DestroyRunnerAsync(RunnerInstance runner, CancellationToken ct = default);
}
