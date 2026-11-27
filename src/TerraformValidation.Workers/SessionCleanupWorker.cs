using System.IO;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Workers;

/// <summary>
/// Removes expired sessions and leftover temporary folders.
/// Only folders that are safe to lose are cleaned: per-run working copies of runs without a
/// workspace (after 7 days) and per-invocation AWS config folders (after 1 day). Workspace working
/// copies are kept (they hold LocalStack state and saved plans waiting to be applied), and cloned
/// VCS repositories are kept (they are the source directory of VCS-backed workspaces).
/// </summary>
public class SessionCleanupWorker : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<SessionCleanupWorker> _logger;
    private readonly ExecutionConfig _execution;
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    public SessionCleanupWorker(IServiceProvider services, ILogger<SessionCleanupWorker> logger, IOptions<ExecutionConfig>? execution = null)
    {
        _services = services;
        _logger = logger;
        _execution = execution?.Value ?? new ExecutionConfig();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _services.CreateScope();
                var sessionService = scope.ServiceProvider.GetRequiredService<ISessionService>();
                await sessionService.CleanExpiredSessionsAsync(stoppingToken);
                CleanupTempDirectories();
                _logger.LogInformation("Session cleanup completed");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Session cleanup failed");
            }

            await Task.Delay(Interval, stoppingToken);
        }
    }

    private void CleanupTempDirectories()
    {
        var root = string.IsNullOrWhiteSpace(_execution.WorkingDirectoryRoot) ? Path.GetTempPath() : _execution.WorkingDirectoryRoot!;
        CleanupOldDirectories(Path.Combine(root, "tf-platform-runs"), TimeSpan.FromDays(7));
        CleanupOldDirectories(Path.Combine(Path.GetTempPath(), "tf-platform-aws"), TimeSpan.FromDays(1));
    }

    private void CleanupOldDirectories(string baseDir, TimeSpan maxAge)
    {
        if (!Directory.Exists(baseDir)) return;
        try
        {
            var cutoff = DateTime.UtcNow - maxAge;
            foreach (var dir in Directory.GetDirectories(baseDir))
            {
                try
                {
                    if (LastActivityUtc(dir) < cutoff)
                    {
                        DeleteDirectory(dir);
                        _logger.LogInformation("Cleaned up temp directory {Dir}", dir);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to clean temp directory {Dir}", dir);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to enumerate temp directories in {BaseDir}", baseDir);
        }
    }

    /// <summary>A folder's own timestamp only changes when entries are added or removed; use its newest file.</summary>
    private static DateTime LastActivityUtc(string dir)
    {
        var newest = Directory.GetLastWriteTimeUtc(dir);
        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly))
        {
            var t = File.GetLastWriteTimeUtc(file);
            if (t > newest) newest = t;
        }
        return newest;
    }

    /// <summary>Deletes a folder tree, clearing read-only attributes (git and provider caches use them).</summary>
    private static void DeleteDirectory(string dir)
    {
        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            var attributes = File.GetAttributes(file);
            if ((attributes & FileAttributes.ReadOnly) != 0)
                File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
        }
        Directory.Delete(dir, recursive: true);
    }
}
