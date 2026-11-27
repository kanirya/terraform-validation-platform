using TerraformValidation.Application.DTOs;

namespace TerraformValidation.Application.Interfaces;

public interface IDockerManager
{
    /// <summary>Creates and starts a long-running runner container (pulling the image if it is missing).</summary>
    Task<RunnerInstance> CreateRunnerAsync(RunnerConfig config, CancellationToken ct = default);

    /// <summary>Runs a shell command line inside the runner (<c>/bin/sh -c</c>).</summary>
    Task<CommandResult> ExecuteInRunnerAsync(RunnerInstance runner, string command, int timeoutMs, CancellationToken ct = default);

    /// <summary>Runs a program with an argument vector (no shell) inside the runner.</summary>
    Task<CommandResult> ExecuteArgsInRunnerAsync(RunnerInstance runner, IReadOnlyList<string> args, string? workingDir, int timeoutMs, CancellationToken ct = default);

    Task DestroyRunnerAsync(RunnerInstance runner, CancellationToken ct = default);
}
