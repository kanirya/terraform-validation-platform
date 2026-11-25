using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for the IDP group-to-team synchronization decision logic in
/// <see cref="GroupMappingService.ComputeMembershipChanges"/>
/// (Requirements 21.2, 21.3, 21.4, 21.5, 21.6).
/// </summary>
public class GroupMappingServiceTests
{
    private static GroupMapping Map(Guid orgId, string group, Guid teamId) =>
        new() { Id = Guid.NewGuid(), OrganizationId = orgId, IdpGroupName = group, TeamId = teamId, CreatedAt = DateTime.UtcNow };

    // ---- 21.2: Add user to teams whose mapped IDP groups appear in the assertion ----

    [Fact]
    public void Compute_AddsTeam_WhenMappedGroupPresentAndNotAlreadyMember()
    {
        var org = Guid.NewGuid();
        var team = Guid.NewGuid();
        var mappings = new[] { Map(org, "engineering", team) };

        var changes = GroupMappingService.ComputeMembershipChanges(
            mappings, new[] { "engineering" }, currentMappedTeamIds: Array.Empty<Guid>());

        Assert.Contains(team, changes.TeamsToAdd);
        Assert.Empty(changes.TeamsToRemove);
    }

    [Fact]
    public void Compute_MatchesGroupNamesCaseInsensitively()
    {
        var org = Guid.NewGuid();
        var team = Guid.NewGuid();
        var mappings = new[] { Map(org, "Engineering", team) };

        var changes = GroupMappingService.ComputeMembershipChanges(
            mappings, new[] { "ENGINEERING" }, Array.Empty<Guid>());

        Assert.Contains(team, changes.TeamsToAdd);
    }

    [Fact]
    public void Compute_DoesNotReAddTeam_WhenAlreadyMember()
    {
        var org = Guid.NewGuid();
        var team = Guid.NewGuid();
        var mappings = new[] { Map(org, "engineering", team) };

        var changes = GroupMappingService.ComputeMembershipChanges(
            mappings, new[] { "engineering" }, currentMappedTeamIds: new[] { team });

        Assert.Empty(changes.TeamsToAdd);
        Assert.Empty(changes.TeamsToRemove);
    }

    // ---- 21.3: Remove user from teams whose mapped IDP group no longer appears ----

    [Fact]
    public void Compute_RemovesTeam_WhenMappedGroupNoLongerPresent()
    {
        var org = Guid.NewGuid();
        var team = Guid.NewGuid();
        var mappings = new[] { Map(org, "engineering", team) };

        // User is currently in the mapped team, but the assertion no longer has "engineering".
        var changes = GroupMappingService.ComputeMembershipChanges(
            mappings, new[] { "sales" }, currentMappedTeamIds: new[] { team });

        Assert.Contains(team, changes.TeamsToRemove);
        Assert.Empty(changes.TeamsToAdd);
    }

    [Fact]
    public void Compute_OnlyConsidersMappedTeams_SoUnmappedMembershipsAreUntouched()
    {
        var org = Guid.NewGuid();
        var mappedTeam = Guid.NewGuid();
        var mappings = new[] { Map(org, "engineering", mappedTeam) };

        // currentMappedTeamIds already excludes unmapped teams (the service filters them out),
        // so an empty current set with a present group yields only an add and never a spurious remove.
        var changes = GroupMappingService.ComputeMembershipChanges(
            mappings, new[] { "engineering" }, currentMappedTeamIds: Array.Empty<Guid>());

        Assert.Equal(new[] { mappedTeam }, changes.TeamsToAdd);
        Assert.Empty(changes.TeamsToRemove);
    }

    // ---- 21.4: one-to-one mapping ----

    [Fact]
    public void Compute_OneToMany_AddsUserToEachMappedTeam()
    {
        var org = Guid.NewGuid();
        var teamA = Guid.NewGuid();
        var teamB = Guid.NewGuid();
        var mappings = new[] { Map(org, "engineering", teamA), Map(org, "sales", teamB) };

        var changes = GroupMappingService.ComputeMembershipChanges(
            mappings, new[] { "engineering", "sales" }, Array.Empty<Guid>());

        Assert.Contains(teamA, changes.TeamsToAdd);
        Assert.Contains(teamB, changes.TeamsToAdd);
        Assert.Equal(2, changes.TeamsToAdd.Count);
    }

    // ---- 21.5: many-to-one mapping ----

    [Fact]
    public void Compute_ManyToOne_AddsSharedTeamExactlyOnce()
    {
        var org = Guid.NewGuid();
        var team = Guid.NewGuid();
        // Two IDP groups map to the SAME team (many-to-one).
        var mappings = new[] { Map(org, "eng-backend", team), Map(org, "eng-frontend", team) };

        var changes = GroupMappingService.ComputeMembershipChanges(
            mappings, new[] { "eng-backend", "eng-frontend" }, Array.Empty<Guid>());

        Assert.Single(changes.TeamsToAdd);
        Assert.Contains(team, changes.TeamsToAdd);
    }

    [Fact]
    public void Compute_ManyToOne_KeepsTeam_WhenAnyMappedGroupPresent()
    {
        var org = Guid.NewGuid();
        var team = Guid.NewGuid();
        var mappings = new[] { Map(org, "eng-backend", team), Map(org, "eng-frontend", team) };

        // Only one of the two groups is present, and the user is already a member: no change.
        var changes = GroupMappingService.ComputeMembershipChanges(
            mappings, new[] { "eng-frontend" }, currentMappedTeamIds: new[] { team });

        Assert.Empty(changes.TeamsToAdd);
        Assert.Empty(changes.TeamsToRemove);
    }

    // ---- 21.6: re-evaluation is idempotent when nothing changes ----

    [Fact]
    public void Compute_IsNoOp_WhenDesiredMatchesCurrent()
    {
        var org = Guid.NewGuid();
        var team = Guid.NewGuid();
        var mappings = new[] { Map(org, "engineering", team) };

        var changes = GroupMappingService.ComputeMembershipChanges(
            mappings, new[] { "engineering" }, currentMappedTeamIds: new[] { team });

        Assert.Empty(changes.TeamsToAdd);
        Assert.Empty(changes.TeamsToRemove);
    }

    [Fact]
    public void Compute_HandlesSimultaneousAddAndRemove()
    {
        var org = Guid.NewGuid();
        var addTeam = Guid.NewGuid();
        var removeTeam = Guid.NewGuid();
        var mappings = new[] { Map(org, "engineering", addTeam), Map(org, "sales", removeTeam) };

        // Assertion now contains only "engineering"; user currently belongs to the "sales" team.
        var changes = GroupMappingService.ComputeMembershipChanges(
            mappings, new[] { "engineering" }, currentMappedTeamIds: new[] { removeTeam });

        Assert.Equal(new[] { addTeam }, changes.TeamsToAdd);
        Assert.Equal(new[] { removeTeam }, changes.TeamsToRemove);
    }

    [Fact]
    public void Compute_NoMappings_ProducesNoChanges()
    {
        var changes = GroupMappingService.ComputeMembershipChanges(
            Array.Empty<GroupMapping>(), new[] { "engineering" }, Array.Empty<Guid>());

        Assert.Empty(changes.TeamsToAdd);
        Assert.Empty(changes.TeamsToRemove);
    }
}
