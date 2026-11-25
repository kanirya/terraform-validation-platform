using System.IO;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Workers;

public class SessionCleanupWorker : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<SessionCleanupWorker> _logger;
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    public SessionCleanupWorker(IServiceProvider services, ILogger<SessionCleanupWorker> logger)
    {
        _services = services;
        _logger = logger;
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
                // Clean up old workspace temp directories (older than 24 hours)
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
        var maxAge = TimeSpan.FromHours(24);

        // Clean terraform workspace temp dirs
        var workspacesTempDir = Path.Combine(Path.GetTempPath(), "tf-platform-workspaces");
        CleanupOldDirectories(workspacesTempDir, maxAge);

        // Clean cloned repos
        var reposDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "terraform-platform", "repos");
        CleanupOldDirectories(reposDir, maxAge);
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
                    if (Directory.GetLastWriteTimeUtc(dir) < cutoff)
                    {
                        Directory.Delete(dir, recursive: true);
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
}
