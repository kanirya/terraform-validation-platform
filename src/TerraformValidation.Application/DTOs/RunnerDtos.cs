namespace TerraformValidation.Application.DTOs;

public record RunnerConfig(
    string Image,
    Dictionary<string, string> EnvironmentVariables,
    List<VolumeMount> Volumes,
    string NetworkMode,
    string MemoryLimit,
    string CpuLimit);

public record CommandResult(int ExitCode, string Stdout, string Stderr, int DurationMs);

public record VolumeMount(string HostPath, string ContainerPath, bool ReadOnly);

public record RunnerInstance(string ContainerId, string Image, DateTime CreatedAt);
