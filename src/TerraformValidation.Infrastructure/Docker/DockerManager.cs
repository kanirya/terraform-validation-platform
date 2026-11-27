using Docker.DotNet;
using Docker.DotNet.Models;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Docker;

public class DockerManager : IDockerManager
{
    private const string RunnerLabel = "terraform-validation-runner";

    // The hashicorp/terraform image's entrypoint is the terraform binary, which exits immediately
    // when started without arguments. Runners must stay alive so stages can be exec'd into them.
    private static readonly string[] KeepAliveEntrypoint = { "/bin/sh", "-c" };
    private static readonly string[] KeepAliveCommand = { "trap 'exit 0' TERM INT; while :; do sleep 3600 & wait $!; done" };

    private readonly DockerClient _client;

    public DockerManager(DockerClient client)
    {
        _client = client;
    }

    public async Task<RunnerInstance> CreateRunnerAsync(RunnerConfig config, CancellationToken ct = default)
    {
        await EnsureImageAsync(config.Image, ct);

        var createParams = new CreateContainerParameters
        {
            Image = config.Image,
            Entrypoint = KeepAliveEntrypoint,
            Cmd = KeepAliveCommand,
            WorkingDir = "/workspace",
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
                AutoRemove = false,
                SecurityOpt = new List<string> { "no-new-privileges" },
            },
            Tty = false,
            AttachStdout = false,
            AttachStderr = false
        };

        var container = await _client.Containers.CreateContainerAsync(createParams, ct);
        await _client.Containers.StartContainerAsync(container.ID, new ContainerStartParameters(), ct);

        return new RunnerInstance(container.ID, config.Image, DateTime.UtcNow);
    }

    public Task<CommandResult> ExecuteInRunnerAsync(RunnerInstance runner, string command, int timeoutMs, CancellationToken ct = default) =>
        ExecAsync(runner, new[] { "/bin/sh", "-c", command }, null, timeoutMs, ct);

    public Task<CommandResult> ExecuteArgsInRunnerAsync(RunnerInstance runner, IReadOnlyList<string> args, string? workingDir, int timeoutMs, CancellationToken ct = default) =>
        ExecAsync(runner, args, workingDir, timeoutMs, ct);

    private async Task<CommandResult> ExecAsync(RunnerInstance runner, IReadOnlyList<string> cmd, string? workingDir, int timeoutMs, CancellationToken ct)
    {
        var startTime = DateTime.UtcNow;

        var execCreateParams = new ContainerExecCreateParameters
        {
            Cmd = cmd.ToList(),
            WorkingDir = workingDir,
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
            await _client.Containers.RemoveContainerAsync(runner.ContainerId,
                new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, ct);
        }
        catch (DockerContainerNotFoundException)
        {
            // Container already removed
        }
    }

    /// <summary>Pulls the image when it is not present locally (Docker does not pull on create).</summary>
    private async Task EnsureImageAsync(string image, CancellationToken ct)
    {
        try
        {
            await _client.Images.InspectImageAsync(image, ct);
            return;
        }
        catch (DockerImageNotFoundException) { }
        catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { }

        var (repository, tag) = SplitImage(image);
        await _client.Images.CreateImageAsync(
            new ImagesCreateParameters { FromImage = repository, Tag = tag },
            authConfig: null,
            progress: new Progress<JSONMessage>(),
            cancellationToken: ct);
    }

    internal static (string Repository, string Tag) SplitImage(string image)
    {
        var lastSlash = image.LastIndexOf('/');
        var lastColon = image.LastIndexOf(':');
        return lastColon > lastSlash
            ? (image[..lastColon], image[(lastColon + 1)..])
            : (image, "latest");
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

        var cpus = double.Parse(limit.Trim(), System.Globalization.CultureInfo.InvariantCulture);
        return (long)(cpus * 1_000_000_000);
    }
}
