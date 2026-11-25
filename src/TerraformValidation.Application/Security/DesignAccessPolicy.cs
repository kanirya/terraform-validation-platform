using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Application.Security;

/// <summary>
/// The operations a caller may attempt against a Design. Each action maps to a minimum role in the
/// capability lattice (Requirements 21.4–21.7).
/// </summary>
public enum DesignAction
{
    /// <summary>View the design on the canvas. Minimum role: Viewer. (AC 21.4)</summary>
    View,

    /// <summary>Export the design (workspace/VCS/archive/image/etc.). Minimum role: Viewer. (AC 21.4)</summary>
    Export,

    /// <summary>Create comments / reply / resolve. Minimum role: Commenter. (AC 21.5)</summary>
    Comment,

    /// <summary>Edit nodes, edges, and configuration. Minimum role: Editor. (AC 21.6)</summary>
    EditGraph,

    /// <summary>Change sharing settings and role assignments. Minimum role: Admin. (AC 21.7)</summary>
    ManageSharing,
}

/// <summary>
/// The outcome of an access evaluation.
/// </summary>
public enum AccessDecision
{
    /// <summary>
    /// The resource is not visible to the requester's organization. A cross-organization request is
    /// reported as though the resource does not exist, disclosing nothing about it. (AC 21.1, 21.2)
    /// </summary>
    NotFound,

    /// <summary>The resource is visible to the organization, but the caller's role is insufficient for the action.</summary>
    Denied,

    /// <summary>The action is permitted.</summary>
    Granted,
}

/// <summary>
/// Pure, side-effect-free access-decision predicates for Designs (Requirement 21).
///
/// <para>
/// Two orthogonal concerns are modelled:
/// </para>
/// <list type="bullet">
///   <item><description>
///     <b>Organization isolation</b> — every Studio resource is owned by exactly one organization.
///     A request from a different organization behaves as a <see cref="AccessDecision.NotFound"/>
///     so existence is never disclosed across the tenant boundary (AC 21.1, 21.2).
///   </description></item>
///   <item><description>
///     <b>Role lattice</b> — per-Design roles form the totally-ordered lattice
///     <c>Viewer &lt; Commenter &lt; Editor &lt; Admin</c>. An action is permitted iff the caller's role
///     level meets or exceeds the action's required level, so higher roles subsume every capability
///     of lower roles (AC 21.3–21.7).
///   </description></item>
/// </list>
///
/// <para>
/// These functions are deterministic over their inputs and hold no I/O, so they are validated by
/// property tests (Design Properties 43 and 44).
/// </para>
/// </summary>
public static class DesignAccessPolicy
{
    /// <summary>
    /// The position of a role within the capability lattice. Higher numbers subsume lower ones.
    /// </summary>
    public static int Level(DesignRole role) => role switch
    {
        DesignRole.Viewer => 0,
        DesignRole.Commenter => 1,
        DesignRole.Editor => 2,
        DesignRole.Admin => 3,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown design role."),
    };

    /// <summary>
    /// The minimum role required to perform an action (AC 21.4–21.7).
    /// </summary>
    public static DesignRole RequiredRole(DesignAction action) => action switch
    {
        DesignAction.View => DesignRole.Viewer,
        DesignAction.Export => DesignRole.Viewer,
        DesignAction.Comment => DesignRole.Commenter,
        DesignAction.EditGraph => DesignRole.Editor,
        DesignAction.ManageSharing => DesignRole.Admin,
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unknown design action."),
    };

    /// <summary>
    /// Whether a role is permitted to perform an action: true iff the role's level meets or exceeds
    /// the action's required level. Because the lattice is totally ordered, this guarantees that a
    /// higher role can do everything a lower role can (AC 21.3).
    /// </summary>
    public static bool RoleSatisfies(DesignRole role, DesignAction action)
        => Level(role) >= Level(RequiredRole(action));

    /// <summary>
    /// Whether a resource owned by <paramref name="resourceOrgId"/> is visible to a caller in
    /// <paramref name="requesterOrgId"/>. Visible only within the same organization; an absent
    /// (empty) requester organization sees nothing (AC 21.1, 21.2).
    /// </summary>
    public static bool IsVisibleToOrg(Guid requesterOrgId, Guid resourceOrgId)
        => requesterOrgId != Guid.Empty && requesterOrgId == resourceOrgId;

    /// <summary>
    /// Evaluates a full access decision combining organization isolation and the role lattice.
    ///
    /// <para>
    /// Order matters: the cross-organization check runs first so a foreign resource is always
    /// reported as <see cref="AccessDecision.NotFound"/> regardless of any (irrelevant) role — the
    /// caller must not be able to distinguish "exists but forbidden" from "does not exist" across
    /// the tenant boundary (AC 21.2). Within the organization, a missing grant is a plain
    /// <see cref="AccessDecision.Denied"/>, and an insufficient role is likewise denied (AC 21.4–21.7).
    /// </para>
    /// </summary>
    /// <param name="requesterOrgId">The caller's organization.</param>
    /// <param name="resourceOrgId">The organization that owns the resource.</param>
    /// <param name="role">The caller's role on the resource, or <c>null</c> when they hold no grant.</param>
    /// <param name="action">The action being attempted.</param>
    public static AccessDecision Evaluate(Guid requesterOrgId, Guid resourceOrgId, DesignRole? role, DesignAction action)
    {
        if (!IsVisibleToOrg(requesterOrgId, resourceOrgId))
            return AccessDecision.NotFound;

        if (role is null)
            return AccessDecision.Denied;

        return RoleSatisfies(role.Value, action)
            ? AccessDecision.Granted
            : AccessDecision.Denied;
    }
}
