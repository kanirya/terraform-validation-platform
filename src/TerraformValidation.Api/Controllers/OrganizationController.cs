using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Auth;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Route("api/v1/organizations")]
public class OrganizationController : ControllerBase
{
    private readonly PlatformDbContext _db;
    private readonly AuthService _auth;

    public OrganizationController(PlatformDbContext db, AuthService auth) { _db = db; _auth = auth; }

    [HttpGet]
    [Authorize]
    public async Task<IActionResult> ListMyOrgs(CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        var orgs = await _auth.GetUserOrgsAsync(userId.Value, ct);
        return Ok(orgs);
    }

    [HttpGet("{orgId:guid}")]
    [Authorize]
    public async Task<IActionResult> GetOrg(Guid orgId, CancellationToken ct)
    {
        var userOrgClaim = User.FindFirst("org_id")?.Value;
        if (userOrgClaim != null && orgId.ToString() != userOrgClaim)
            return Forbid();

        var org = await _db.Organizations.FindAsync(new object[] { orgId }, ct);
        if (org is null) return NotFound();
        return Ok(new { org.Id, org.Name, org.Slug, org.CreatedAt });
    }

    [HttpPut("{orgId:guid}")]
    [Authorize]
    public async Task<IActionResult> UpdateOrg(Guid orgId, [FromBody] UpdateOrgRequest req, CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        if (!await IsOrgAdmin(userId.Value, orgId, ct)) return Forbid();

        var org = await _db.Organizations.FindAsync(new object[] { orgId }, ct);
        if (org is null) return NotFound();
        if (req.Name is not null) org.Name = req.Name;
        if (req.Slug is not null) { if (!Domain.ValueObjects.SlugValidator.IsValid(req.Slug)) return BadRequest(new { error = "Invalid slug" }); org.Slug = req.Slug; }
        org.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Ok(new { org.Id, org.Name, org.Slug });
    }

    [HttpGet("{orgId:guid}/members")]
    [Authorize]
    public async Task<IActionResult> ListMembers(Guid orgId, CancellationToken ct)
    {
        var userOrgClaim = User.FindFirst("org_id")?.Value;
        if (userOrgClaim != null && orgId.ToString() != userOrgClaim)
            return Forbid();

        var members = await _db.OrganizationMembers.Where(m => m.OrganizationId == orgId).Include(m => m.User).Select(m => new {
            m.UserId, m.User.Email, m.User.FullName, m.User.IsActive, m.Role, m.JoinedAt,
            teams = _db.TeamMembers.Where(tm => tm.UserId == m.UserId).Include(tm => tm.Team).Select(tm => new { tm.Team.Id, tm.Team.Name, tm.Role }).ToList()
        }).ToListAsync(ct);
        return Ok(members);
    }

    [HttpPost("{orgId:guid}/members")]
    [Authorize]
    public async Task<IActionResult> AddMember(Guid orgId, [FromBody] AddMemberRequest req, CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        if (!await IsOrgAdmin(userId.Value, orgId, ct)) return Forbid();

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == req.Email.ToLowerInvariant().Trim(), ct);
        if (user is null)
        {
            if (string.IsNullOrWhiteSpace(req.Password)) return BadRequest(new { error = "Password required for new user" });
            var (newUser, error) = await _auth.RegisterAsync(req.Email, req.Password, req.FullName ?? req.Email, ct);
            if (newUser is null) return BadRequest(new { error });
            user = newUser;
        }

        if (await _db.OrganizationMembers.AnyAsync(m => m.OrganizationId == orgId && m.UserId == user.Id, ct))
            return BadRequest(new { error = "User is already a member" });

