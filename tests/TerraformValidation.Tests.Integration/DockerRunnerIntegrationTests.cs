using Docker.DotNet;
using Docker.DotNet.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.ValueObjects;
using TerraformValidation.Infrastructure.Docker;
using TerraformValidation.Infrastructure.Execution;
using Xunit.Abstractions;

namespace TerraformValidation.Tests.Integration;

/// <summary>
/// Runs a real plan in a Terraform runner container (the only engine allowed in production).
/// Previously the runner container exited immediately (the image's entrypoint is the terraform
/// binary), so every stage failed. Skips with a message when Docker is not reachable.
/// Needs network access to download the hashicorp/random provider.
/// </summary>
public class DockerRunnerIntegrationTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tfvp docker " + Guid.NewGuid().ToString("N")[..8]);

    public DockerRunnerIntegrationTests(ITestOutputHelper output)
    {
        _output = output;
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(_root, recursive: true);
        }
        catch { }
    }

    private sealed class FakeCredentials : ICredentialManager
    {
        public Task<TemporaryCredentials> AssumeRoleAsync(EnvironmentName envName, string runId, CancellationToken ct = default) =>
            Task.FromResult(new TemporaryCredentials("AKIATESTTESTTESTTEST", "fake-secret-access-key-value", "fake-session-token-value",
                DateTime.UtcNow.AddHours(1), $"tfvp-{runId}", envName));
        public Task RevokeCredentialsAsync(string sessionName, CancellationToken ct = default) => Task.CompletedTask;
        public Task<PermissionCheckResult> ValidatePermissionsAsync(TemporaryCredentials credentials, string[] requiredActions, CancellationToken ct = default) =>
            Task.FromResult(new PermissionCheckResult(true, new()));
    }

    private static async Task<DockerClient?> TryConnectAsync()
    {
        try
        {
            var client = new DockerClientConfiguration().CreateClient();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await client.System.PingAsync(cts.Token);
            return client;
        }
        catch
        {
            return null;
        }
    }

    [Fact]
    public async Task Plan_RunsInsideTheRunner_UsesRunVariables_AndRemovesTheContainer()
    {
        using var docker = await TryConnectAsync();
        if (docker is null)
        {
            _output.WriteLine("Docker is not reachable; the Docker runner test was skipped.");
            return;
        }

        var source = Path.Combine(_root, "source");
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "main.tf"),
            "variable \"suffix\" {\n  type = string\n}\n\nresource \"random_id\" \"x\" {\n  byte_length = 2\n  keepers = {\n    suffix = var.suffix\n  }\n}\n");

        var config = new ExecutionConfig { WorkingDirectoryRoot = Path.Combine(_root, "work"), DefaultTerraformVersion = "1.9.8" };
        var engine = new ExecutionEngine(
            new DockerManager(docker),
            new FakeCredentials(),
            NullLogger<ExecutionEngine>.Instance,
            Options.Create(config),
            Options.Create(new FeatureFlagsConfig()),
            Options.Create(new LocalStackConfig()));

        var runId = Guid.NewGuid();
        var request = new ExecutionRequest(
            RunId: runId,
            CorrelationId: Guid.NewGuid(),
            Environment: EnvironmentName.Dev,
            Mode: ExecutionMode.PlanOnly,
            TerraformVersion: "latest",
            SourceDir: source,
            TimeoutMs: 300_000,
            RetryConfig: new RetryConfig(2, new List<string> { "init", "plan" }, 2000),
            Variables: new ExecutionVariables(
                new Dictionary<string, string> { ["suffix"] = "from-run-variables" },
                new Dictionary<string, string>(),
                new HashSet<string>()));

        var result = await engine.ExecuteAsync(request);
        foreach (var log in result.Logs)
            _output.WriteLine($"[{log.Stage}] {(log.Message.Length > 300 ? log.Message[..300] : log.Message)}");

        Assert.True(result.Status == ExecutionStatus.Success, result.Error?.Message);
        Assert.NotNull(result.PlanJson);
        Assert.Contains("from-run-variables", result.PlanJson);
        Assert.Equal("1.9.8", result.TerraformVersion);
        Assert.Contains(result.ProviderVersions!, p => p.Key.EndsWith("hashicorp/random"));

        // The plan is kept per run in the working copy; the user's folder is untouched.
        var workingDir = TerraformWorkingDirectory.PathFor(config.WorkingDirectoryRoot!, null, runId, false);
        Assert.True(File.Exists(Path.Combine(workingDir, TerraformWorkingDirectory.PlanFileName(runId))));
        Assert.Equal(new[] { "main.tf" }, Directory.GetFileSystemEntries(source).Select(Path.GetFileName).ToArray());

        // Temporary credentials never appear in the run log.
        Assert.DoesNotContain(result.Logs, l => l.Message.Contains("fake-secret-access-key-value") || l.Message.Contains("fake-session-token-value"));

        // The runner container was removed.
        var leftovers = await docker.Containers.ListContainersAsync(new ContainersListParameters
        {
            All = true,
            Filters = new Dictionary<string, IDictionary<string, bool>>
            {
                ["label"] = new Dictionary<string, bool> { ["terraform-validation-runner=true"] = true }
            }
        });
        Assert.Empty(leftovers);
    }
}
