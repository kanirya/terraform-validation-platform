using Docker.DotNet;
using Docker.DotNet.Models;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Docker;

public class DockerManager : IDockerManager
{
    private const string RunnerLabel = "terraform-validation-runner";

    private readonly DockerClient _client;

    public DockerManager(DockerClient client)
    {
        _client = client;
    }

    public async Task<RunnerInstance> CreateRunnerAsync(RunnerConfig config, CancellationToken ct = default)
    {
        var createParams = new CreateContainerParameters
        {
            Image = config.Image,
            Env = config.EnvironmentVariables
                .Select(kv => $"{kv.Key}={kv.Value}")
                .ToList(),
            Labels = new Dictionary<string, string>
            {
                [RunnerLabel] = "true"
            },
            HostConfig = new HostConfig
            {
                Binds = config.Volumes
                    .Select(v => $"{v.HostPath}:{v.ContainerPath}:{(v.ReadOnly ? "ro" : "rw")}")
                    .ToList(),
                NetworkMode = config.NetworkMode,
                Memory = ParseMemoryLimit(config.MemoryLimit),
                NanoCPUs = ParseCpuLimit(config.CpuLimit),
                AutoRemove = false
            },
            Tty = false,
            AttachStdout = false,
            AttachStderr = false
        };

        var container = await _client.Containers.CreateContainerAsync(createParams, ct);
        await _client.Containers.StartContainerAsync(container.ID, new ContainerStartParameters(), ct);

        return new RunnerInstance(container.ID, config.Image, DateTime.UtcNow);
    }

    public async Task<CommandResult> ExecuteInRunnerAsync(RunnerInstance runner, string command, int timeoutMs, CancellationToken ct = default)
    {
        var startTime = DateTime.UtcNow;

        var execCreateParams = new ContainerExecCreateParameters
        {
            Cmd = new[] { "/bin/sh", "-c", command },
            AttachStdout = true,
            AttachStderr = true,
            Tty = false
        };

        var exec = await _client.Exec.ExecCreateContainerAsync(runner.ContainerId, execCreateParams, ct);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);

        using var stream = await _client.Exec.StartAndAttachContainerExecAsync(exec.ID, false, timeoutCts.Token);
        var (stdout, stderr) = await stream.ReadOutputToEndAsync(timeoutCts.Token);

        var inspect = await _client.Exec.InspectContainerExecAsync(exec.ID, ct);
        var durationMs = (int)(DateTime.UtcNow - startTime).TotalMilliseconds;

        return new CommandResult(
            ExitCode: (int)inspect.ExitCode,
            Stdout: stdout,
            Stderr: stderr,
            DurationMs: durationMs);
    }

    public async Task DestroyRunnerAsync(RunnerInstance runner, CancellationToken ct = default)
    {
        try
        {
            await _client.Containers.StopContainerAsync(runner.ContainerId,
                new ContainerStopParameters { WaitBeforeKillSeconds = 5 }, ct);
        }
        catch (DockerContainerNotFoundException)
        {
            // Container already removed
        }

        try
        {
            await _client.Containers.RemoveContainerAsync(runner.ContainerId,
                new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, ct);
        }
        catch (DockerContainerNotFoundException)
        {
            // Container already removed
        }
    }

    internal static long ParseMemoryLimit(string limit)
    {
        if (string.IsNullOrWhiteSpace(limit))
            return 0;

        var trimmed = limit.Trim().ToLowerInvariant();

        if (trimmed.EndsWith("g"))
            return long.Parse(trimmed[..^1]) * 1024 * 1024 * 1024;
        if (trimmed.EndsWith("m"))
            return long.Parse(trimmed[..^1]) * 1024 * 1024;
        if (trimmed.EndsWith("k"))
            return long.Parse(trimmed[..^1]) * 1024;

        return long.Parse(trimmed);
    }

    internal static long ParseCpuLimit(string limit)
    {
        if (string.IsNullOrWhiteSpace(limit))
            return 0;

        var cpus = double.Parse(limit.Trim());
        return (long)(cpus * 1_000_000_000);
    }
}
