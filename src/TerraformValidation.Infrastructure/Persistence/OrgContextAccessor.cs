using Microsoft.AspNetCore.Http;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Persistence;

/// <summary>
/// Resolves the ambient organization context for the current request or worker scope
/// (Requirement 10.1).
/// <para>
/// API path: the current org is read from the authenticated JWT <c>org_id</c> claim via
/// <see cref="IHttpContextAccessor"/> — the same trusted, server-signed claim used by
/// <c>OrgScopeMiddleware</c> and the controller audit helpers.
/// </para>
/// <para>
/// Worker/background path: a worker can assign the org explicitly through
/// <see cref="BeginScope(Guid)"/>. The assignment is backed by an <see cref="AsyncLocal{T}"/>
/// so it flows with the async execution context and does not leak across unrelated scopes.
/// An explicitly-assigned value takes precedence over any JWT claim.
/// </para>
/// </summary>
public sealed class OrgContextAccessor : IOrgContextAccessor
{
    /// <summary>The JWT claim type that carries the organization id (server-signed).</summary>
    internal const string OrgClaimType = "org_id";

    // AsyncLocal so a worker-assigned org flows with the async context and is isolated per scope.
    private static readonly AsyncLocal<Guid?> AssignedOrg = new();

    private readonly IHttpContextAccessor _httpContextAccessor;

    public OrgContextAccessor(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    /// <inheritdoc />
    public Guid? CurrentOrg
    {
        get
        {
            // Worker/background path: an explicitly-assigned value wins.
            if (AssignedOrg.Value is { } assigned)
            {
                return assigned;
            }

            // API path: resolve from the authenticated JWT org claim.
            var claim = _httpContextAccessor.HttpContext?.User?.FindFirst(OrgClaimType)?.Value;
            return Guid.TryParse(claim, out var orgId) ? orgId : null;
        }
    }

    /// <summary>
    /// Assigns the organization context for a worker/background scope (Requirement 10.3). The
    /// returned handle restores the previous value when disposed, so scopes nest cleanly.
    /// </summary>
    public static IDisposable BeginScope(Guid organizationId)
    {
        var previous = AssignedOrg.Value;
        AssignedOrg.Value = organizationId;
        return new AssignedOrgScope(previous);
    }

    private sealed class AssignedOrgScope : IDisposable
    {
        private readonly Guid? _previous;
        private bool _disposed;

        public AssignedOrgScope(Guid? previous) => _previous = previous;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            AssignedOrg.Value = _previous;
            _disposed = true;
        }
    }
}
