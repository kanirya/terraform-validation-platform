using TerraformValidation.Application.Security;

namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Enforces plan quotas for an organization's Studio resources (Requirements 22.6, 25.1, 25.2).
/// Checks combine the org's configured <see cref="Domain.Entities.PlanQuota"/> with the current
/// resource count via <see cref="QuotaPolicy"/>; rejections name the limit that was reached.
/// </summary>
public interface IQuotaService
{
    /// <summary>
    /// Checks whether adding <paramref name="increment"/> of a resource would stay within the plan
    /// quota, returning a structured result (no exception thrown). For per-design resources
    /// (<see cref="QuotaResourceKind.CollaboratorsPerDesign"/>, <see cref="QuotaResourceKind.NodesPerDesign"/>),
    /// <paramref name="designId"/> is required. (AC 25.1, 25.2, 22.6)
    /// </summary>
    Task<QuotaCheckResult> CheckAsync(
        Guid organizationId,
        QuotaResourceKind resource,
        Guid? designId = null,
        int increment = 1,
        CancellationToken ct = default);

    /// <summary>
    /// Checks the quota and throws <see cref="Domain.Exceptions.QuotaExceededException"/> when the
    /// action would exceed the limit, naming the limit reached. (AC 25.2, 22.6)
    /// </summary>
    Task EnsureWithinQuotaAsync(
        Guid organizationId,
        QuotaResourceKind resource,
        Guid? designId = null,
        int increment = 1,
        CancellationToken ct = default);
}
