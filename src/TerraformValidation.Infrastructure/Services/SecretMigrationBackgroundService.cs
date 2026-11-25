using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TerraformValidation.Infrastructure.Observability;
using TerraformValidation.Infrastructure.Secrets;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Backfills legacy-stored secrets into envelope encryption (Requirement 14). Follows the platform's
/// scoped-polling <see cref="BackgroundService"/> pattern (see
/// <see cref="AuditExportBackgroundService"/>, <see cref="RetentionCleanupBackgroundService"/>):
/// resolve a scope, do one unit of work, record the worker outcome, sleep.
///
/// <para>
/// Each pass delegates to <see cref="SecretMigrationRunner"/>, which converts unmigrated rows one at
/// a time and reports migrated/failed counts (14.1, 14.3, 14.4). Legacy columns are left in place, so
/// secrets that have not been converted yet — including any that failed — remain readable while the
/// backfill runs (14.2). Passes repeat on <see cref="Interval"/> so rows written by not-yet-migrated
/// write paths are picked up later; a pass with nothing to do stays quiet.
/// </para>
///
/// <para>
/// Envelope encryption is optional. When no KMS provider is configured the runner is not registered,
/// and this service logs once and exits without touching any data (graceful degradation,
/// Requirement 12.2).
/// </para>
/// </summary>
public class SecretMigrationBackgroundService : BackgroundService
{
    /// <summary>Delay before the first pass, letting the app finish starting up.</summary>
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(30);

    /// <summary>Interval between passes once the initial backfill has run.</summary>
    private static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    private const string WorkerName = nameof(SecretMigrationBackgroundService);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<SecretMigrationBackgroundService> _logger;
    private readonly PlatformMetrics? _metrics;

    public SecretMigrationBackgroundService(
        IServiceScopeFactory scopeFactory,
        ILogger<SecretMigrationBackgroundService> logger,
        PlatformMetrics? metrics = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _metrics = metrics;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!IsEnvelopeEncryptionConfigured())
        {
            _logger.LogInformation(
                "Secret migration not started: no KMS provider is configured (Secrets:KmsProvider). " +
                "Secrets continue to be read through their existing path.");
            return;
        }

        _logger.LogInformation("Secret migration background service starting");

        if (!await DelayAsync(StartupDelay, stoppingToken)) return;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var runner = scope.ServiceProvider.GetRequiredService<SecretMigrationRunner>();

                var report = await runner.RunAsync(stoppingToken);

                if (!report.NothingToDo)
                {
                    // Requirement 14.4: report migrated and failed counts on completion.
                    _logger.LogInformation(
                        "Secret migration pass completed: {MigratedCount} secret(s) migrated to envelope encryption, {FailedCount} failed.",
                        report.Migrated, report.Failed);
                }

                // Unit of work completed successfully (Requirement 2.3). Individual secret failures
                // are reported in the counts above and do not make the pass itself a failure.
                _metrics?.RecordWorkerOutcome(WorkerName, success: true);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Secret migration background service error");
                _metrics?.RecordWorkerOutcome(WorkerName, success: false);
            }

            if (!await DelayAsync(Interval, stoppingToken)) break;
        }
    }

    /// <summary>
    /// True when the envelope-encryption stack (KMS provider plus protector, and therefore the
    /// migration runner) is wired in.
    /// </summary>
    private bool IsEnvelopeEncryptionConfigured()
    {
        using var scope = _scopeFactory.CreateScope();
        return scope.ServiceProvider.GetService<SecretMigrationRunner>() is not null;
    }

    /// <summary>Sleeps for <paramref name="delay"/>; returns false when shutdown was requested.</summary>
    private static async Task<bool> DelayAsync(TimeSpan delay, CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(delay, stoppingToken);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