        _db.OrganizationMembers.Add(new OrganizationMember { Id = Guid.NewGuid(), OrganizationId = orgId, UserId = user.Id, Role = req.Role ?? "viewer", JoinedAt = DateTime.UtcNow });
        await _db.SaveChangesAsync(ct);
        return Ok(new { user.Id, user.Email, user.FullName, role = req.Role ?? "viewer" });
    }

    [HttpPut("{orgId:guid}/members/{memberId:guid}")]
    [Authorize]
    public async Task<IActionResult> UpdateMemberRole(Guid orgId, Guid memberId, [FromBody] UpdateRoleRequest req, CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        if (!await IsOrgAdmin(userId.Value, orgId, ct)) return Forbid();

        var member = await _db.OrganizationMembers.FirstOrDefaultAsync(m => m.OrganizationId == orgId && m.UserId == memberId, ct);
        if (member is null) return NotFound();

        var previousRole = member.Role;
        member.Role = req.Role;
        await _db.SaveChangesAsync(ct);

        // Audit log
        if (userId is not null)
        {
            _db.AccessAuditLogs.Add(new AccessAuditLog
            {
                Id = Guid.NewGuid(), OrganizationId = orgId, Action = "org_role_changed",
                ActorId = userId.Value, TargetUserId = memberId,
                Details = JsonSerializer.Serialize(new { previousRole, newRole = req.Role }),
                Timestamp = DateTime.UtcNow
            });
            await _db.SaveChangesAsync(ct);
        }

        return Ok(new { member.UserId, member.Role });
    }

    [HttpDelete("{orgId:guid}/members/{memberId:guid}")]
    [Authorize]
    public async Task<IActionResult> DeactivateMember(Guid orgId, Guid memberId, CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        if (!await IsOrgAdmin(userId.Value, orgId, ct)) return Forbid();

        var user = await _db.Users.FindAsync(new object[] { memberId }, ct);
        if (user is null) return NotFound();
        user.IsActive = false; user.UpdatedAt = DateTime.UtcNow;
        await _auth.RevokeUserTokensAsync(memberId, ct);
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPut("{orgId:guid}/members/{memberId:guid}/activate")]
    [Authorize]
    public async Task<IActionResult> ActivateMember(Guid orgId, Guid memberId, CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        if (!await IsOrgAdmin(userId.Value, orgId, ct)) return Forbid();

        var user = await _db.Users.FindAsync(new object[] { memberId }, ct);
        if (user is null) return NotFound();
        user.IsActive = true; user.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>Get a user's effective workspace access across all team memberships</summary>
    [HttpGet("{orgId:guid}/members/{userId:guid}/effective-access")]
    [Authorize]
    public async Task<IActionResult> GetEffectiveAccess(Guid orgId, Guid userId, CancellationToken ct)
    {
        var member = await _db.OrganizationMembers.FirstOrDefaultAsync(m => m.OrganizationId == orgId && m.UserId == userId, ct);
        if (member is null) return NotFound();

        if (member.Role == "admin")
            return Ok(new { isOrgAdmin = true, workspaces = Array.Empty<object>() });

        // Get all teams the user belongs to within this org
        var userTeamIds = await _db.TeamMembers
            .Where(tm => tm.UserId == userId)
            .Join(_db.Teams.Where(t => t.OrganizationId == orgId), tm => tm.TeamId, t => t.Id, (tm, t) => tm.TeamId)
            .ToListAsync(ct);

        if (userTeamIds.Count == 0)
            return Ok(new { isOrgAdmin = false, workspaces = Array.Empty<object>() });

        // Get all workspace access records for those teams
        var allAccess = await _db.Set<TeamWorkspaceAccess>()
            .Where(a => userTeamIds.Contains(a.TeamId))
            .Include(a => a.Workspace)
            .Include(a => a.Team)
            .ToListAsync(ct);

        // Group by workspace and OR-merge
        var workspaces = allAccess
            .GroupBy(a => a.WorkspaceId)
            .Select(g =>
            {
                var accessLevelOrder = new[] { "read", "plan", "write", "admin" };
                var highest = g.Select(a => a.AccessLevel)
                    .OrderByDescending(l => Array.IndexOf(accessLevelOrder, l))
                    .First();

                return new
                {
                    workspaceId = g.Key,
                    workspaceName = g.First().Workspace.Name,
                    accessLevel = highest,
                    canPlan = g.Any(a => a.CanPlan),
                    canApply = g.Any(a => a.CanApply),
                    canDestroy = g.Any(a => a.CanDestroy),
                    canManageVariables = g.Any(a => a.CanManageVariables),
                    canManageSettings = g.Any(a => a.CanManageSettings),
                    canDelete = g.Any(a => a.CanDelete),
                    contributingTeams = g.Select(a => a.Team.Name).Distinct().ToList()
                };
            })
            .ToList();

        return Ok(new { isOrgAdmin = false, workspaces });
    }

    /// <summary>Get paginated audit log for an organization</summary>
    [HttpGet("{orgId:guid}/audit-log")]
    [Authorize]
    public async Task<IActionResult> GetAuditLog(
        Guid orgId,
        [FromQuery] string? action,
        [FromQuery] Guid? userId,
        [FromQuery] Guid? teamId,
        [FromQuery] Guid? workspaceId,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken ct = default)
    {
        var currentUserId = GetUserId();
        if (currentUserId is null) return Unauthorized();
        if (!await IsOrgAdmin(currentUserId.Value, orgId, ct))
            return StatusCode(403, new { error = "Only organization admins can view the audit log" });

        var query = _db.AccessAuditLogs
            .Where(l => l.OrganizationId == orgId)
            .Include(l => l.Actor)
            .Include(l => l.TargetUser)
            .Include(l => l.Team)
            .Include(l => l.Workspace)
            .AsQueryable();

        if (!string.IsNullOrEmpty(action)) query = query.Where(l => l.Action == action);
        if (userId.HasValue) query = query.Where(l => l.ActorId == userId.Value || l.TargetUserId == userId.Value);
        if (teamId.HasValue) query = query.Where(l => l.TeamId == teamId.Value);
        if (workspaceId.HasValue) query = query.Where(l => l.WorkspaceId == workspaceId.Value);
        if (from.HasValue) query = query.Where(l => l.Timestamp >= from.Value);
        if (to.HasValue) query = query.Where(l => l.Timestamp <= to.Value);

        var total = await query.CountAsync(ct);

        var items = await query
            .OrderByDescending(l => l.Timestamp)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(l => new
            {
                l.Id,
                l.Action,
                actorId = l.ActorId,
                actorName = l.Actor.FullName,
                targetUserId = l.TargetUserId,
                targetUserName = l.TargetUser != null ? l.TargetUser.FullName : null,
                teamId = l.TeamId,
                teamName = l.Team != null ? l.Team.Name : null,
                workspaceId = l.WorkspaceId,
                workspaceName = l.Workspace != null ? l.Workspace.Name : null,
                l.Details,
                l.Timestamp
            })
            .ToListAsync(ct);

        return Ok(new { items, total, page, pageSize });
    }

    private async Task<bool> IsOrgAdmin(Guid userId, Guid orgId, CancellationToken ct)
        => await _db.OrganizationMembers.AnyAsync(m => m.UserId == userId && m.OrganizationId == orgId && m.Role == "admin", ct);

    private Guid? GetUserId()
    {
        var claim = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return Guid.TryParse(claim, out var id) ? id : null;
    }
}

public record UpdateOrgRequest(string? Name = null, string? Slug = null);
public record AddMemberRequest(string Email, string? Password = null, string? FullName = null, string? Role = "viewer");
public record UpdateRoleRequest(string Role);
