using System.Diagnostics;
using Microsoft.Extensions.Logging;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Services;

public class GitCloneService
{
    private static readonly System.Text.RegularExpressions.Regex BranchNameRegex =
        new(@"^[a-zA-Z0-9][a-zA-Z0-9._/\-]*$", System.Text.RegularExpressions.RegexOptions.Compiled);

    private readonly ILogger<GitCloneService> _logger;

    public GitCloneService(ILogger<GitCloneService> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Clones or pulls the repository for the given VCS connection.
    /// Returns the full local path to the terraform directory within the cloned repo.
    /// </summary>
    public async Task<string> CloneOrPullAsync(VcsConnection vcs, CancellationToken ct = default)
    {
        if (!vcs.RepositoryUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Only HTTPS repository URLs are supported");

        if (!BranchNameRegex.IsMatch(vcs.Branch))
            throw new ArgumentException($"Invalid branch name: {vcs.Branch}");

        var repoDir = GetRepoDirectory(vcs.WorkspaceId);
        var authUrl = BuildAuthUrl(vcs.Provider, vcs.RepositoryUrl, vcs.PersonalAccessToken,
            vcs.OrganizationName, vcs.ProjectName);

        if (Directory.Exists(Path.Combine(repoDir, ".git")))
        {
            // Already cloned — fetch and checkout
            _logger.LogInformation("Pulling latest for workspace {WorkspaceId}", vcs.WorkspaceId);
            await RunGitAsync($"remote set-url origin {authUrl}", repoDir, ct);
            await RunGitAsync($"fetch origin", repoDir, ct);
            await RunGitAsync($"checkout {vcs.Branch}", repoDir, ct);
            await RunGitAsync($"reset --hard origin/{vcs.Branch}", repoDir, ct);
        }
        else
        {
            // Fresh clone
            _logger.LogInformation("Cloning repo for workspace {WorkspaceId}", vcs.WorkspaceId);
            Directory.CreateDirectory(repoDir);
            await RunGitAsync($"clone --branch {vcs.Branch} --single-branch {authUrl} .", repoDir, ct);
        }

        // Get current commit SHA
        var sha = (await RunGitAsync("rev-parse HEAD", repoDir, ct)).Trim();
        vcs.LastCommitSha = sha;
        vcs.LastSyncedAt = DateTime.UtcNow;
        vcs.LastSyncError = null;

        // Return the terraform directory path
        var tfDir = repoDir;
        if (!string.IsNullOrWhiteSpace(vcs.TerraformDirectory))
        {
            tfDir = Path.Combine(repoDir, vcs.TerraformDirectory.TrimStart('/').TrimStart('\\'));
        }

        return tfDir;
    }

    /// <summary>
    /// Tests if the PAT is valid by running git ls-remote.
    /// </summary>
    public async Task<bool> TestConnectionAsync(string provider, string repoUrl, string pat,
        string? org = null, string? project = null)
    {
        try
        {
            var authUrl = BuildAuthUrl(provider, repoUrl, pat, org, project);
            var tempDir = Path.GetTempPath();
            await RunGitAsync($"ls-remote {authUrl}", tempDir, CancellationToken.None);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "VCS connection test failed for {Provider} {RepoUrl}", provider, repoUrl);
            return false;
        }
    }

    private static string GetRepoDirectory(Guid workspaceId)
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "terraform-platform", "repos", workspaceId.ToString());
    }

    private static string BuildAuthUrl(string provider, string repoUrl, string pat,
        string? org = null, string? project = null)
    {
        if (provider.Equals("azuredevops", StringComparison.OrdinalIgnoreCase))
        {
            // Extract repo name from URL or use the URL directly
            // Format: https://{pat}@dev.azure.com/{org}/{project}/_git/{repo}
            if (!string.IsNullOrWhiteSpace(org) && !string.IsNullOrWhiteSpace(project))
            {
                var repoName = ExtractRepoName(repoUrl);
                return $"https://{pat}@dev.azure.com/{org}/{project}/_git/{repoName}";
            }
            // If org/project embedded in URL, inject PAT
            var uri = new Uri(repoUrl);
            return $"https://{pat}@{uri.Host}{uri.AbsolutePath}";
        }

        // GitHub: https://{pat}@github.com/owner/repo.git
        var ghUri = new Uri(repoUrl);
        var path = ghUri.AbsolutePath.TrimEnd('/');
        if (!path.EndsWith(".git")) path += ".git";
        return $"https://{pat}@{ghUri.Host}{path}";
    }

    private static string ExtractRepoName(string repoUrl)
    {
        // Handle URLs like https://github.com/org/repo or https://dev.azure.com/org/project/_git/repo
        var uri = new Uri(repoUrl);
        var segments = uri.AbsolutePath.Trim('/').Split('/');
        var name = segments[^1];
        if (name.EndsWith(".git")) name = name[..^4];
        return name;
    }

    private async Task<string> RunGitAsync(string arguments, string workingDir, CancellationToken ct)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = "git",
            Arguments = arguments,
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        process.Start();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(120));

        var stdout = await process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        var stderr = await process.StandardError.ReadToEndAsync(timeoutCts.Token);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw;
        }

        if (process.ExitCode != 0)
        {
            // Sanitize PAT from error messages
            var sanitizedErr = SanitizeOutput(stderr);
            throw new InvalidOperationException($"git {arguments.Split(' ')[0]} failed (exit {process.ExitCode}): {sanitizedErr}");
        }

        return stdout;
    }

    private static string SanitizeOutput(string output)
    {
        // Remove any PATs that might appear in error messages
        // PATs in URLs look like: https://ghp_xxx@github.com or https://pat@dev.azure.com
        return System.Text.RegularExpressions.Regex.Replace(
            output, @"https://[^@]+@", "https://***@");
    }
}
