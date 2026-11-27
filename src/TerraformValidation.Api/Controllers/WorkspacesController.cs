// Permission enforcement: handled by DeploymentModeMiddleware (local mode sets admin identity)
// and OrgScopeMiddleware (org context). In cloud mode, use ControllerPermissionExtensions for checks.
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TerraformValidation.Api.Auditing;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Exceptions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Auth;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Route("api/v1/workspaces")]
public class WorkspacesController : ControllerBase
{
    private readonly IWorkspaceService _workspaceService;
    private readonly WorkspacePermissionResolver _permissionResolver;
    private readonly PlatformDbContext _db;
    private readonly ITagService _tagService;
    private readonly IAuditLogger _auditLogger;

    public WorkspacesController(
        IWorkspaceService workspaceService,
        WorkspacePermissionResolver permissionResolver,
        PlatformDbContext db,
        ITagService tagService,
        IAuditLogger auditLogger)
    {
        _workspaceService = workspaceService;
        _permissionResolver = permissionResolver;
        _db = db;
        _tagService = tagService;
        _auditLogger = auditLogger;
    }

    [HttpPost]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> Create([FromBody] CreateWorkspaceRequest request, CancellationToken ct)
    {
        try
        {
            // Get org ID from context and pass to service
            var orgId = HttpContext.Items["OrgId"] as string;
            Guid? orgGuid = Guid.TryParse(orgId, out var g) ? g : null;
            var workspace = await _workspaceService.CreateAsync(request, ct, orgGuid);

            // Auditable event: workspace created (Requirement 23.1).
            await _auditLogger.LogAsync(this.BuildAuditEntry(
                operation: "workspace.created",
                outcome: "success",
                resourceType: "workspace",
                resourceId: workspace.Id.ToString(),
                organizationId: workspace.OrganizationId), ct);

            return CreatedAtAction(nameof(GetById), new { id = workspace.Id }, workspace);
        }
        catch (WorkspaceValidationException ex)
        {
            return BadRequest(new { errors = ex.Errors });
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { error = new { code = "CREATE_ERROR", message = ex.Message, inner = ex.InnerException?.Message } });
        }
    }

    [HttpGet]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> List([FromQuery] string? environment = null, [FromQuery] string? environmentTier = null, [FromQuery] string? tags = null, CancellationToken ct = default)
    {
        try
        {
            var orgId = HttpContext.Items["OrgId"] as string;
            var workspaces = await _workspaceService.ListAsync(environment, ct);

            // Environment tier is a filterable field on the workspace list (Requirement 6.5).
            if (!string.IsNullOrWhiteSpace(environmentTier))
            {
                var tierFilter = TerraformValidation.Domain.ValueObjects.EnvironmentTiers.Normalize(environmentTier);
                workspaces = workspaces.Where(w => w.EnvironmentTier == tierFilter).ToList();
            }

            // Strictly filter by organization — new orgs see only their own workspaces
            if (!string.IsNullOrEmpty(orgId) && Guid.TryParse(orgId, out var orgGuid))
            {
                var filtered = workspaces.Where(w => w.OrganizationId == orgGuid).ToList();

                // In local dev mode (synthetic admin with role claim "admin"), skip team filtering
                var isLocalAdmin = User.IsInRole("admin");
                if (!isLocalAdmin)
                {
                    // Extract userId from JWT claims
                    var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier)
                                   ?? User.FindFirstValue("sub");
                    if (Guid.TryParse(userIdStr, out var userId))
                    {
                        // Check if user is org admin — if yes, return all workspaces (existing behavior)
                        var isOrgAdmin = await _db.OrganizationMembers
                            .AnyAsync(m => m.UserId == userId && m.OrganizationId == orgGuid && m.Role == "admin", ct);

                        if (!isOrgAdmin)
                        {
                            // Join through TeamMember → TeamWorkspaceAccess to get accessible workspace IDs
                            var accessibleWorkspaceIds = await _db.TeamMembers
                                .Where(tm => tm.UserId == userId)
                                .SelectMany(tm => _db.TeamWorkspaceAccess
                                    .Where(twa => twa.TeamId == tm.TeamId)
                                    .Select(twa => twa.WorkspaceId))
                                .Distinct()
                                .ToListAsync(ct);

                            filtered = filtered.Where(w => accessibleWorkspaceIds.Contains(w.Id)).ToList();
                        }
                    }
                }

                // Apply tag filtering (AND logic)
                if (!string.IsNullOrEmpty(tags))
                {
                    var tagList = tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (tagList.Length > 0)
                    {
                        // Load workspace entities with tags for filtering
                        var wsIds = filtered.Select(w => w.Id).ToList();
                        var wsEntities = await _db.Workspaces.AsNoTracking()
                            .Where(w => wsIds.Contains(w.Id))
                            .Select(w => new { w.Id, w.Tags })
                            .ToListAsync(ct);
                        var tagsByWsId = wsEntities.ToDictionary(w => w.Id, w => w.Tags);

                        filtered = filtered.Where(w =>
                            tagsByWsId.TryGetValue(w.Id, out var wsTags) &&
                            tagList.All(t => wsTags.Contains(t)))
                            .ToList();
                    }
                }

                return Ok(filtered);
            }
            return Ok(workspaces);
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { error = new { code = "LIST_ERROR", message = ex.Message, inner = ex.InnerException?.Message } });
        }
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        var workspace = await _workspaceService.GetByIdAsync(id, ct);
        if (workspace is null)
            return NotFound(new { error = new { code = "NOT_FOUND", message = $"Workspace '{id}' not found" } });

        var orgClaim = User.FindFirst("org_id")?.Value;
        if (orgClaim != null && workspace.OrganizationId.ToString() != orgClaim)
            return Forbid();

        return Ok(workspace);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = "OperatorOrAdmin")]
    [TypeFilter(typeof(WorkspacePermissionAttribute), Arguments = new object[] { "settings" })]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateWorkspaceRequest request, [FromQuery] bool confirmDowngrade = false, CancellationToken ct = default)
    {
        var existing = await _workspaceService.GetByIdAsync(id, ct);
        if (existing is null)
            return NotFound(new { error = new { code = "NOT_FOUND", message = $"Workspace '{id}' not found" } });

        // Changing a workspace from production to a lower tier reduces protections and requires
        // explicit confirmation (Requirement 6.6).
        if (request.EnvironmentTier is not null &&
            TerraformValidation.Domain.ValueObjects.EnvironmentTiers.IsDowngradeFromProduction(existing.EnvironmentTier, request.EnvironmentTier) &&
            !confirmDowngrade)
        {
            return Conflict(new
            {
                error = new
                {
                    code = "DOWNGRADE_CONFIRMATION_REQUIRED",
                    message = $"Changing this workspace from 'production' to '{TerraformValidation.Domain.ValueObjects.EnvironmentTiers.Normalize(request.EnvironmentTier)}' reduces protections (approval gates, longer lock timeouts). Re-submit with confirmDowngrade=true to proceed.",
                    requiresConfirmation = true,
                    currentTier = existing.EnvironmentTier,
                    targetTier = TerraformValidation.Domain.ValueObjects.EnvironmentTiers.Normalize(request.EnvironmentTier)
                }
            });
        }

        try
        {
            var workspace = await _workspaceService.UpdateAsync(id, request, ct);
            return Ok(workspace);
        }
        catch (WorkspaceValidationException ex)
        {
            return BadRequest(new { errors = ex.Errors });
        }
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = "OperatorOrAdmin")]
    [TypeFilter(typeof(WorkspacePermissionAttribute), Arguments = new object[] { "delete" })]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var existing = await _workspaceService.GetByIdAsync(id, ct);
        await _workspaceService.DeleteAsync(id, ct);

        // Auditable event: workspace deleted (Requirement 23.1).
        await _auditLogger.LogAsync(this.BuildAuditEntry(
            operation: "workspace.deleted",
            outcome: "success",
            resourceType: "workspace",
            resourceId: id.ToString(),
            organizationId: existing?.OrganizationId), ct);

        return NoContent();
    }

    [HttpPost("{id:guid}/runs")]
    [Authorize(Policy = "OperatorOrAdmin")]
    [TypeFilter(typeof(WorkspacePermissionAttribute), Arguments = new object[] { "plan" })]
    public async Task<IActionResult> TriggerRun(Guid id, [FromQuery] bool refreshFirst = false, CancellationToken ct = default)
    {
        var initiatedBy = User.FindFirst(System.Security.Claims.ClaimTypes.Email)?.Value
            ?? User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var runId = await _workspaceService.TriggerRunAsync(id, ct, refreshFirst, initiatedBy);
        return CreatedAtAction(null, null, new { runId });
    }

    /// <summary>List runs that belong to this workspace (matched by terraform directory path)</summary>
    [HttpGet("{id:guid}/runs")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> ListRuns(Guid id, CancellationToken ct)
    {
        var ws = await _workspaceService.GetByIdAsync(id, ct);
        if (ws is null) return NotFound();

        // Get all runs and filter by workspace's terraform directory path
        var allRuns = await _workspaceService.ListRunsForWorkspaceAsync(id, ws.TerraformDirectoryPath, ct);
        return Ok(allRuns);
    }

    /// <summary>Get the current user's effective permissions on a workspace</summary>
    [HttpGet("{id:guid}/permissions")]
    [Authorize]
    public async Task<IActionResult> GetPermissions(Guid id, CancellationToken ct)
    {
        var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier)
                       ?? User.FindFirstValue("sub");
        if (!Guid.TryParse(userIdStr, out var userId))
            return Forbid();

        var permissions = await _permissionResolver.ResolveAsync(userId, id, ct);
        if (permissions is null)
            return StatusCode(403, new { error = new { code = "FORBIDDEN", message = "You do not have access to this workspace" } });

        return Ok(permissions);
    }

    /// <summary>Get org teams not yet assigned to this workspace</summary>
    [HttpGet("{id:guid}/available-teams")]
    [Authorize]
    public async Task<IActionResult> GetAvailableTeams(Guid id, CancellationToken ct)
    {
        var orgId = HttpContext.Items["OrgId"] as string;
        if (!Guid.TryParse(orgId, out var orgGuid))
            return BadRequest(new { error = "Organization context required" });

        // Get team IDs already assigned to this workspace
        var assignedTeamIds = await _db.TeamWorkspaceAccess
            .Where(twa => twa.WorkspaceId == id)
            .Select(twa => twa.TeamId)
            .ToListAsync(ct);

        // Query all teams in the org that are NOT already assigned
        var availableTeams = await _db.Teams
            .Where(t => t.OrganizationId == orgGuid && !assignedTeamIds.Contains(t.Id))
            .Select(t => new
            {
                t.Id,
                t.Name,
                t.Description,
                memberCount = t.Members.Count
            })
            .ToListAsync(ct);

        return Ok(availableTeams);
    }

    /// <summary>Replace workspace tags (admin only)</summary>
    [HttpPut("{id:guid}/tags")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> UpdateTags(Guid id, [FromBody] List<string> tags, CancellationToken ct)
    {
        try
        {
            await _tagService.SetTagsAsync(id, tags, ct);
            var updated = await _tagService.GetTagsAsync(id, ct);
            return Ok(updated);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = new { code = "VALIDATION_ERROR", message = ex.Message } });
        }
        catch (InvalidOperationException ex)
        {
            return NotFound(new { error = new { code = "NOT_FOUND", message = ex.Message } });
        }
    }

    /// <summary>Get distinct tags across all workspaces in the org (for autocomplete)</summary>
    [HttpGet("tags")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetOrgTags([FromQuery] string? prefix = null, CancellationToken ct = default)
    {
        var orgId = HttpContext.Items["OrgId"] as string;
        if (!Guid.TryParse(orgId, out var orgGuid))
            return BadRequest(new { error = "Organization context required" });

        var tags = await _tagService.GetOrgTagsAsync(orgGuid, prefix, ct);
        return Ok(tags);
    }
}
