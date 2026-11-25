using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Application.Security;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Exceptions;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Enforces plan quotas for an organization's Studio resources (Requirements 22.6, 25.1, 25.2).
///
/// <para>
/// A check reads the organization's configured <see cref="PlanQuota"/> (falling back to conservative
/// free-tier defaults when none is provisioned) and the current count of the relevant resource, then
/// defers the decision to the pure <see cref="QuotaPolicy"/>. Enforcement rejections name exactly the
/// limit that was reached (AC 25.2).
/// </para>
/// </summary>
public sealed class QuotaService : IQuotaService
{
    /// <summary>
    /// Conservative default limits applied when an organization has no explicit plan quota row.
    /// </summary>
    public static readonly PlanQuota FreeTierDefaults = new()
    {
        MaxDesigns = 25,
        MaxCollaboratorsPerDesign = 5,
        MaxPlugins = 5,
        MaxLibraryVersions = 50,
        MaxNodesPerDesign = 500,
    };

    private readonly IPlanQuotaRepository _repository;
    private readonly ILogger<QuotaService> _logger;

    public QuotaService(IPlanQuotaRepository repository, ILogger<QuotaService> logger)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<QuotaCheckResult> CheckAsync(
        Guid organizationId,
        QuotaResourceKind resource,
        Guid? designId = null,
        int increment = 1,
        CancellationToken ct = default)
    {
        if (RequiresDesign(resource) && designId is null)
            throw new ArgumentException($"A design id is required to check the {resource} quota.", nameof(designId));

        var quota = await _repository.GetForOrganizationAsync(organizationId, ct) ?? FreeTierDefaults;
        var limit = QuotaPolicy.LimitFor(quota, resource);
        var current = await CountCurrentAsync(organizationId, resource, designId, ct);

        var result = QuotaPolicy.Evaluate(resource, current, limit, increment);

        if (!result.Allowed)
        {
            _logger.LogInformation(
                "Quota check rejected for org {OrganizationId}: {Resource} at {Current}/{Limit} (+{Increment})",
                organizationId, resource, current, limit, increment);
        }

        return result;
    }

    public async Task EnsureWithinQuotaAsync(
        Guid organizationId,
        QuotaResourceKind resource,
        Guid? designId = null,
        int increment = 1,
        CancellationToken ct = default)
    {
        var result = await CheckAsync(organizationId, resource, designId, increment, ct);
        if (result.Allowed)
            return;

        throw new QuotaExceededException(
            result.ExceededLimitName!,
            result.Limit,
            result.CurrentCount,
            result.Message!);
    }

    private static bool RequiresDesign(QuotaResourceKind resource)
        => resource is QuotaResourceKind.CollaboratorsPerDesign or QuotaResourceKind.NodesPerDesign;

    private async Task<int> CountCurrentAsync(
        Guid organizationId,
        QuotaResourceKind resource,
        Guid? designId,
        CancellationToken ct)
        => resource switch
        {
            QuotaResourceKind.Designs => await _repository.CountDesignsAsync(organizationId, ct),
            QuotaResourceKind.Plugins => await _repository.CountPluginsAsync(organizationId, ct),
            QuotaResourceKind.LibraryVersions => await _repository.CountLibraryVersionsAsync(organizationId, ct),
            QuotaResourceKind.CollaboratorsPerDesign => await _repository.CountCollaboratorsAsync(designId!.Value, ct),
            QuotaResourceKind.NodesPerDesign => await _repository.CountNodesAsync(designId!.Value, ct),
            _ => throw new ArgumentOutOfRangeException(nameof(resource), resource, "Unknown quota resource."),
        };
}
