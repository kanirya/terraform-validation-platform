using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: enterprise-platform-complete, Property 12: Group Membership Synchronization
///
/// For any SSO authentication where the assertion contains group claims, the user's platform team
/// memberships SHALL be updated to exactly match the configured group-to-team mappings: the user is
/// added to teams whose mapped IDP groups appear in the assertion, and removed from teams whose
/// mapped IDP groups no longer appear. All membership changes SHALL be recorded in the audit log.
///
/// Component under test: GroupMappingService.SynchronizeGroupsAsync (the full synchronization flow,
/// backed by the pure GroupMappingService.ComputeMembershipChanges decision logic) exercised against
/// an in-memory PlatformDbContext with a recording audit logger.
///
/// Validates: Requirements 21.2, 21.3, 21.7
/// </summary>
[Trait("Feature", "enterprise-platform-complete")]
[Trait("Property", "12: Group Membership Synchronization")]
public class GroupMembershipSynchronizationPropertyTests
{
    // IDP group names that are eligible to be used in mappings.
    private static readonly string[] Alphabet = { "alpha", "beta", "gamma", "delta", "epsilon" };

    // An unmapped group name that may appear in an assertion but is never used in any mapping,
    // so it must never influence team membership.
    private const string OrphanGroup = "orphan";

    // Fixed-size pool of teams referenced by index inside the generated scenario.
    private const int TeamCount = 5;

    /// <summary>A single group-to-team mapping described by a group name and a team index.</summary>
    public sealed record MappingSpec(string Group, int TeamIndex);

    public sealed record Scenario(
        IReadOnlyList<MappingSpec> Mappings,   // configured group-to-team mappings (may be many-to-one)
        IReadOnlyList<string> PresentGroups,   // IDP groups present in the current assertion
        IReadOnlyList<int> InitialTeamIndices  // teams the user already belongs to before sync
    );

    // ---- Generators ----

    private static readonly Gen<bool> BoolGen = Gen.Elements(true, false);

    private static Gen<MappingSpec> MappingGen() =>
        from grp in Gen.Elements(Alphabet)
        from teamIndex in Gen.Choose(0, TeamCount - 1)
        select new MappingSpec(grp, teamIndex);

    /// <summary>Combines a sequence of "maybe include this value" generators into a generator of the
    /// subset of included values, threading the random choices with a fold.</summary>
    private static Gen<List<T>> SubsetFold<T>(IEnumerable<Gen<(bool Include, T Value)>> gens)
    {
        var acc = Gen.Constant(new List<T>());
        foreach (var g in gens)
        {
            var current = g;
            acc =
                from list in acc
                from item in current
                select item.Include ? new List<T>(list) { item.Value } : list;
        }
        return acc;
    }

    /// <summary>Selects a random subset of <paramref name="items"/>, independently flipping the case
    /// of each chosen item so the case-insensitive matching contract is exercised.</summary>
    private static Gen<List<string>> RandomizedSubsetOf(IEnumerable<string> items)
    {
        var perItem = items.Select(item =>
            from include in BoolGen
            from upper in BoolGen
            select (include, upper ? item.ToUpperInvariant() : item));

        return SubsetFold(perItem);
    }

    private static Gen<List<int>> SubsetOfTeamIndices()
    {
        var perIndex = Enumerable.Range(0, TeamCount).Select(i =>
            from include in BoolGen
            select (include, i));

        return SubsetFold(perIndex);
    }

    private static Gen<Scenario> ScenarioGen() =>
        from mappings in Gen.ListOf(MappingGen())
        from presentGroups in RandomizedSubsetOf(Alphabet.Append(OrphanGroup))
        from initialTeamIndices in SubsetOfTeamIndices()
        select new Scenario(mappings.ToList(), presentGroups, initialTeamIndices);

    public static class ScenarioArb
    {
        public static Arbitrary<Scenario> Scenarios() => Arb.From(ScenarioGen());
    }

