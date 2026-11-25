using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Auth;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Route("api/v1/invitations")]
public class InvitationController : ControllerBase
{
    private readonly PlatformDbContext _db;
    private readonly AuthService _auth;
    public InvitationController(PlatformDbContext db, AuthService auth) { _db = db; _auth = auth; }

    [HttpGet]
    [Authorize]
    public async Task<IActionResult> List([FromQuery] Guid orgId, CancellationToken ct)
    {
        var userOrgClaim = User.FindFirst("org_id")?.Value;
        if (userOrgClaim != null && orgId.ToString() != userOrgClaim)
            return Forbid();

        var invites = await _db.UserInvitations.Where(i => i.OrganizationId == orgId).OrderByDescending(i => i.CreatedAt)
            .Select(i => new { i.Id, i.Email, i.Role, i.Status, i.CreatedAt, i.ExpiresAt, i.AcceptedAt }).ToListAsync(ct);
        return Ok(invites);
    }

    [HttpPost]
    [Authorize]
    public async Task<IActionResult> Invite([FromBody] InviteRequest req, CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();

        var userOrgClaim = User.FindFirst("org_id")?.Value;
        if (userOrgClaim != null && req.OrganizationId.ToString() != userOrgClaim)
            return Forbid();

        // Check if already invited
        if (await _db.UserInvitations.AnyAsync(i => i.OrganizationId == req.OrganizationId && i.Email == req.Email.ToLowerInvariant() && i.Status == "pending", ct))
            return BadRequest(new { error = "User already has a pending invitation" });

        var inviteCode = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace("+", "").Replace("/", "").Replace("=", "")[..32];

        var invite = new UserInvitation
        {
            Id = Guid.NewGuid(),
            OrganizationId = req.OrganizationId,
            Email = req.Email.ToLowerInvariant().Trim(),
            Role = req.Role ?? "viewer",
            TeamId = req.TeamId,
            InviteCode = inviteCode,
            InvitedByUserId = userId.Value,
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddDays(7),
        };

        _db.UserInvitations.Add(invite);
        await _db.SaveChangesAsync(ct);

        return Ok(new { invite.Id, invite.Email, invite.Role, invite.InviteCode, invite.ExpiresAt, inviteUrl = $"/invite/{inviteCode}" });
    }

    [HttpPost("accept")]
    [AllowAnonymous]
    public async Task<IActionResult> Accept([FromBody] AcceptInviteRequest req, CancellationToken ct)
    {
        var invite = await _db.UserInvitations.Include(i => i.Organization).FirstOrDefaultAsync(i => i.InviteCode == req.InviteCode, ct);
        if (invite is null) return NotFound(new { error = "Invalid invite code" });
        if (invite.Status != "pending") return BadRequest(new { error = $"Invitation is {invite.Status}" });
        if (invite.ExpiresAt < DateTime.UtcNow) { invite.Status = "expired"; await _db.SaveChangesAsync(ct); return BadRequest(new { error = "Invitation has expired" }); }

        // Register or find user
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == invite.Email, ct);
        if (user is null)
        {
            if (string.IsNullOrWhiteSpace(req.Password) || string.IsNullOrWhiteSpace(req.FullName))
                return BadRequest(new { error = "Password and full name required for new users" });
            var (newUser, error) = await _auth.RegisterAsync(invite.Email, req.Password, req.FullName, ct);
            if (newUser is null) return BadRequest(new { error });
            user = newUser;
        }

        // Add to org
        if (!await _db.OrganizationMembers.AnyAsync(m => m.OrganizationId == invite.OrganizationId && m.UserId == user.Id, ct))
        {
            _db.OrganizationMembers.Add(new OrganizationMember { Id = Guid.NewGuid(), OrganizationId = invite.OrganizationId, UserId = user.Id, Role = invite.Role, JoinedAt = DateTime.UtcNow });
        }

        // Add to team if specified
        if (invite.TeamId.HasValue && !await _db.TeamMembers.AnyAsync(m => m.TeamId == invite.TeamId.Value && m.UserId == user.Id, ct))
        {
            _db.TeamMembers.Add(new TeamMember { Id = Guid.NewGuid(), TeamId = invite.TeamId.Value, UserId = user.Id, Role = "member", JoinedAt = DateTime.UtcNow });
        }

        invite.Status = "accepted"; invite.AcceptedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        var token = _auth.GenerateToken(user, invite.OrganizationId.ToString(), invite.Role);
        return Ok(new { token, user = new { user.Id, user.Email, user.FullName }, organization = new { invite.Organization.Id, invite.Organization.Name } });
    }

    [HttpDelete("{inviteId:guid}")]
    [Authorize]
    public async Task<IActionResult> Revoke(Guid inviteId, CancellationToken ct)
    {
        var invite = await _db.UserInvitations.FindAsync(new object[] { inviteId }, ct);
        if (invite is null) return NotFound();
        invite.Status = "revoked";
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    private Guid? GetUserId()
    {
        var claim = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return Guid.TryParse(claim, out var id) ? id : null;
    }
}

public record InviteRequest(Guid OrganizationId, string Email, string? Role = "viewer", Guid? TeamId = null);
public record AcceptInviteRequest(string InviteCode, string? Password = null, string? FullName = null);
