using System.ComponentModel;
using System.Text;
using Microsoft.Extensions.Logging;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Execution;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Clones and updates VCS repositories for workspaces.
/// The personal access token is sent as an HTTP Authorization header through git's environment
/// configuration (<c>GIT_CONFIG_COUNT</c>), so it is never written to <c>.git/config</c>, never
/// appears in the process command line, and is never part of a remote URL.
/// </summary>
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
        if (!BranchNameRegex.IsMatch(vcs.Branch) || vcs.Branch.Contains(".."))
            throw new ArgumentException($"Invalid branch name: {vcs.Branch}");
        if (!await OutboundUrlGuard.IsSafeAsync(vcs.RepositoryUrl, ct))
            throw new ArgumentException("The repository host must be a public address");

        var repoDir = GetRepoDirectory(vcs.WorkspaceId);
        var remoteUrl = BuildRemoteUrl(vcs.Provider, vcs.RepositoryUrl, vcs.OrganizationName, vcs.ProjectName);
        var auth = AuthEnvironment(vcs.Provider, vcs.PersonalAccessToken);

        if (Directory.Exists(Path.Combine(repoDir, ".git")))
        {
            _logger.LogInformation("Pulling latest for workspace {WorkspaceId}", vcs.WorkspaceId);
            // Also removes a token embedded in the remote URL by older versions of this service.
            await RunGitAsync(new[] { "remote", "set-url", "origin", remoteUrl }, repoDir, auth, ct);
            await RunGitAsync(new[] { "fetch", "origin", vcs.Branch }, repoDir, auth, ct);
            await RunGitAsync(new[] { "checkout", "-B", vcs.Branch, $"origin/{vcs.Branch}" }, repoDir, auth, ct);
            await RunGitAsync(new[] { "reset", "--hard", $"origin/{vcs.Branch}" }, repoDir, auth, ct);
        }
        else
        {
            _logger.LogInformation("Cloning repo for workspace {WorkspaceId}", vcs.WorkspaceId);
            Directory.CreateDirectory(repoDir);
            await RunGitAsync(new[] { "clone", "--branch", vcs.Branch, "--single-branch", "--", remoteUrl, "." }, repoDir, auth, ct, timeoutSeconds: 600);
        }

        var sha = (await RunGitAsync(new[] { "rev-parse", "HEAD" }, repoDir, auth, ct)).Trim();
        vcs.LastCommitSha = sha;
        vcs.LastSyncedAt = DateTime.UtcNow;
        vcs.LastSyncError = null;

        var tfDir = repoDir;
        if (!string.IsNullOrWhiteSpace(vcs.TerraformDirectory))
        {
            var candidate = Path.GetFullPath(Path.Combine(repoDir, vcs.TerraformDirectory.TrimStart('/').TrimStart('\\')));
            var root = Path.GetFullPath(repoDir).TrimEnd(Path.DirectorySeparatorChar);
            if (!candidate.Equals(root, StringComparison.OrdinalIgnoreCase) &&
                !candidate.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The Terraform directory must be inside the repository");
            tfDir = candidate;
        }

        return tfDir;
    }

    /// <summary>Tests if the PAT is valid by running git ls-remote.</summary>
    public async Task<bool> TestConnectionAsync(string provider, string repoUrl, string pat,
        string? org = null, string? project = null)
    {
        try
        {
            if (!repoUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || !await OutboundUrlGuard.IsSafeAsync(repoUrl))
                return false;
            var remoteUrl = BuildRemoteUrl(provider, repoUrl, org, project);
            await RunGitAsync(new[] { "ls-remote", "--heads", remoteUrl }, Path.GetTempPath(), AuthEnvironment(provider, pat), CancellationToken.None);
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

    /// <summary>The remote URL without credentials.</summary>
    internal static string BuildRemoteUrl(string provider, string repoUrl, string? org = null, string? project = null)
    {
        if (provider.Equals("azuredevops", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(org) && !string.IsNullOrWhiteSpace(project))
        {
            return $"https://dev.azure.com/{Uri.EscapeDataString(org)}/{Uri.EscapeDataString(project)}/_git/{Uri.EscapeDataString(ExtractRepoName(repoUrl))}";
        }

        var uri = new Uri(repoUrl);
        var path = uri.AbsolutePath.TrimEnd('/');
        if (!provider.Equals("azuredevops", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".git")) path += ".git";
        return $"https://{uri.Host}{(uri.IsDefaultPort ? "" : ":" + uri.Port)}{path}";
    }

    /// <summary>
    /// git configuration passed through the environment: an Authorization header for this process
    /// only, no credential helpers or terminal prompts.
    /// </summary>
    internal static Dictionary<string, string> AuthEnvironment(string provider, string? pat)
    {
        var env = new Dictionary<string, string>
        {
            ["GIT_TERMINAL_PROMPT"] = "0",
            ["GCM_INTERACTIVE"] = "never",
            ["GIT_CONFIG_NOSYSTEM"] = "1",
        };
        var entries = new List<(string Key, string Value)> { ("credential.helper", "") };
        if (!string.IsNullOrEmpty(pat))
        {
            var user = provider.ToLowerInvariant() switch
            {
                "azuredevops" => "",
                "gitlab" => "oauth2",
                _ => "x-access-token",
            };
            var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{pat}"));
            entries.Add(("http.extraHeader", $"Authorization: Basic {basic}"));
        }
        env["GIT_CONFIG_COUNT"] = entries.Count.ToString();
        for (var i = 0; i < entries.Count; i++)
        {
            env[$"GIT_CONFIG_KEY_{i}"] = entries[i].Key;
            env[$"GIT_CONFIG_VALUE_{i}"] = entries[i].Value;
        }
        return env;
    }

    private static string ExtractRepoName(string repoUrl)
    {
        var uri = new Uri(repoUrl);
        var segments = uri.AbsolutePath.Trim('/').Split('/');
        var name = segments[^1];
        if (name.EndsWith(".git")) name = name[..^4];
        return name;
    }

    private async Task<string> RunGitAsync(IReadOnlyList<string> args, string workingDir, Dictionary<string, string> env,
        CancellationToken ct, int timeoutSeconds = 120)
    {
        ProcessRunResult result;
        try
        {
            result = await TerraformProcessRunner.RunAsync("git", args, workingDir, env, timeoutMs: timeoutSeconds * 1000, ct: ct);
        }
        catch (Win32Exception)
        {
            throw new InvalidOperationException("git is not installed on the server");
        }

        if (!result.Succeeded)
        {
            var message = result.TimedOut ? $"timed out after {timeoutSeconds}s" : SanitizeOutput(result.Stderr);
            throw new InvalidOperationException($"git {args[0]} failed (exit {result.ExitCode}): {message}");
        }
        return result.Stdout;
    }

    private static string SanitizeOutput(string output) =>
        // Tokens in URLs (left by older clones) and Authorization headers never reach callers or logs.
        System.Text.RegularExpressions.Regex.Replace(
            SanitizeHelper.Sanitize(output), @"https://[^@\s]+@|Basic [A-Za-z0-9+/=]+", "***");
}