    /// <summary>
    /// 21.2 + 21.3 + 21.7: After synchronization the user's membership of mapped teams exactly matches
    /// the teams whose mapped IDP groups appear in the assertion (added where present, removed where
    /// absent), memberships of unmapped teams are preserved, and every add/remove is recorded in the
    /// audit log with a matching operation and resource id.
    /// </summary>
    [Property(MaxTest = 100, Arbitrary = new[] { typeof(ScenarioArb) })]
    public Property MembershipExactlyMatchesMappings_AndAllChangesAudited(Scenario scenario)
    {
        var orgId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        // Materialize a stable set of team ids for this scenario invocation.
        var teamIds = Enumerable.Range(0, TeamCount).Select(_ => Guid.NewGuid()).ToArray();

        var mappings = scenario.Mappings
            .Select(m => new GroupMapping
            {
                Id = Guid.NewGuid(),
                OrganizationId = orgId,
                IdpGroupName = m.Group,
                TeamId = teamIds[m.TeamIndex],
                CreatedAt = DateTime.UtcNow
            })
            .ToList();

        // --- Expected outcome (computed independently of the service) ---
        var presentSet = scenario.PresentGroups.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var mappedIdx = scenario.Mappings.Select(m => m.TeamIndex).ToHashSet();
        var desiredMappedIdx = scenario.Mappings
            .Where(m => presentSet.Contains(m.Group))
            .Select(m => m.TeamIndex)
            .ToHashSet();
        var initialIdx = scenario.InitialTeamIndices.ToHashSet();
        var initialMappedIdx = initialIdx.Where(mappedIdx.Contains).ToHashSet();

        // Final membership: mapped teams become exactly the desired set; unmapped memberships persist.
        var expectedFinalTeams = initialIdx.Where(i => !mappedIdx.Contains(i))
            .Concat(desiredMappedIdx)
            .Select(i => teamIds[i])
            .ToHashSet();

        var expectedAddedTeams = desiredMappedIdx.Except(initialMappedIdx).Select(i => teamIds[i]).ToHashSet();
        var expectedRemovedTeams = initialMappedIdx.Except(desiredMappedIdx).Select(i => teamIds[i]).ToHashSet();

        // --- Run the real synchronization flow against an isolated in-memory database ---
        var options = new DbContextOptionsBuilder<PlatformDbContext>()
            .UseInMemoryDatabase($"grpsync-{Guid.NewGuid()}")
            .Options;

        using var db = new PlatformDbContext(options);

        foreach (var idx in initialIdx)
        {
            db.TeamMembers.Add(new TeamMember
            {
                Id = Guid.NewGuid(),
                TeamId = teamIds[idx],
                UserId = userId,
                Role = "member",
                JoinedAt = DateTime.UtcNow
            });
        }
        db.SaveChanges();

        var audit = new RecordingAuditLogger();
        var service = new GroupMappingService(
            new FakeGroupMappingRepository(mappings),
            db,
            audit,
            NullLogger<GroupMappingService>.Instance);

        service.SynchronizeGroupsAsync(userId, orgId, scenario.PresentGroups.ToList())
            .GetAwaiter().GetResult();

        // --- Observe the resulting state ---
        var finalTeams = db.TeamMembers
            .Where(tm => tm.UserId == userId)
            .Select(tm => tm.TeamId)
            .ToHashSet();

        var auditedAdds = audit.Entries
            .Where(e => e.Operation == "SsoGroupSync.TeamMemberAdded")
            .Select(e => e.ResourceId)
            .ToHashSet();
        var auditedRemoves = audit.Entries
            .Where(e => e.Operation == "SsoGroupSync.TeamMemberRemoved")
            .Select(e => e.ResourceId)
            .ToHashSet();

        var expectedAuditedAdds = expectedAddedTeams.Select(t => t.ToString()).ToHashSet();
        var expectedAuditedRemoves = expectedRemovedTeams.Select(t => t.ToString()).ToHashSet();

        var membershipCorrect = finalTeams.SetEquals(expectedFinalTeams);
        var addsAudited = auditedAdds.SetEquals(expectedAuditedAdds);
        var removesAudited = auditedRemoves.SetEquals(expectedAuditedRemoves);

        // Every audit entry (and only those) corresponds to an actual membership change.
        var auditCountExact = audit.Entries.Count == expectedAddedTeams.Count + expectedRemovedTeams.Count;

        return (membershipCorrect && addsAudited && removesAudited && auditCountExact).Label(
            $"membershipCorrect={membershipCorrect} addsAudited={addsAudited} " +
            $"removesAudited={removesAudited} auditCountExact={auditCountExact} | " +
            $"expectedFinal=[{string.Join(",", expectedFinalTeams)}] actualFinal=[{string.Join(",", finalTeams)}] " +
            $"expectedAdds={expectedAddedTeams.Count} expectedRemoves={expectedRemovedTeams.Count} " +
            $"auditEntries={audit.Entries.Count}");
    }

    // ---- Fakes ----

    private sealed class FakeGroupMappingRepository : IGroupMappingRepository
    {
        private readonly List<GroupMapping> _mappings;

        public FakeGroupMappingRepository(List<GroupMapping> mappings) => _mappings = mappings;

        public Task<List<GroupMapping>> GetByOrgAsync(Guid orgId, CancellationToken ct = default)
            => Task.FromResult(_mappings.Where(m => m.OrganizationId == orgId).ToList());

        public Task<List<GroupMapping>> GetByGroupNameAsync(Guid orgId, string idpGroupName, CancellationToken ct = default)
            => Task.FromResult(_mappings
                .Where(m => m.OrganizationId == orgId
                    && string.Equals(m.IdpGroupName, idpGroupName, StringComparison.OrdinalIgnoreCase))
                .ToList());

        public Task<GroupMapping> AddAsync(GroupMapping mapping, CancellationToken ct = default)
        {
            _mappings.Add(mapping);
            return Task.FromResult(mapping);
        }

        public Task DeleteAsync(Guid id, CancellationToken ct = default)
        {
            _mappings.RemoveAll(m => m.Id == id);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingAuditLogger : IAuditLogger
    {
        public List<AuditEntry> Entries { get; } = new();

        public Task LogAsync(AuditEntry entry, CancellationToken ct = default)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }

        public Task<List<AuditEntry>> QueryAsync(AuditFilters filters, CancellationToken ct = default)
            => Task.FromResult(Entries.ToList());
    }
}
