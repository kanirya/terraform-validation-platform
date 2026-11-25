using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Security;

/// <summary>
/// The countable resources governed by a <see cref="PlanQuota"/> (Requirement 25.1, 22.6).
/// </summary>
public enum QuotaResourceKind
{
    /// <summary>Designs owned by an organization. (AC 25.1)</summary>
    Designs,

    /// <summary>Active collaborators on a single design. (AC 25.1)</summary>
    CollaboratorsPerDesign,

    /// <summary>Plugins installed by an organization. (AC 25.1)</summary>
    Plugins,

    /// <summary>Published library versions in an organization. (AC 25.1)</summary>
    LibraryVersions,

    /// <summary>Nodes within a single design. (AC 22.6)</summary>
    NodesPerDesign,
}

/// <summary>
/// The outcome of a quota check.
/// </summary>
/// <param name="Allowed">True iff the action does not push the count above the limit.</param>
/// <param name="Resource">The resource whose limit was evaluated.</param>
/// <param name="CurrentCount">The count before the requested action.</param>
/// <param name="Limit">The plan limit for the resource.</param>
/// <param name="RequestedIncrement">How many of the resource the action would add.</param>
public sealed record QuotaCheckResult(
    bool Allowed,
    QuotaResourceKind Resource,
    int CurrentCount,
    int Limit,
    int RequestedIncrement)
{
    /// <summary>
    /// A human-readable name for the exceeded limit when rejected, otherwise <c>null</c>. Rejections
    /// must name which limit was reached (AC 25.2).
    /// </summary>
    public string? ExceededLimitName => Allowed ? null : QuotaPolicy.DescribeResource(Resource);

    /// <summary>
    /// A user-facing message describing the reached limit and how to raise it, or <c>null</c> when
    /// allowed (AC 25.2, 22.6).
    /// </summary>
    public string? Message => Allowed
        ? null
        : $"The plan limit for {ExceededLimitName} ({Limit}) has been reached. " +
          $"Upgrade your plan or contact your organization administrator to increase this limit.";
}

/// <summary>
/// Pure plan-quota enforcement (Requirements 22.6, 25.1, 25.2).
///
/// <para>
/// A requested action is rejected if and only if performing it would push the resource count above
/// its limit, i.e. <c>currentCount + increment &gt; limit</c>. Rejections name exactly which limit
/// was reached. The comparison uses 64-bit arithmetic so a large count plus increment cannot
/// overflow. <see cref="Evaluate"/> is deterministic and I/O-free and is validated by property tests
/// (Design Property 46).
/// </para>
/// </summary>
public static class QuotaPolicy
{
    /// <summary>
    /// Evaluates whether adding <paramref name="increment"/> to <paramref name="currentCount"/> stays
    /// within <paramref name="limit"/>.
    /// </summary>
    /// <param name="resource">The resource being checked.</param>
    /// <param name="currentCount">The current count (must be non-negative).</param>
    /// <param name="limit">The plan limit (must be non-negative).</param>
    /// <param name="increment">How many to add; defaults to 1.</param>
    public static QuotaCheckResult Evaluate(QuotaResourceKind resource, int currentCount, int limit, int increment = 1)
    {
        if (currentCount < 0)
            throw new ArgumentOutOfRangeException(nameof(currentCount), currentCount, "Current count cannot be negative.");
        if (limit < 0)
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "Limit cannot be negative.");
        if (increment < 0)
            throw new ArgumentOutOfRangeException(nameof(increment), increment, "Increment cannot be negative.");

        // 64-bit arithmetic avoids overflow for pathological counts near int.MaxValue.
        var projected = (long)currentCount + increment;
        var allowed = projected <= limit;

        return new QuotaCheckResult(allowed, resource, currentCount, limit, increment);
    }

    /// <summary>
    /// The configured limit for a resource from a plan quota.
    /// </summary>
    public static int LimitFor(PlanQuota quota, QuotaResourceKind resource)
    {
        ArgumentNullException.ThrowIfNull(quota);

        return resource switch
        {
            QuotaResourceKind.Designs => quota.MaxDesigns,
            QuotaResourceKind.CollaboratorsPerDesign => quota.MaxCollaboratorsPerDesign,
            QuotaResourceKind.Plugins => quota.MaxPlugins,
            QuotaResourceKind.LibraryVersions => quota.MaxLibraryVersions,
            QuotaResourceKind.NodesPerDesign => quota.MaxNodesPerDesign,
            _ => throw new ArgumentOutOfRangeException(nameof(resource), resource, "Unknown quota resource."),
        };
    }

    /// <summary>A human-readable name for a quota resource, used in rejection messages (AC 25.2).</summary>
    public static string DescribeResource(QuotaResourceKind resource) => resource switch
    {
        QuotaResourceKind.Designs => "designs per organization",
        QuotaResourceKind.CollaboratorsPerDesign => "collaborators per design",
        QuotaResourceKind.Plugins => "installed plugins",
        QuotaResourceKind.LibraryVersions => "published library versions",
        QuotaResourceKind.NodesPerDesign => "nodes per design",
        _ => throw new ArgumentOutOfRangeException(nameof(resource), resource, "Unknown quota resource."),
    };
}
