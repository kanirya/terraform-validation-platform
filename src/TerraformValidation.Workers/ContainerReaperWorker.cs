using Docker.DotNet;
using Docker.DotNet.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Workers;

public class ContainerReaperWorker : BackgroundService
{
    private const string RunnerLabel = "terraform-validation-runner";
    private const int ReapIntervalMs = 60_000;
    private const int OrphanThresholdMultiplier = 2;
    private const int DefaultTimeoutMs = 300_000; // 5 minutes

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ContainerReaperWorker> _logger;

    public ContainerReaperWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<ContainerReaperWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("ContainerReaperWorker starting");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var dockerManager = scope.ServiceProvider.GetRequiredService<IDockerManager>();
                var dockerClient = scope.ServiceProvider.GetRequiredService<DockerClient>();

                var orphanThreshold = TimeSpan.FromMilliseconds(DefaultTimeoutMs * OrphanThresholdMultiplier);

                var containers = await dockerClient.Containers.ListContainersAsync(
                    new ContainersListParameters
                    {
                        All = true,
                        Filters = new Dictionary<string, IDictionary<string, bool>>
                        {
                            ["label"] = new Dictionary<string, bool>
                            {
                                [RunnerLabel] = true
                            }
                        }
                    }, stoppingToken);

                foreach (var container in containers)
                {
                    if (stoppingToken.IsCancellationRequested) break;

                    var createdAt = container.Created;
                    var age = DateTime.UtcNow - createdAt;

                    if (age > orphanThreshold)
                    {
                        _logger.LogWarning(
                            "Destroying orphaned container {ContainerId} (age: {Age})",
                            container.ID[..12], age);

                        var runner = new RunnerInstance(container.ID, container.Image, createdAt);
                        await dockerManager.DestroyRunnerAsync(runner, stoppingToken);
                    }
                }

                await Task.Delay(ReapIntervalMs, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "ContainerReaperWorker encountered an error");
                await Task.Delay(ReapIntervalMs, stoppingToken);
            }
        }

        _logger.LogInformation("ContainerReaperWorker stopping");
    }
}
