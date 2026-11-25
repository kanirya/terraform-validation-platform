using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Synchronizes a user's platform team memberships with the identity provider (IDP) groups
/// present in their SSO assertion. On every login the service re-evaluates the user's team
/// membership against the organization's configured group-to-team mappings (Req 21.6):
/// the user is added to teams whose mapped IDP group appears in the assertion (Req 21.2) and
/// removed from teams whose mapped IDP group is no longer present (Req 21.3). Mappings support
/// both one-to-one (Req 21.4) and many-to-one (Req 21.5) group-to-team relationships. Every
/// resulting membership change is recorded to the audit log for audit purposes (Req 21.7).
/// </summary>
public class GroupMappingService : IGroupMappingService
{
    private readonly IGroupMappingRepository _repo;
    private readonly PlatformDbContext _db;
    private readonly IAuditLogger _audit;
    private readonly ILogger<GroupMappingService> _logger;

    public GroupMappingService(IGroupMappingRepository repo, PlatformDbContext db, IAuditLogger audit, ILogger<GroupMappingService> logger)
    {
        _repo = repo; _db = db; _audit = audit; _logger = logger;
    }

    public async Task SynchronizeGroupsAsync(Guid userId, Guid orgId, List<string> idpGroups, CancellationToken ct = default)
    {
        var mappings = await _repo.GetByOrgAsync(orgId, ct);

        // All teams governed by SSO group mappings for this org. We only add/remove memberships
        // for these teams so that manually managed team memberships are preserved.
        var allMappedTeamIds = mappings.Select(m => m.TeamId).ToHashSet();

        // Current membership for mapped teams only.
        var currentMappedMemberships = await _db.TeamMembers
            .Where(tm => tm.UserId == userId && allMappedTeamIds.Contains(tm.TeamId))
            .ToListAsync(ct);
        var currentTeamIds = currentMappedMemberships.Select(m => m.TeamId).ToHashSet();

        // Re-evaluate the desired membership from the assertion's groups (Req 21.6) and diff it
        // against the current membership to determine the exact changes to apply.
        var changes = ComputeMembershipChanges(mappings, idpGroups, currentTeamIds);

        // Add to teams the user should be in (Req 21.2)
        foreach (var teamId in changes.TeamsToAdd)
        {
            _db.TeamMembers.Add(new TeamMember { Id = Guid.NewGuid(), TeamId = teamId, UserId = userId, Role = "member", JoinedAt = DateTime.UtcNow });
            _logger.LogInformation("SSO group sync: Added user {UserId} to team {TeamId}", userId, teamId);
        }

        // Remove from teams the user should no longer be in (Req 21.3)
        foreach (var membership in currentMappedMemberships.Where(m => changes.TeamsToRemove.Contains(m.TeamId)))
        {
            _db.TeamMembers.Remove(membership);
            _logger.LogInformation("SSO group sync: Removed user {UserId} from team {TeamId}", userId, membership.TeamId);
        }

        if (changes.TeamsToAdd.Count == 0 && changes.TeamsToRemove.Count == 0)
            return;

        await _db.SaveChangesAsync(ct);

        // Req 21.7: record every membership change resulting from SSO group synchronization to
        // the audit log so administrators can review directory-driven access changes.
        await WriteAuditEntriesAsync(userId, orgId, idpGroups, changes.TeamsToAdd, changes.TeamsToRemove, ct);
    }

    /// <summary>
    /// Pure decision logic that diffs a user's desired team membership (derived from the IDP
    /// groups in the assertion) against their current membership of mapped teams. IDP group name
    /// matching is case-insensitive. Using set semantics naturally collapses many-to-one mappings
    /// (Req 21.5), where multiple IDP groups map to the same team, and supports one-to-one
    /// mappings (Req 21.4). Teams that are not present in <paramref name="mappings"/> are never
    /// considered, so manually managed memberships are preserved.
    /// </summary>
    /// <param name="mappings">All group-to-team mappings configured for the organization.</param>
    /// <param name="idpGroups">The IDP group names present in the current SSO assertion.</param>
    /// <param name="currentMappedTeamIds">The user's current memberships among mapped teams.</param>
    /// <returns>The set of teams to add the user to and the set of teams to remove them from.</returns>
    public static MembershipChanges ComputeMembershipChanges(
        IEnumerable<GroupMapping> mappings,
        IEnumerable<string> idpGroups,
        IEnumerable<Guid> currentMappedTeamIds)
    {
        var groupSet = idpGroups.ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Teams the user SHOULD belong to based on the assertion's groups (Req 21.2).
        var desiredTeamIds = mappings
            .Where(m => groupSet.Contains(m.IdpGroupName))
            .Select(m => m.TeamId)
            .ToHashSet();

        var currentTeamIds = currentMappedTeamIds.ToHashSet();

        var toAdd = desiredTeamIds.Where(t => !currentTeamIds.Contains(t)).ToHashSet();
        var toRemove = currentTeamIds.Where(t => !desiredTeamIds.Contains(t)).ToHashSet();

        return new MembershipChanges(toAdd, toRemove);
    }

    private async Task WriteAuditEntriesAsync(Guid userId, Guid orgId, List<string> idpGroups, IEnumerable<Guid> addedTeamIds, IEnumerable<Guid> removedTeamIds, CancellationToken ct)
    {
        foreach (var teamId in addedTeamIds)
        {
            await _audit.LogAsync(new AuditEntry
            {
                Id = Guid.NewGuid(),
                OrganizationId = orgId,
                UserId = userId.ToString(),
                Operation = "SsoGroupSync.TeamMemberAdded",
                Outcome = "success",
                ResourceType = "Team",
                ResourceId = teamId.ToString(),
                Details = new Dictionary<string, object>
                {
                    ["message"] = $"User {userId} added to team {teamId} via SSO group mapping",
                    ["idpGroups"] = idpGroups,
                },
                Timestamp = DateTime.UtcNow
            }, ct);
        }

        foreach (var teamId in removedTeamIds)
        {
            await _audit.LogAsync(new AuditEntry
            {
                Id = Guid.NewGuid(),
                OrganizationId = orgId,
                UserId = userId.ToString(),
                Operation = "SsoGroupSync.TeamMemberRemoved",
                Outcome = "success",
                ResourceType = "Team",
                ResourceId = teamId.ToString(),
                Details = new Dictionary<string, object>
                {
                    ["message"] = $"User {userId} removed from team {teamId} via SSO group mapping",
                    ["idpGroups"] = idpGroups,
                },
                Timestamp = DateTime.UtcNow
            }, ct);
        }
    }

    public Task<List<GroupMapping>> GetMappingsAsync(Guid orgId, CancellationToken ct = default)
        => _repo.GetByOrgAsync(orgId, ct);

    public Task<GroupMapping> CreateMappingAsync(Guid orgId, string idpGroupName, Guid teamId, CancellationToken ct = default)
        => _repo.AddAsync(new GroupMapping { Id = Guid.NewGuid(), OrganizationId = orgId, IdpGroupName = idpGroupName, TeamId = teamId, CreatedAt = DateTime.UtcNow }, ct);

    public Task DeleteMappingAsync(Guid id, CancellationToken ct = default)
        => _repo.DeleteAsync(id, ct);
}

/// <summary>
/// The set of team membership changes to apply as a result of SSO group synchronization.
/// </summary>
public sealed record MembershipChanges(HashSet<Guid> TeamsToAdd, HashSet<Guid> TeamsToRemove);
