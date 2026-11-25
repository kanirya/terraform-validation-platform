using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Api.Auditing;

/// <summary>
/// Helpers for building fully-populated <see cref="AuditEntry"/> records from the current HTTP
/// request context (authenticated actor, organization scope, and client IP). Controllers use these
/// to record auditable platform events; the central audit logger then persists the entry and queues
/// it for external export (Requirement 23.1).
/// </summary>
public static class ControllerAuditExtensions
{
    /// <summary>
    /// Builds an audit entry for the current request, populating the actor (user id + email),
    /// organization scope, client IP, action, and target resource. Fields that cannot be resolved
    /// from the request (e.g. an unauthenticated login attempt) are left null.
    /// </summary>
    public static AuditEntry BuildAuditEntry(
        this ControllerBase controller,
        string operation,
        string outcome,
        string? resourceType = null,
        string? resourceId = null,
        Guid? organizationId = null,
        string? userId = null,
        string? actorEmail = null,
        Dictionary<string, object>? details = null)
    {
        var user = controller.User;

        userId ??= user?.FindFirstValue(ClaimTypes.NameIdentifier) ?? user?.FindFirstValue("sub");
        actorEmail ??= user?.FindFirstValue(ClaimTypes.Email);
        organizationId ??= ResolveOrganizationId(controller);

        return new AuditEntry
        {
            Id = Guid.NewGuid(),
            Timestamp = DateTime.UtcNow,
            UserId = userId ?? "unknown",
            ActorEmail = actorEmail,
            Operation = operation,
            Outcome = outcome,
            ResourceType = resourceType,
            ResourceId = resourceId,
            OrganizationId = organizationId,
            IpAddress = controller.HttpContext?.Connection.RemoteIpAddress?.ToString(),
            Details = details
        };
    }

    /// <summary>
    /// Resolves the organization scope for the request from the JWT <c>org_id</c> claim, falling
    /// back to the <c>OrgId</c> item set by the org-scope middleware.
    /// </summary>
    public static Guid? ResolveOrganizationId(this ControllerBase controller)
    {
        var claim = controller.User?.FindFirstValue("org_id");
        if (Guid.TryParse(claim, out var fromClaim))
            return fromClaim;

        if (controller.HttpContext is not null &&
            controller.HttpContext.Items.TryGetValue("OrgId", out var item))
        {
            switch (item)
            {
                case Guid g:
                    return g;
                case string s when Guid.TryParse(s, out var parsed):
                    return parsed;
            }
        }

        return null;
    }
}
