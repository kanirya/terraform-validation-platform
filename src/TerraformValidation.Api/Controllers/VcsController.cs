// Permission enforcement: handled by DeploymentModeMiddleware (local mode sets admin identity)
// and OrgScopeMiddleware (org context). In cloud mode, use ControllerPermissionExtensions for checks.
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1")]
public class VcsController : ControllerBase
{
    private readonly PlatformDbContext _db;
    private readonly GitCloneService _git;
    private readonly IHttpClientFactory _httpFactory;

    public VcsController(PlatformDbContext db, GitCloneService git, IHttpClientFactory httpFactory)
    {
        _db = db;
        _git = git;
        _httpFactory = httpFactory;
    }

    [HttpPost("workspaces/{workspaceId:guid}/vcs")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> Connect(Guid workspaceId, [FromBody] ConnectVcsRequest req, CancellationToken ct)
    {
        var ws = await _db.Workspaces.Include(w => w.VcsConnection).FirstOrDefaultAsync(w => w.Id == workspaceId, ct);
        if (ws is null) return NotFound(new { error = "Workspace not found" });
        if (ws.VcsConnection is not null) return BadRequest(new { error = "VCS already connected. Disconnect first." });

        var vcs = new VcsConnection
        {
            Id = Guid.NewGuid(),
            WorkspaceId = workspaceId,
            Provider = req.Provider,
            RepositoryUrl = req.RepositoryUrl,
            Branch = req.Branch ?? "main",
            TerraformDirectory = req.TerraformDirectory,
            TfvarsPath = req.TfvarsPath,
            PersonalAccessToken = req.PersonalAccessToken,
            OrganizationName = req.OrganizationName,
            ProjectName = req.ProjectName,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };

        _db.VcsConnections.Add(vcs);
        ws.SourceType = req.Provider;
        ws.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        return Ok(MapVcs(vcs));
    }

    [HttpGet("workspaces/{workspaceId:guid}/vcs")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> Get(Guid workspaceId, CancellationToken ct)
    {
        var vcs = await _db.VcsConnections.FirstOrDefaultAsync(v => v.WorkspaceId == workspaceId, ct);
        if (vcs is null) return Ok(new { connected = false });
        return Ok(MapVcs(vcs));
    }

    [HttpPut("workspaces/{workspaceId:guid}/vcs")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> Update(Guid workspaceId, [FromBody] UpdateVcsRequest req, CancellationToken ct)
    {
        var vcs = await _db.VcsConnections.FirstOrDefaultAsync(v => v.WorkspaceId == workspaceId, ct);
        if (vcs is null) return NotFound(new { error = "No VCS connection" });

        if (req.Branch is not null) vcs.Branch = req.Branch;
        if (req.TerraformDirectory is not null) vcs.TerraformDirectory = req.TerraformDirectory;
        if (req.TfvarsPath is not null) vcs.TfvarsPath = req.TfvarsPath;
        if (req.PersonalAccessToken is not null) vcs.PersonalAccessToken = req.PersonalAccessToken;
        vcs.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        return Ok(MapVcs(vcs));
    }

    [HttpDelete("workspaces/{workspaceId:guid}/vcs")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> Disconnect(Guid workspaceId, CancellationToken ct)
    {
        var vcs = await _db.VcsConnections.FirstOrDefaultAsync(v => v.WorkspaceId == workspaceId, ct);
        if (vcs is null) return NotFound();
        _db.VcsConnections.Remove(vcs);

        var ws = await _db.Workspaces.FindAsync(new object[] { workspaceId }, ct);
        if (ws is not null) { ws.SourceType = "local"; ws.UpdatedAt = DateTime.UtcNow; }

        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("workspaces/{workspaceId:guid}/vcs/sync")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> Sync(Guid workspaceId, CancellationToken ct)
    {
        var vcs = await _db.VcsConnections.FirstOrDefaultAsync(v => v.WorkspaceId == workspaceId, ct);
        if (vcs is null) return NotFound(new { error = "No VCS connection" });

        try
        {
            var localPath = await _git.CloneOrPullAsync(vcs, ct);
            vcs.UpdatedAt = DateTime.UtcNow;

            // Update workspace paths to point to cloned repo
            var ws = await _db.Workspaces.FindAsync(new object[] { workspaceId }, ct);
            if (ws is not null)
            {
                ws.TerraformDirectoryPath = localPath;
                if (!string.IsNullOrWhiteSpace(vcs.TfvarsPath))
                    ws.TfvarsFilePath = Path.Combine(localPath, vcs.TfvarsPath.TrimStart('/').TrimStart('\\'));
                ws.UpdatedAt = DateTime.UtcNow;
            }

            await _db.SaveChangesAsync(ct);
            return Ok(new { success = true, localPath, commitSha = vcs.LastCommitSha, syncedAt = vcs.LastSyncedAt });
        }
        catch (Exception ex)
        {
            vcs.LastSyncError = ex.Message;
            vcs.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(new { success = false, error = ex.Message });
        }
    }

    [HttpPost("vcs/test")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> TestConnection([FromBody] TestVcsRequest req, CancellationToken ct)
    {
        try
        {
            var client = _httpFactory.CreateClient();

            if (req.Provider.Equals("github", StringComparison.OrdinalIgnoreCase))
            {
                // Test by calling GitHub API /user endpoint
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", req.PersonalAccessToken);
                client.DefaultRequestHeaders.UserAgent.ParseAdd("TerraformPlatform/1.0");
                var resp = await client.GetAsync("https://api.github.com/user", ct);
                return Ok(new { success = resp.IsSuccessStatusCode });
            }
            else if (req.Provider.Equals("azuredevops", StringComparison.OrdinalIgnoreCase))
            {
                // Test by calling Azure DevOps API /projects endpoint
                var base64Pat = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes($":{req.PersonalAccessToken}"));
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", base64Pat);
                var org = req.OrganizationName ?? "";
                var resp = await client.GetAsync($"https://dev.azure.com/{org}/_apis/projects?api-version=7.0&$top=1", ct);
                return Ok(new { success = resp.IsSuccessStatusCode });
            }

            return Ok(new { success = false });
        }
        catch
        {
            return Ok(new { success = false });
        }
    }

    [HttpPost("vcs/repos")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> ListRepos([FromBody] ListReposRequest req, CancellationToken ct)
    {
        try
        {
            if (req.Provider.Equals("github", StringComparison.OrdinalIgnoreCase))
            {
                var repos = await ListGitHubReposAsync(req.PersonalAccessToken, ct);
                return Ok(repos);
            }
            else if (req.Provider.Equals("azuredevops", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(req.OrganizationName))
                    return BadRequest(new { error = "Organization name required for Azure DevOps" });
                var repos = await ListAzureDevOpsReposAsync(req.PersonalAccessToken, req.OrganizationName, req.ProjectName, ct);
                return Ok(repos);
            }
            return BadRequest(new { error = "Unsupported provider. Use 'github' or 'azuredevops'" });
        }
        catch (Exception ex)
        {
            return Ok(new List<object> { new { error = ex.Message } });
        }
    }

    private async Task<List<object>> ListGitHubReposAsync(string pat, CancellationToken ct)
    {
        var client = _httpFactory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", pat);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("TerraformPlatform/1.0");

        var repos = new List<object>();
        var page = 1;
        while (page <= 5) // max 5 pages = 500 repos
        {
            var resp = await client.GetAsync($"https://api.github.com/user/repos?per_page=100&page={page}&sort=updated", ct);
            if (!resp.IsSuccessStatusCode) break;
            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var arr = doc.RootElement;
            if (arr.GetArrayLength() == 0) break;

            foreach (var r in arr.EnumerateArray())
            {
                repos.Add(new
                {
                    id = r.GetProperty("id").GetInt64(),
                    name = r.GetProperty("name").GetString(),
                    fullName = r.GetProperty("full_name").GetString(),
                    htmlUrl = r.GetProperty("html_url").GetString(),
                    cloneUrl = r.GetProperty("clone_url").GetString(),
                    defaultBranch = r.GetProperty("default_branch").GetString(),
                    isPrivate = r.GetProperty("private").GetBoolean(),
                    updatedAt = r.GetProperty("updated_at").GetString(),
                });
            }
            page++;
        }
        return repos;
    }

    private async Task<List<object>> ListAzureDevOpsReposAsync(string pat, string org, string? project, CancellationToken ct)
    {
        var client = _httpFactory.CreateClient();
        var base64Pat = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes($":{pat}"));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", base64Pat);

        var repos = new List<object>();

        // If project specified, list repos in that project; otherwise list all projects first
        if (!string.IsNullOrWhiteSpace(project))
        {
            var resp = await client.GetAsync($"https://dev.azure.com/{org}/{project}/_apis/git/repositories?api-version=7.0", ct);
            if (!resp.IsSuccessStatusCode) return repos;
            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("value", out var arr))
            {
                foreach (var r in arr.EnumerateArray())
                {
                    repos.Add(new
                    {
                        id = r.GetProperty("id").GetString(),
                        name = r.GetProperty("name").GetString(),
                        fullName = $"{org}/{project}/{r.GetProperty("name").GetString()}",
                        htmlUrl = r.TryGetProperty("webUrl", out var wu) ? wu.GetString() : "",
                        cloneUrl = r.TryGetProperty("remoteUrl", out var ru) ? ru.GetString() : "",
                        defaultBranch = r.TryGetProperty("defaultBranch", out var db) ? db.GetString()?.Replace("refs/heads/", "") : "main",
                        isPrivate = true,
                        project = project,
                    });
                }
            }
        }
        else
        {
            // List all projects
            var projResp = await client.GetAsync($"https://dev.azure.com/{org}/_apis/projects?api-version=7.0", ct);
            if (!projResp.IsSuccessStatusCode) return repos;
            var projJson = await projResp.Content.ReadAsStringAsync(ct);
            using var projDoc = JsonDocument.Parse(projJson);
            if (projDoc.RootElement.TryGetProperty("value", out var projects))
            {
                foreach (var p in projects.EnumerateArray())
                {
                    var projName = p.GetProperty("name").GetString()!;
                    var repoResp = await client.GetAsync($"https://dev.azure.com/{org}/{projName}/_apis/git/repositories?api-version=7.0", ct);
                    if (!repoResp.IsSuccessStatusCode) continue;
                    var repoJson = await repoResp.Content.ReadAsStringAsync(ct);
                    using var repoDoc = JsonDocument.Parse(repoJson);
                    if (repoDoc.RootElement.TryGetProperty("value", out var repoArr))
                    {
                        foreach (var r in repoArr.EnumerateArray())
                        {
                            repos.Add(new
                            {
                                id = r.GetProperty("id").GetString(),
                                name = r.GetProperty("name").GetString(),
                                fullName = $"{org}/{projName}/{r.GetProperty("name").GetString()}",
                                htmlUrl = r.TryGetProperty("webUrl", out var wu) ? wu.GetString() : "",
                                cloneUrl = r.TryGetProperty("remoteUrl", out var ru) ? ru.GetString() : "",
                                defaultBranch = r.TryGetProperty("defaultBranch", out var db) ? db.GetString()?.Replace("refs/heads/", "") : "main",
                                isPrivate = true,
                                project = projName,
                            });
                        }
                    }
                }
            }
        }
        return repos;
    }

    /// <summary>
    /// Browse repo file tree via GitHub/Azure DevOps API to find .tf and .tfvars files.
    /// </summary>
    [HttpPost("vcs/browse")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> BrowseRepo([FromBody] BrowseRepoRequest req, CancellationToken ct)
    {
        try
        {
            var client = _httpFactory.CreateClient();

            if (req.Provider.Equals("github", StringComparison.OrdinalIgnoreCase))
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", req.PersonalAccessToken);
                client.DefaultRequestHeaders.UserAgent.ParseAdd("TerraformPlatform/1.0");

                // Get repo tree recursively
                var treePath = req.Path ?? "";
                var url = $"https://api.github.com/repos/{req.RepoFullName}/contents/{treePath}?ref={req.Branch ?? "main"}";
                var resp = await client.GetAsync(url, ct);
                if (!resp.IsSuccessStatusCode)
                    return Ok(new { files = new List<object>(), tfDirectories = new List<string>(), tfvarsFiles = new List<string>() });

                var json = await resp.Content.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(json);

                var files = new List<object>();
                var tfDirs = new HashSet<string>();
                var tfvarsFiles = new List<string>();

                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    var name = item.GetProperty("name").GetString() ?? "";
                    var type = item.GetProperty("type").GetString() ?? "";
                    var path = item.GetProperty("path").GetString() ?? "";

                    files.Add(new { name, type, path });

                    if (name.EndsWith(".tf"))
                    {
                        var dir = Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "";
                        tfDirs.Add(dir == "" ? "/" : dir);
                    }
                    if (name.EndsWith(".tfvars") || name.EndsWith(".tfvars.json"))
                        tfvarsFiles.Add(path);
                }

                return Ok(new { files, tfDirectories = tfDirs.OrderBy(d => d).ToList(), tfvarsFiles });
            }
            else if (req.Provider.Equals("azuredevops", StringComparison.OrdinalIgnoreCase))
            {
                var base64Pat = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes($":{req.PersonalAccessToken}"));
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", base64Pat);

                var scopePath = string.IsNullOrWhiteSpace(req.Path) ? "/" : $"/{req.Path}";
                var url = $"https://dev.azure.com/{req.OrganizationName}/{req.ProjectName}/_apis/git/repositories/{req.RepoName}/items?scopePath={scopePath}&recursionLevel=Full&api-version=7.0";
                var resp = await client.GetAsync(url, ct);
                if (!resp.IsSuccessStatusCode)
                    return Ok(new { files = new List<object>(), tfDirectories = new List<string>(), tfvarsFiles = new List<string>() });

                var json = await resp.Content.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(json);

                var files = new List<object>();
                var tfDirs = new HashSet<string>();
                var tfvarsFiles = new List<string>();

                if (doc.RootElement.TryGetProperty("value", out var items))
                {
                    foreach (var item in items.EnumerateArray())
                    {
                        var path = item.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "";
                        var isFolder = item.TryGetProperty("isFolder", out var f) && f.GetBoolean();
                        var name = Path.GetFileName(path);

                        files.Add(new { name, type = isFolder ? "dir" : "file", path = path.TrimStart('/') });

                        if (name.EndsWith(".tf"))
                        {
                            var dir = Path.GetDirectoryName(path)?.Replace('\\', '/').TrimStart('/') ?? "";
                            tfDirs.Add(dir == "" ? "/" : dir);
                        }
                        if (name.EndsWith(".tfvars") || name.EndsWith(".tfvars.json"))
                            tfvarsFiles.Add(path.TrimStart('/'));
                    }
                }

                return Ok(new { files, tfDirectories = tfDirs.OrderBy(d => d).ToList(), tfvarsFiles });
            }

            return BadRequest(new { error = "Unsupported provider" });
        }
        catch (Exception ex)
        {
            return Ok(new { files = new List<object>(), tfDirectories = new List<string>(), tfvarsFiles = new List<string>(), error = ex.Message });
        }
    }

    private static object MapVcs(VcsConnection v) => new
    {
        connected = true,
        v.Id, v.WorkspaceId, v.Provider, v.RepositoryUrl, v.Branch,
        v.TerraformDirectory, v.TfvarsPath, v.OrganizationName, v.ProjectName,
        v.LastCommitSha, v.LastSyncError, v.LastSyncedAt, v.CreatedAt, v.UpdatedAt,
        personalAccessToken = "***" // never return PAT
    };
}

public record ConnectVcsRequest(string Provider, string RepositoryUrl, string PersonalAccessToken,
    string? Branch = "main", string? TerraformDirectory = null, string? TfvarsPath = null,
    string? OrganizationName = null, string? ProjectName = null);

public record UpdateVcsRequest(string? Branch, string? TerraformDirectory, string? TfvarsPath, string? PersonalAccessToken);

public record TestVcsRequest(string Provider, string RepositoryUrl, string PersonalAccessToken,
    string? OrganizationName = null, string? ProjectName = null);

public record ListReposRequest(string Provider, string PersonalAccessToken,
    string? OrganizationName = null, string? ProjectName = null);

public record BrowseRepoRequest(string Provider, string PersonalAccessToken,
    string RepoFullName, string? RepoName = null, string? Branch = null, string? Path = null,
    string? OrganizationName = null, string? ProjectName = null);
