using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Observability;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Periodically archives idle development workspaces and warns members before archival
/// (Requirement 7.3–7.5). Follows the existing <see cref="DriftDetectionBackgroundService"/>
/// pattern: a hosted service that resolves a scoped service and runs on a fixed interval.
/// </summary>
public class EnvironmentCleanupBackgroundService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    private const string WorkerName = nameof(EnvironmentCleanupBackgroundService);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<EnvironmentCleanupBackgroundService> _logger;
    private readonly PlatformMetrics? _metrics;

    public EnvironmentCleanupBackgroundService(
        IServiceScopeFactory scopeFactory,
        ILogger<EnvironmentCleanupBackgroundService> logger,
        PlatformMetrics? metrics = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _metrics = metrics;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Environment cleanup background service starting");
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var cleanup = scope.ServiceProvider.GetRequiredService<IEnvironmentCleanupService>();
                await cleanup.RunCleanupAsync(stoppingToken);
                // Unit of work completed successfully (Requirement 2.3).
                _metrics?.RecordWorkerOutcome(WorkerName, success: true);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in environment cleanup background service");
                _metrics?.RecordWorkerOutcome(WorkerName, success: false);
            }

            try
            {
                await Task.Delay(Interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
