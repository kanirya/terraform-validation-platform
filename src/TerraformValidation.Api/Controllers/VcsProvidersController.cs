using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/vcs-providers")]
public class VcsProvidersController : ControllerBase
{
    private readonly PlatformDbContext _db;
    private readonly IHttpClientFactory _httpFactory;

    public VcsProvidersController(PlatformDbContext db, IHttpClientFactory httpFactory)
    {
        _db = db;
        _httpFactory = httpFactory;
    }

    [HttpGet]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var orgId = HttpContext.Items["OrgId"] as string;
        var query = _db.VcsProviders.AsQueryable();
        if (!string.IsNullOrEmpty(orgId) && Guid.TryParse(orgId, out var orgGuid))
            query = query.Where(p => p.PlatformOrganizationId == orgGuid);
        var providers = await query.OrderBy(p => p.Name).ToListAsync(ct);
        return Ok(providers.Select(MapProvider));
    }

    [HttpPost]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> Create([FromBody] CreateVcsProviderRequest req, CancellationToken ct)
    {
        // Test connection first
        var (ok, username, error) = await TestPatAsync(req.Provider, req.PersonalAccessToken, req.OrganizationName, ct);

        var provider = new VcsProvider
        {
            Id = Guid.NewGuid(),
            PlatformOrganizationId = Guid.TryParse(HttpContext.Items["OrgId"] as string, out var oid) ? oid : null,
            Name = req.Name,
            Provider = req.Provider,
            PersonalAccessToken = req.PersonalAccessToken,
            OrganizationName = req.OrganizationName,
            GitHubUsername = username,
            IsConnected = ok,
            LastError = error,
            LastTestedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };

        _db.VcsProviders.Add(provider);
        await _db.SaveChangesAsync(ct);
        return Ok(MapProvider(provider));
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateVcsProviderRequest req, CancellationToken ct)
    {
        var provider = await _db.VcsProviders.FindAsync(new object[] { id }, ct);
        if (provider is null) return NotFound();

        if (req.Name is not null) provider.Name = req.Name;
        if (req.PersonalAccessToken is not null)
        {
            provider.PersonalAccessToken = req.PersonalAccessToken;
            // Re-test connection with new PAT
            var (ok, username, error) = await TestPatAsync(provider.Provider, req.PersonalAccessToken, provider.OrganizationName, ct);
            provider.IsConnected = ok;
            provider.GitHubUsername = username;
            provider.LastError = error;
            provider.LastTestedAt = DateTime.UtcNow;
        }
        if (req.OrganizationName is not null) provider.OrganizationName = req.OrganizationName;
        provider.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);
        return Ok(MapProvider(provider));
    }

    [HttpPost("{id:guid}/test")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> TestConnection(Guid id, CancellationToken ct)
    {
        var provider = await _db.VcsProviders.FindAsync(new object[] { id }, ct);
        if (provider is null) return NotFound();

        var (ok, username, error) = await TestPatAsync(provider.Provider, provider.PersonalAccessToken, provider.OrganizationName, ct);
        provider.IsConnected = ok;
        provider.GitHubUsername = username;
        provider.LastError = error;
        provider.LastTestedAt = DateTime.UtcNow;
        provider.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        return Ok(new { success = ok, username, error });
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var provider = await _db.VcsProviders.FindAsync(new object[] { id }, ct);
        if (provider is null) return NotFound();
        _db.VcsProviders.Remove(provider);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>List repos using a saved provider's PAT</summary>
    [HttpGet("{id:guid}/repos")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> ListRepos(Guid id, [FromQuery] string? project, CancellationToken ct)
    {
        var provider = await _db.VcsProviders.FindAsync(new object[] { id }, ct);
        if (provider is null) return NotFound();

        var client = _httpFactory.CreateClient();

        if (provider.Provider == "github")
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", provider.PersonalAccessToken);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("TerraformPlatform/1.0");
            var repos = new List<object>();
            for (var page = 1; page <= 3; page++)
            {
                var resp = await client.GetAsync($"https://api.github.com/user/repos?per_page=100&page={page}&sort=updated", ct);
                if (!resp.IsSuccessStatusCode) break;
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                if (doc.RootElement.GetArrayLength() == 0) break;
                foreach (var r in doc.RootElement.EnumerateArray())
                    repos.Add(new { id = r.GetProperty("id").GetInt64(), name = r.GetProperty("name").GetString(), fullName = r.GetProperty("full_name").GetString(), cloneUrl = r.GetProperty("clone_url").GetString(), defaultBranch = r.GetProperty("default_branch").GetString(), isPrivate = r.GetProperty("private").GetBoolean() });
            }
            return Ok(repos);
        }
        else if (provider.Provider == "azuredevops")
        {
            var base64 = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes($":{provider.PersonalAccessToken}"));
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", base64);
            var org = provider.OrganizationName ?? "";
            var url = string.IsNullOrWhiteSpace(project)
                ? $"https://dev.azure.com/{org}/_apis/git/repositories?api-version=7.0"
                : $"https://dev.azure.com/{org}/{project}/_apis/git/repositories?api-version=7.0";
            var resp = await client.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return Ok(new List<object>());
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var repos = new List<object>();
            if (doc.RootElement.TryGetProperty("value", out var arr))
                foreach (var r in arr.EnumerateArray())
                    repos.Add(new { id = r.GetProperty("id").GetString(), name = r.GetProperty("name").GetString(), fullName = $"{org}/{r.GetProperty("name").GetString()}", cloneUrl = r.TryGetProperty("remoteUrl", out var ru) ? ru.GetString() : "", defaultBranch = r.TryGetProperty("defaultBranch", out var db) ? db.GetString()?.Replace("refs/heads/", "") : "main", isPrivate = true });
            return Ok(repos);
        }

        return Ok(new List<object>());
    }

    /// <summary>Browse a repo using a saved provider's PAT to find .tf and .tfvars files</summary>
    [HttpPost("{id:guid}/browse")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> BrowseRepo(Guid id, [FromBody] ProviderBrowseRequest req, CancellationToken ct)
    {
        var provider = await _db.VcsProviders.FindAsync(new object[] { id }, ct);
        if (provider is null) return NotFound();

        var client = _httpFactory.CreateClient();
        var files = new List<object>();
        var tfDirs = new HashSet<string>();
        var tfvarsFiles = new List<string>();

        try
        {
            if (provider.Provider == "github")
            {
                client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", provider.PersonalAccessToken);
                client.DefaultRequestHeaders.UserAgent.ParseAdd("TerraformPlatform/1.0");

                // Use recursive tree API for full scan
                var branch = req.Branch ?? "main";
                var treeUrl = $"https://api.github.com/repos/{req.RepoFullName}/git/trees/{branch}?recursive=1";
                var resp = await client.GetAsync(treeUrl, ct);
                if (resp.IsSuccessStatusCode)
                {
                    var json = await resp.Content.ReadAsStringAsync(ct);
                    using var doc = System.Text.Json.JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("tree", out var tree))
                    {
                        foreach (var item in tree.EnumerateArray())
                        {
                            var path = item.GetProperty("path").GetString() ?? "";
                            var type = item.GetProperty("type").GetString() ?? "";
                            var name = System.IO.Path.GetFileName(path);

                            if (type == "blob")
                            {
                                files.Add(new { name, type = "file", path });
                                if (name.EndsWith(".tf"))
                                {
                                    var dir = System.IO.Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "";
                                    tfDirs.Add(dir == "" ? "/" : dir);
                                }
                                if (name.EndsWith(".tfvars") || name.EndsWith(".tfvars.json"))
                                    tfvarsFiles.Add(path);
                            }
                        }
                    }
                }
            }
            else if (provider.Provider == "azuredevops")
            {
                var base64Pat = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes($":{provider.PersonalAccessToken}"));
                client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", base64Pat);

                var org = provider.OrganizationName ?? "";
                var url = $"https://dev.azure.com/{org}/{req.ProjectName}/_apis/git/repositories/{req.RepoName}/items?scopePath=/&recursionLevel=Full&api-version=7.0";
                var resp = await client.GetAsync(url, ct);
                if (resp.IsSuccessStatusCode)
                {
                    var json = await resp.Content.ReadAsStringAsync(ct);
                    using var doc = System.Text.Json.JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("value", out var items))
                    {
                        foreach (var item in items.EnumerateArray())
                        {
                            var path = item.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "";
                            var isFolder = item.TryGetProperty("isFolder", out var f) && f.GetBoolean();
                            var name = System.IO.Path.GetFileName(path);

                            if (!isFolder)
                            {
                                files.Add(new { name, type = "file", path = path.TrimStart('/') });
                                if (name.EndsWith(".tf"))
                                {
                                    var dir = System.IO.Path.GetDirectoryName(path)?.Replace('\\', '/').TrimStart('/') ?? "";
                                    tfDirs.Add(dir == "" ? "/" : dir);
                                }
                                if (name.EndsWith(".tfvars") || name.EndsWith(".tfvars.json"))
                                    tfvarsFiles.Add(path.TrimStart('/'));
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            return Ok(new { files, tfDirectories = new List<string>(), tfvarsFiles = new List<string>(), error = ex.Message });
        }

        return Ok(new { files, tfDirectories = tfDirs.OrderBy(d => d).ToList(), tfvarsFiles });
    }

    private async Task<(bool ok, string? username, string? error)> TestPatAsync(string provider, string pat, string? org, CancellationToken ct)
    {
        try
        {
            var client = _httpFactory.CreateClient();
            if (provider == "github")
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", pat);
                client.DefaultRequestHeaders.UserAgent.ParseAdd("TerraformPlatform/1.0");
                var resp = await client.GetAsync("https://api.github.com/user", ct);
                if (!resp.IsSuccessStatusCode) return (false, null, $"GitHub API returned {resp.StatusCode}");
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                var login = doc.RootElement.GetProperty("login").GetString();
                return (true, login, null);
            }
            else if (provider == "azuredevops")
            {
                var base64 = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes($":{pat}"));
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", base64);
                var resp = await client.GetAsync($"https://dev.azure.com/{org ?? ""}/_apis/projects?api-version=7.0&$top=1", ct);
                return (resp.IsSuccessStatusCode, org, resp.IsSuccessStatusCode ? null : $"Azure DevOps returned {resp.StatusCode}");
            }
            return (false, null, "Unknown provider");
        }
        catch (Exception ex) { return (false, null, ex.Message); }
    }

    private static object MapProvider(VcsProvider p) => new
    {
        p.Id, p.Name, p.Provider, p.OrganizationName, p.GitHubUsername,
        p.IsConnected, p.LastError, p.LastTestedAt, p.CreatedAt, p.UpdatedAt,
        personalAccessToken = "***"
    };
}

public record CreateVcsProviderRequest(string Name, string Provider, string PersonalAccessToken, string? OrganizationName = null);
public record UpdateVcsProviderRequest(string? Name = null, string? PersonalAccessToken = null, string? OrganizationName = null);

public record ProviderBrowseRequest(string RepoFullName, string? RepoName = null, string? Branch = null, string? ProjectName = null);
