using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Domain.Models;
using TerraformValidation.Domain.ValueObjects;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Cleans up after interruptions (Requirement 19.5):
/// <list type="bullet">
/// <item>applies that were running when the server stopped are marked failed and their workspace unlocked;</item>
/// <item>runs stuck in Running far beyond the timeout, or in Queued for hours, are marked failed;</item>
/// <item>workspace locks older than the apply timeout are released;</item>
/// <item>once at startup, runs created before runs were linked to workspaces get their workspace id
/// (unambiguous directory matches only), so workspace features see their history.</item>
/// </list>
/// Assumes a single API instance, which is how the platform is deployed.
/// </summary>
public class RunRecoveryService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan QueuedLimit = TimeSpan.FromHours(2);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<RunRecoveryService> _logger;
    private readonly ExecutionConfig _execution;
    private readonly DateTime _processStart = Process.GetCurrentProcess().StartTime.ToUniversalTime();

    public RunRecoveryService(IServiceScopeFactory scopeFactory, ILogger<RunRecoveryService> logger, IOptions<ExecutionConfig> execution)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _execution = execution.Value;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken); }
        catch (OperationCanceledException) { return; }

        var first = true;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
                if (first) await BackfillWorkspaceIdsAsync(db, stoppingToken);
                await RecoverAsync(db, stoppingToken);
                first = false;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Run recovery pass failed");
            }

            try { await Task.Delay(Interval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    internal async Task RecoverAsync(PlatformDbContext db, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var applyLimit = TimeSpan.FromMilliseconds(_execution.ApplyTimeoutMs) + TimeSpan.FromMinutes(15);
        // Local-apply runs include an apply stage, so a running run may legitimately take as long as an apply.
        var runningLimit = TimeSpan.FromMilliseconds(Math.Max(_execution.DefaultTimeoutMs * 2.0, applyLimit.TotalMilliseconds));

        // Applies run in-process: one that started before this process did can no longer finish.
        var stuckApplies = await db.Runs
            .Where(r => r.ApplyStatus == "running" && (r.ApplyStartedAt == null || r.ApplyStartedAt < _processStart || r.ApplyStartedAt < now - applyLimit))
            .ToListAsync(ct);
        foreach (var run in stuckApplies)
        {
            run.ApplyStatus = "failed";
            run.ApplyError = "The apply was interrupted (server restart or timeout). Check the infrastructure and state, then plan again.";
            run.ApplyCompletedAt = now;
            var owners = new[] { $"apply:{run.Id}", run.Id.ToString() };
            await db.Workspaces.Where(w => w.LockedBy != null && owners.Contains(w.LockedBy))
                .ExecuteUpdateAsync(s => s.SetProperty(w => w.IsLocked, false).SetProperty(w => w.LockedBy, (string?)null).SetProperty(w => w.LockedAt, (DateTime?)null), ct);
        }

        var stuckRuns = await db.Runs
            // Pipelines also run in-process: a run last updated before this process started is orphaned.
            .Where(r => (r.Status == RunStatus.Running && (r.UpdatedAt < _processStart || r.UpdatedAt < now - runningLimit)) ||
                        (r.Status == RunStatus.Queued && r.CreatedAt < now - QueuedLimit))
            .ToListAsync(ct);
        foreach (var run in stuckRuns)
        {
            var wasQueued = run.Status == RunStatus.Queued;
            run.Status = RunStatus.Failed;
            run.Error = new ExecutionError(
                wasQueued ? "QUEUE_LOST" : "INTERRUPTED",
                wasQueued
                    ? "The run never started (it was lost from the queue, for example after a restart). Start it again."
                    : "The run stopped reporting progress (server restart or crash). Start it again.",
                run.CurrentStage.ToString(), null);
            run.CompletedAt = now;
            run.UpdatedAt = now;
        }

        // Locks older than any operation can last.
        var staleLocks = await db.Workspaces
            .Where(w => w.IsLocked && w.LockedAt != null && w.LockedAt < now - applyLimit)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.IsLocked, false).SetProperty(w => w.LockedBy, (string?)null).SetProperty(w => w.LockedAt, (DateTime?)null), ct);

        if (stuckApplies.Count + stuckRuns.Count > 0)
            await db.SaveChangesAsync(ct);
        if (stuckApplies.Count + stuckRuns.Count + staleLocks > 0)
            _logger.LogWarning("Recovered {Applies} interrupted apply(s), {Runs} stuck run(s) and {Locks} stale workspace lock(s)",
                stuckApplies.Count, stuckRuns.Count, staleLocks);
    }

    private async Task BackfillWorkspaceIdsAsync(PlatformDbContext db, CancellationToken ct)
    {
        var workspaces = await db.Workspaces.AsNoTracking()
            .Select(w => new { w.Id, w.TerraformDirectoryPath })
            .ToListAsync(ct);
        var byPath = workspaces
            .GroupBy(w => w.TerraformDirectoryPath, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);
        if (byPath.Count == 0) return;

        var unlinked = await db.Runs.Where(r => r.WorkspaceId == null).OrderByDescending(r => r.CreatedAt).Take(5000).ToListAsync(ct);
        var linked = 0;
        foreach (var run in unlinked)
        {
            var path = run.SourceRef?.Repository;
            if (path is not null && byPath.TryGetValue(path, out var id))
            {
                run.WorkspaceId = id;
                linked++;
            }
        }
        if (linked > 0)
        {
            await db.SaveChangesAsync(ct);
            _logger.LogInformation("Linked {Count} existing run(s) to their workspace", linked);
        }
    }
}
