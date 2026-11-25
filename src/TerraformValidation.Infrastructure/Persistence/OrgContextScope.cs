namespace TerraformValidation.Infrastructure.Persistence;

/// <summary>
/// Entry point for background services (and any non-request code path) that need to set the
/// organization context explicitly before touching organization-scoped tables (Requirement 10.3).
/// <para>
/// Why this exists: organization-scoped tables are protected by PostgreSQL Row-Level Security.
/// The <c>OrgContextConnectionInterceptor</c> reads <see cref="OrgContextAccessor.CurrentOrg"/> when a
/// database connection is opened and applies it as <c>app.current_org</c> on the session; RLS
/// policies compare each row's organization id against that setting. On the API path the org is
/// established from the authenticated JWT claim by <c>OrgContextMiddleware</c>. Workers have no
/// request and therefore no claim, so without an explicit scope <c>app.current_org</c> is left
/// unset and every org-scoped query legitimately returns zero rows (Requirement 10.4).
/// </para>
/// <para>
/// Usage — wrap the unit of work that belongs to a single organization:
/// <code>
/// using (OrgContextScope.For(destination.OrganizationId))
/// {
///     // Every query/insert/update in here runs with app.current_org = destination.OrganizationId.
///     await repository.UpdateAsync(batch, ct);
/// }
/// </code>
/// </para>
/// <para>
/// The scope is backed by an <see cref="System.Threading.AsyncLocal{T}"/>, so it flows across
/// awaits within the same execution context, does not leak to unrelated work, and restores the
/// previous org on disposal — which makes scopes safe to nest (an inner scope for org B reverts to
/// org A when it ends). Always dispose with <c>using</c>; leaving a scope open would pin the org
/// for whatever else runs on that execution context.
/// </para>
/// </summary>
public static class OrgContextScope
{
    /// <summary>
    /// Sets the organization context to <paramref name="organizationId"/> until the returned handle
    /// is disposed, at which point the previous context (possibly none) is restored.
    /// </summary>
    /// <param name="organizationId">The organization the worker is processing work for.</param>
    /// <returns>A handle that restores the previous organization context when disposed.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="organizationId"/> is <see cref="Guid.Empty"/>. An empty org is never a valid
    /// tenant: it would silently make every org-scoped query return nothing, so it is rejected as a
    /// caller bug rather than being applied.
    /// </exception>
    public static IDisposable For(Guid organizationId)
    {
        if (organizationId == Guid.Empty)
        {
            throw new ArgumentException(
                "An empty organization id cannot be used as the org context; pass the organization the work belongs to.",
                nameof(organizationId));
        }

        return OrgContextAccessor.BeginScope(organizationId);
    }

    /// <summary>
    /// Convenience overload for callers holding a nullable organization id. When
    /// <paramref name="organizationId"/> has a value this behaves exactly like
    /// <see cref="For(Guid)"/>; when it is <c>null</c> (or <see cref="Guid.Empty"/>) no context is
    /// established and the returned handle does nothing. Leaving the context unset is the safe
    /// default: org-scoped queries then match no rows (Requirement 10.4).
    /// </summary>
    public static IDisposable ForOrNone(Guid? organizationId)
        => organizationId is { } orgId && orgId != Guid.Empty
            ? OrgContextAccessor.BeginScope(orgId)
            : NoScope.Instance;

    /// <summary>No-op handle returned when there is no organization to scope to.</summary>
    private sealed class NoScope : IDisposable
    {
        internal static readonly NoScope Instance = new();

        public void Dispose()
        {
            // Nothing was assigned, so nothing needs restoring.
        }
    }
}
