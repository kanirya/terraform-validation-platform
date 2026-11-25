using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Domain.Interfaces;

/// <summary>
/// Persistence gateway for plan quotas and the current counts they are checked against
/// (Requirements 22.6, 25.1, 25.2). All reads are org-scoped by the ambient RLS session.
/// </summary>
public interface IPlanQuotaRepository
{
    /// <summary>Fetches the plan quota for an organization, or <c>null</c> when none is configured.</summary>
    Task<PlanQuota?> GetForOrganizationAsync(Guid organizationId, CancellationToken ct = default);

    /// <summary>Creates or replaces an organization's plan quota.</summary>
    Task UpsertAsync(PlanQuota quota, CancellationToken ct = default);

    /// <summary>Counts the designs owned by an organization.</summary>
    Task<int> CountDesignsAsync(Guid organizationId, CancellationToken ct = default);

    /// <summary>Counts the collaborators granted a role on a design.</summary>
    Task<int> CountCollaboratorsAsync(Guid designId, CancellationToken ct = default);

    /// <summary>Counts the plugins installed by an organization.</summary>
    Task<int> CountPluginsAsync(Guid organizationId, CancellationToken ct = default);

    /// <summary>Counts the published library versions in an organization.</summary>
    Task<int> CountLibraryVersionsAsync(Guid organizationId, CancellationToken ct = default);

    /// <summary>Counts the nodes in a design.</summary>
    Task<int> CountNodesAsync(Guid designId, CancellationToken ct = default);
}
