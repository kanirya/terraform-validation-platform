using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Infrastructure.Terminal;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Hosted background service that periodically sweeps live PTY sessions and terminates any whose
/// elapsed time since <see cref="PtyLiveSession.LastActivityUtc"/> exceeds the configured idle
/// timeout (<see cref="TerminalRuntimeConfig.IdleTimeoutSeconds"/>, Requirement 4.8).
/// <para>
/// It is the <b>backstop for abnormal disconnects</b>: on a normal WebSocket close the
/// <c>TerminalBridge</c> disposes the <see cref="Application.Interfaces.IPtySession"/> immediately,
/// but if a socket drops without a clean close the owning session would otherwise leak. This reaper
/// catches those orphans once they cross the idle threshold, disposing the underlying shell process
/// and evicting the session from the <see cref="PtySessionRegistry"/> so it stops counting against
/// the per-user concurrency cap.
/// </para>
/// <para>
/// LSP idle shutdown is <b>self-managed</b> by <c>TerraformLsProcessManager</c> via
/// <see cref="LspRuntimeConfig.IdleTimeoutSeconds"/> (it schedules its own idle-shutdown timer on
/// last detach), so this reaper deliberately does not touch language-server sessions — there is no
/// public sweep hook on the LSP manager and none is added just for the reaper.
/// </para>
/// <para>
/// Follows the existing hosted-service pattern (see
/// <see cref="RetentionCleanupBackgroundService"/> / <see cref="DriftDetectionBackgroundService"/>):
/// a <see cref="BackgroundService"/> with a fixed sweep interval. An injectable
/// <see cref="TimeProvider"/> is used for the idle calculation so the sweep decision is
/// deterministically testable without wall-clock waits.
/// </para>
/// </summary>
public sealed class ProcessReaperService : BackgroundService
{
    /// <summary>Default cadence at which the reaper sweeps for idle sessions.</summary>
    public static readonly TimeSpan DefaultSweepInterval = TimeSpan.FromSeconds(30);

    private readonly PtySessionRegistry _registry;
    private readonly IOptionsMonitor<TerminalRuntimeConfig> _terminalConfig;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ProcessReaperService> _logger;
    private readonly TimeSpan _sweepInterval;

    public ProcessReaperService(
        PtySessionRegistry registry,
        IOptionsMonitor<TerminalRuntimeConfig> terminalConfig,
        TimeProvider timeProvider,
        ILogger<ProcessReaperService> logger)
        : this(registry, terminalConfig, timeProvider, logger, DefaultSweepInterval)
    {
    }

    /// <summary>
    /// Test-friendly constructor allowing the sweep interval to be overridden.
    /// </summary>
    internal ProcessReaperService(
        PtySessionRegistry registry,
        IOptionsMonitor<TerminalRuntimeConfig> terminalConfig,
        TimeProvider timeProvider,
        ILogger<ProcessReaperService> logger,
        TimeSpan sweepInterval)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _terminalConfig = terminalConfig ?? throw new ArgumentNullException(nameof(terminalConfig));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _sweepInterval = sweepInterval > TimeSpan.Zero ? sweepInterval : DefaultSweepInterval;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "Process reaper background service starting; sweeping PTY sessions every {Seconds}s",
            _sweepInterval.TotalSeconds);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SweepOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error while sweeping idle PTY sessions");
            }

            try
            {
                await Task.Delay(_sweepInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>
    /// Performs a single idle sweep: terminates every live PTY session whose elapsed time since its
    /// last activity strictly exceeds the configured idle timeout, then evicts it from the registry.
    /// Exposed for deterministic testing with a controllable <see cref="TimeProvider"/>.
    /// </summary>
    /// <param name="ct">A token to cancel the sweep.</param>
    /// <returns>The number of sessions that were reaped.</returns>
    public async Task<int> SweepOnceAsync(CancellationToken ct)
    {
        var idleTimeout = TimeSpan.FromSeconds(Math.Max(1, _terminalConfig.CurrentValue.IdleTimeoutSeconds));
        var now = _timeProvider.GetUtcNow();
        var reaped = 0;

        foreach (var live in _registry.GetLiveSessions())
        {
            ct.ThrowIfCancellationRequested();

            var idleFor = now - live.LastActivityUtc;
            if (idleFor <= idleTimeout)
            {
                // Activity within the idle window: leave the session alive.
                continue;
            }

            _logger.LogInformation(
                "Reaping idle PTY session {SessionId} for user {UserId} in workspace {WorkspaceId}; " +
                "idle for {IdleSeconds:F0}s exceeds timeout {TimeoutSeconds:F0}s",
                live.SessionId, live.UserId, live.WorkspaceId, idleFor.TotalSeconds, idleTimeout.TotalSeconds);

            try
            {
                await live.Session.DisposeAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex, "Failed to dispose idle PTY session {SessionId}; evicting it anyway", live.SessionId);
            }
            finally
            {
                _registry.Remove(live.SessionId);
            }

            reaped++;
        }

        return reaped;
    }
}
