using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Route("api/v1/teams")]
public class TeamController : ControllerBase
{
    private readonly PlatformDbContext _db;
    public TeamController(PlatformDbContext db) => _db = db;

    [HttpGet]
    [Authorize]
    public async Task<IActionResult> List([FromQuery] Guid? orgId, CancellationToken ct)
    {
        var query = _db.Teams.AsQueryable();
        if (orgId.HasValue) query = query.Where(t => t.OrganizationId == orgId.Value);
        var teams = await query.Select(t => new {
            t.Id, t.Name, t.Description, t.OrganizationId, t.CreatedAt,
            memberCount = t.Members.Count,
            workspaceCount = t.WorkspaceAccess.Count
        }).ToListAsync(ct);
        return Ok(teams);
    }

    [HttpPost]
    [Authorize]
    public async Task<IActionResult> Create([FromBody] CreateTeamRequest req, CancellationToken ct)
    {
        if (!IsOrgAuthorized(req.OrganizationId))
            return Forbid();

        if (await _db.Teams.AnyAsync(t => t.OrganizationId == req.OrganizationId && t.Name == req.Name, ct))
            return Conflict(new { error = new { code = "DUPLICATE_NAME", message = "Team name already exists in this organization" } });

        var team = new Team { Id = Guid.NewGuid(), OrganizationId = req.OrganizationId, Name = req.Name, Description = req.Description, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        _db.Teams.Add(team);
        await _db.SaveChangesAsync(ct);
        return Ok(new { team.Id, team.Name, team.OrganizationId });
    }

    [HttpGet("{teamId:guid}")]
    [Authorize]
    public async Task<IActionResult> Get(Guid teamId, CancellationToken ct)
    {
        var team = await _db.Teams.Include(t => t.Members).ThenInclude(m => m.User)
            .Include(t => t.WorkspaceAccess).ThenInclude(a => a.Workspace)
            .FirstOrDefaultAsync(t => t.Id == teamId, ct);
        if (team is null) return NotFound();
        return Ok(new {
            team.Id, team.Name, team.Description, team.OrganizationId,
            members = team.Members.Select(m => new { m.UserId, m.User.Email, m.User.FullName, m.Role }),
            workspaces = team.WorkspaceAccess.Select(a => new { a.WorkspaceId, workspaceName = a.Workspace.Name, a.AccessLevel, a.CanPlan, a.CanApply, a.CanDestroy, a.CanManageVariables, a.CanManageSettings, a.CanDelete })
        });
    }

    [HttpPut("{teamId:guid}")]
    [Authorize]
    public async Task<IActionResult> Update(Guid teamId, [FromBody] UpdateTeamRequest req, CancellationToken ct)
    {
        var team = await _db.Teams.FindAsync(new object[] { teamId }, ct);
        if (team is null) return NotFound();
        if (!IsOrgAuthorized(team.OrganizationId)) return Forbid();
        if (req.Name is not null) team.Name = req.Name;
        if (req.Description is not null) team.Description = req.Description;
        team.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Ok(new { team.Id, team.Name });
    }

    [HttpDelete("{teamId:guid}")]
    [Authorize]
    public async Task<IActionResult> Delete(Guid teamId, CancellationToken ct)
    {
        var team = await _db.Teams.FindAsync(new object[] { teamId }, ct);
        if (team is null) return NotFound();
        if (!IsOrgAuthorized(team.OrganizationId)) return Forbid();
        _db.Teams.Remove(team);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("{teamId:guid}/members")]
    [Authorize]
    public async Task<IActionResult> AddMember(Guid teamId, [FromBody] AddTeamMemberRequest req, CancellationToken ct)
    {
        var team = await _db.Teams.FindAsync(new object[] { teamId }, ct);
        if (team is null) return NotFound();
        if (!IsOrgAuthorized(team.OrganizationId)) return Forbid();

        if (await _db.TeamMembers.AnyAsync(m => m.TeamId == teamId && m.UserId == req.UserId, ct))
            return BadRequest(new { error = "User is already a team member" });
        _db.TeamMembers.Add(new TeamMember { Id = Guid.NewGuid(), TeamId = teamId, UserId = req.UserId, Role = req.Role ?? "member", JoinedAt = DateTime.UtcNow });
        await _db.SaveChangesAsync(ct);

        // Audit log
        var actorId = GetUserId();
        if (actorId is not null)
        {
            _db.AccessAuditLogs.Add(new AccessAuditLog
            {
                Id = Guid.NewGuid(), OrganizationId = team.OrganizationId, Action = "member_added",
                ActorId = actorId.Value, TargetUserId = req.UserId, TeamId = teamId, Timestamp = DateTime.UtcNow
            });
            await _db.SaveChangesAsync(ct);
        }

        return Ok(new { teamId, req.UserId, role = req.Role ?? "member" });
    }

    [HttpDelete("{teamId:guid}/members/{userId:guid}")]
    [Authorize]
    public async Task<IActionResult> RemoveMember(Guid teamId, Guid userId, CancellationToken ct)
    {
        var team = await _db.Teams.FindAsync(new object[] { teamId }, ct);
        if (team is null) return NotFound();
        if (!IsOrgAuthorized(team.OrganizationId)) return Forbid();

        var member = await _db.TeamMembers.FirstOrDefaultAsync(m => m.TeamId == teamId && m.UserId == userId, ct);
        if (member is null) return NotFound();
        _db.TeamMembers.Remove(member);
        await _db.SaveChangesAsync(ct);

        // Audit log
        var actorId = GetUserId();
        if (actorId is not null)
        {
            _db.AccessAuditLogs.Add(new AccessAuditLog
            {
                Id = Guid.NewGuid(), OrganizationId = team.OrganizationId, Action = "member_removed",
                ActorId = actorId.Value, TargetUserId = userId, TeamId = teamId, Timestamp = DateTime.UtcNow
            });
            await _db.SaveChangesAsync(ct);
        }

        return NoContent();
    }

    /// <summary>Update a team member's role</summary>
    [HttpPut("{teamId:guid}/members/{userId:guid}")]
    [Authorize]
    public async Task<IActionResult> UpdateMemberRole(Guid teamId, Guid userId, [FromBody] UpdateTeamMemberRoleRequest req, CancellationToken ct)
    {
        if (req.Role is not "manager" and not "member")
            return BadRequest(new { error = new { code = "INVALID_ROLE", message = "Role must be 'manager' or 'member'" } });

        var member = await _db.TeamMembers.FirstOrDefaultAsync(m => m.TeamId == teamId && m.UserId == userId, ct);
        if (member is null) return NotFound();

        var previousRole = member.Role;
        member.Role = req.Role;
        await _db.SaveChangesAsync(ct);

        // Audit log
        var actorId = GetUserId();
        var team = await _db.Teams.FindAsync(new object[] { teamId }, ct);
        if (actorId is not null && team is not null)
        {
            _db.AccessAuditLogs.Add(new AccessAuditLog
            {
                Id = Guid.NewGuid(), OrganizationId = team.OrganizationId, Action = "role_changed",
                ActorId = actorId.Value, TargetUserId = userId, TeamId = teamId,
                Details = JsonSerializer.Serialize(new { previousRole, newRole = req.Role }),
                Timestamp = DateTime.UtcNow
            });
            await _db.SaveChangesAsync(ct);
        }

        return Ok(new { teamId, userId, role = req.Role });
    }

    /// <summary>Get org members not already in this team</summary>
    [HttpGet("{teamId:guid}/available-members")]
    [Authorize]
    public async Task<IActionResult> GetAvailableMembers(Guid teamId, CancellationToken ct)
    {
        var team = await _db.Teams.FindAsync(new object[] { teamId }, ct);
        if (team is null) return NotFound();

        var existingMemberIds = await _db.TeamMembers
            .Where(m => m.TeamId == teamId)
            .Select(m => m.UserId)
            .ToListAsync(ct);

        var available = await _db.OrganizationMembers
            .Where(m => m.OrganizationId == team.OrganizationId && !existingMemberIds.Contains(m.UserId))
            .Include(m => m.User)
            .Where(m => m.User.IsActive)
            .Select(m => new { userId = m.UserId, email = m.User.Email, fullName = m.User.FullName, orgRole = m.Role })
            .ToListAsync(ct);

        return Ok(available);
    }

    [HttpPost("{teamId:guid}/workspaces")]
    [Authorize]
    public async Task<IActionResult> AssignWorkspace(Guid teamId, [FromBody] AssignWorkspaceRequest req, CancellationToken ct)
    {
        if (await _db.Set<TeamWorkspaceAccess>().AnyAsync(a => a.TeamId == teamId && a.WorkspaceId == req.WorkspaceId, ct))
            return BadRequest(new { error = "Workspace already assigned to this team" });
        var access = new TeamWorkspaceAccess {
            Id = Guid.NewGuid(), TeamId = teamId, WorkspaceId = req.WorkspaceId,
            AccessLevel = req.AccessLevel ?? "read",
            CanPlan = req.CanPlan, CanApply = req.CanApply, CanDestroy = req.CanDestroy,
            CanManageVariables = req.CanManageVariables, CanManageSettings = req.CanManageSettings, CanDelete = req.CanDelete,
            CreatedAt = DateTime.UtcNow
        };
        _db.Set<TeamWorkspaceAccess>().Add(access);
        await _db.SaveChangesAsync(ct);

        // Audit log
        var actorId = GetUserId();
        var team = await _db.Teams.FindAsync(new object[] { teamId }, ct);
        if (actorId is not null && team is not null)
        {
            _db.AccessAuditLogs.Add(new AccessAuditLog
            {
                Id = Guid.NewGuid(), OrganizationId = team.OrganizationId, Action = "workspace_access_granted",
                ActorId = actorId.Value, TeamId = teamId, WorkspaceId = req.WorkspaceId,
                Details = JsonSerializer.Serialize(new { accessLevel = access.AccessLevel }),
                Timestamp = DateTime.UtcNow
            });
            await _db.SaveChangesAsync(ct);
        }

        return Ok(new { access.Id, access.TeamId, access.WorkspaceId, access.AccessLevel });
    }

    [HttpPut("{teamId:guid}/workspaces/{workspaceId:guid}")]
    [Authorize]
    public async Task<IActionResult> UpdateWorkspaceAccess(Guid teamId, Guid workspaceId, [FromBody] UpdateWorkspaceAccessRequest req, CancellationToken ct)
    {
        var validLevels = new[] { "admin", "write", "plan", "read" };
        if (req.AccessLevel is not null && !validLevels.Contains(req.AccessLevel))
            return BadRequest(new { error = new { code = "INVALID_ACCESS_LEVEL", message = "Access level must be one of: admin, write, plan, read" } });

        var access = await _db.Set<TeamWorkspaceAccess>().FirstOrDefaultAsync(a => a.TeamId == teamId && a.WorkspaceId == workspaceId, ct);
        if (access is null) return NotFound();

        // Capture previous values for audit
        var changes = new Dictionary<string, object>();
        if (req.AccessLevel is not null && req.AccessLevel != access.AccessLevel) changes["accessLevel"] = new { previous = access.AccessLevel, @new = req.AccessLevel };
        if (req.CanPlan.HasValue && req.CanPlan.Value != access.CanPlan) changes["canPlan"] = new { previous = access.CanPlan, @new = req.CanPlan.Value };
        if (req.CanApply.HasValue && req.CanApply.Value != access.CanApply) changes["canApply"] = new { previous = access.CanApply, @new = req.CanApply.Value };
        if (req.CanDestroy.HasValue && req.CanDestroy.Value != access.CanDestroy) changes["canDestroy"] = new { previous = access.CanDestroy, @new = req.CanDestroy.Value };
        if (req.CanManageVariables.HasValue && req.CanManageVariables.Value != access.CanManageVariables) changes["canManageVariables"] = new { previous = access.CanManageVariables, @new = req.CanManageVariables.Value };
        if (req.CanManageSettings.HasValue && req.CanManageSettings.Value != access.CanManageSettings) changes["canManageSettings"] = new { previous = access.CanManageSettings, @new = req.CanManageSettings.Value };
        if (req.CanDelete.HasValue && req.CanDelete.Value != access.CanDelete) changes["canDelete"] = new { previous = access.CanDelete, @new = req.CanDelete.Value };

        if (req.AccessLevel is not null) access.AccessLevel = req.AccessLevel;
        if (req.CanPlan.HasValue) access.CanPlan = req.CanPlan.Value;
        if (req.CanApply.HasValue) access.CanApply = req.CanApply.Value;
        if (req.CanDestroy.HasValue) access.CanDestroy = req.CanDestroy.Value;
        if (req.CanManageVariables.HasValue) access.CanManageVariables = req.CanManageVariables.Value;
        if (req.CanManageSettings.HasValue) access.CanManageSettings = req.CanManageSettings.Value;
        if (req.CanDelete.HasValue) access.CanDelete = req.CanDelete.Value;
        await _db.SaveChangesAsync(ct);

        // Audit log
        var actorId = GetUserId();
        var team = await _db.Teams.FindAsync(new object[] { teamId }, ct);
        if (actorId is not null && team is not null && changes.Count > 0)
        {
            _db.AccessAuditLogs.Add(new AccessAuditLog
            {
                Id = Guid.NewGuid(), OrganizationId = team.OrganizationId, Action = "permissions_updated",
                ActorId = actorId.Value, TeamId = teamId, WorkspaceId = workspaceId,
                Details = JsonSerializer.Serialize(changes),
                Timestamp = DateTime.UtcNow
            });
            await _db.SaveChangesAsync(ct);
        }

        return Ok(new { access.TeamId, access.WorkspaceId, access.AccessLevel, access.CanPlan, access.CanApply, access.CanDestroy, access.CanManageVariables, access.CanManageSettings, access.CanDelete });
    }

    [HttpDelete("{teamId:guid}/workspaces/{workspaceId:guid}")]
    [Authorize]
    public async Task<IActionResult> RevokeWorkspaceAccess(Guid teamId, Guid workspaceId, CancellationToken ct)
    {
        var access = await _db.Set<TeamWorkspaceAccess>().FirstOrDefaultAsync(a => a.TeamId == teamId && a.WorkspaceId == workspaceId, ct);
        if (access is null) return NotFound();
        _db.Set<TeamWorkspaceAccess>().Remove(access);
        await _db.SaveChangesAsync(ct);

        // Audit log
        var actorId = GetUserId();
        var team = await _db.Teams.FindAsync(new object[] { teamId }, ct);
        if (actorId is not null && team is not null)
        {
            _db.AccessAuditLogs.Add(new AccessAuditLog
            {
                Id = Guid.NewGuid(), OrganizationId = team.OrganizationId, Action = "workspace_access_revoked",
                ActorId = actorId.Value, TeamId = teamId, WorkspaceId = workspaceId,
                Timestamp = DateTime.UtcNow
            });
            await _db.SaveChangesAsync(ct);
        }

        return NoContent();
    }

    /// <summary>Get org workspaces not yet assigned to this team</summary>
    [HttpGet("{teamId:guid}/available-workspaces")]
    [Authorize]
    public async Task<IActionResult> GetAvailableWorkspaces(Guid teamId, CancellationToken ct)
    {
        var orgId = HttpContext.Items["OrgId"] as string;
        if (!Guid.TryParse(orgId, out var orgGuid))
            return BadRequest(new { error = "Organization context required" });

        var assignedWorkspaceIds = await _db.Set<TeamWorkspaceAccess>()
            .Where(twa => twa.TeamId == teamId)
            .Select(twa => twa.WorkspaceId)
            .ToListAsync(ct);

        var availableWorkspaces = await _db.Workspaces
            .Where(w => w.OrganizationId == orgGuid && !assignedWorkspaceIds.Contains(w.Id))
            .Select(w => new { w.Id, w.Name, w.TerraformDirectoryPath, w.EnvironmentName })
            .ToListAsync(ct);

        return Ok(availableWorkspaces);
    }

    private bool IsOrgAuthorized(Guid teamOrgId)
    {
        var orgClaim = User.FindFirst("org_id")?.Value;
        return orgClaim == null || teamOrgId.ToString() == orgClaim;
    }

    private Guid? GetUserId()
    {
        var claim = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return Guid.TryParse(claim, out var id) ? id : null;
    }
}

public record CreateTeamRequest(Guid OrganizationId, string Name, string? Description = null);
public record UpdateTeamRequest(string? Name = null, string? Description = null);
public record AddTeamMemberRequest(Guid UserId, string? Role = "member");
public record UpdateTeamMemberRoleRequest(string Role);
public record AssignWorkspaceRequest(Guid WorkspaceId, string? AccessLevel = "read", bool CanPlan = true, bool CanApply = false, bool CanDestroy = false, bool CanManageVariables = false, bool CanManageSettings = false, bool CanDelete = false);
public record UpdateWorkspaceAccessRequest(string? AccessLevel = null, bool? CanPlan = null, bool? CanApply = null, bool? CanDestroy = null, bool? CanManageVariables = null, bool? CanManageSettings = null, bool? CanDelete = null);
