using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Observability;

namespace TerraformValidation.Infrastructure.Services;

public class DriftDetectionBackgroundService : BackgroundService
{
    private const string WorkerName = nameof(DriftDetectionBackgroundService);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<DriftDetectionBackgroundService> _logger;
    private readonly PlatformMetrics? _metrics;

    public DriftDetectionBackgroundService(
        IServiceScopeFactory scopeFactory,
        ILogger<DriftDetectionBackgroundService> logger,
        PlatformMetrics? metrics = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _metrics = metrics;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("DriftDetection background service starting");
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var detector = scope.ServiceProvider.GetRequiredService<IDriftDetector>();
                await detector.ExecuteScheduledChecksAsync(stoppingToken);
                // Unit of work completed successfully (Requirement 2.3).
                _metrics?.RecordWorkerOutcome(WorkerName, success: true);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in drift detection background service");
                _metrics?.RecordWorkerOutcome(WorkerName, success: false);
            }
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        }
    }
}
