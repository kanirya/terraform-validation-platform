using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;
using TerraformValidation.Domain.ValueObjects;
using TerraformValidation.Infrastructure.Observability;

namespace TerraformValidation.Workers;

public class QueueConsumerWorker : BackgroundService
{
    private const string WorkerName = nameof(QueueConsumerWorker);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<QueueConsumerWorker> _logger;
    private readonly WorkerConfig _config;
    private readonly PlatformMetrics? _metrics;

    public QueueConsumerWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<QueueConsumerWorker> logger,
        IOptions<WorkerConfig> config,
        PlatformMetrics? metrics = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _config = config.Value;
        _metrics = metrics;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var workerId = $"worker-{Guid.NewGuid():N}";
        _logger.LogInformation("QueueConsumerWorker {WorkerId} starting", workerId);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var queueManager = scope.ServiceProvider.GetRequiredService<IQueueManager>();
                var orchestrator = scope.ServiceProvider.GetRequiredService<IPipelineOrchestrator>();
                var workerManager = scope.ServiceProvider.GetRequiredService<IWorkerManager>();

                await workerManager.RegisterWorkerAsync(workerId, stoppingToken);

                var job = await queueManager.DequeueAsync(stoppingToken);

                if (job is null)
                {
                    await Task.Delay(_config.HeartbeatIntervalMs, stoppingToken);
                    continue;
                }

                // Enforce the global and per-environment concurrency limits (Requirements 18.1-18.4, 37.4).
                // A job that cannot start yet goes back to the head of the queue, keeping FIFO order.
                if (!await queueManager.AcquireSlotAsync(job.Environment, stoppingToken))
                {
                    await queueManager.RequeueAtHeadAsync(job, stoppingToken);
                    await Task.Delay(Math.Max(1000, _config.HeartbeatIntervalMs / 2), stoppingToken);
                    continue;
                }

                _logger.LogInformation(
                    "QueueConsumerWorker {WorkerId} processing run {RunId}",
                    workerId, job.RunId);

                try
                {
                    await orchestrator.ExecutePipelineAsync(job.RunId, stoppingToken, job.Request.WorkspaceId);
                    // Unit of work (one queued run) completed successfully (Requirement 2.3).
                    _metrics?.RecordWorkerOutcome(WorkerName, success: true);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw; // Re-throw to break outer loop
                }
                catch (Exception pipelineEx)
                {
                    _logger.LogError(pipelineEx, "Pipeline execution failed for run {RunId}", job.RunId);
                    _metrics?.RecordWorkerOutcome(WorkerName, success: false);
                    try
                    {
                        var runRepo = scope.ServiceProvider.GetRequiredService<IRunRepository>();
                        var run = await runRepo.FindByIdAsync(job.RunId, CancellationToken.None);
                        if (run != null && run.Status != RunStatus.Success && run.Status != RunStatus.Cancelled)
                        {
                            run.Status = RunStatus.Failed;
                            run.Error = new ExecutionError("WORKER_CRASH", pipelineEx.Message, run.CurrentStage.ToString(), null);
                            run.CompletedAt = DateTime.UtcNow;
                            run.UpdatedAt = DateTime.UtcNow;
                            await runRepo.UpdateAsync(run, CancellationToken.None);
                        }
                    }
                    catch (Exception markEx)
                    {
                        _logger.LogError(markEx, "Failed to mark run {RunId} as failed", job.RunId);
                    }
                }
                finally
                {
                    try { await queueManager.ReleaseSlotAsync(job.Environment, CancellationToken.None); }
                    catch (Exception releaseEx) { _logger.LogWarning(releaseEx, "Failed to release the concurrency slot for run {RunId}", job.RunId); }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "QueueConsumerWorker {WorkerId} encountered an error", workerId);
                await Task.Delay(5000, stoppingToken);
            }
        }

        _logger.LogInformation("QueueConsumerWorker {WorkerId} stopping", workerId);
    }
}
