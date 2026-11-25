namespace TerraformValidation.Domain.ValueObjects;

/// <summary>
/// Capability-lattice helpers for <see cref="DesignRole"/>. Roles are ordered
/// Viewer &lt; Commenter &lt; Editor &lt; Admin, so a higher role subsumes the capabilities of every
/// lower role. (Requirements 21.3–21.7, 13.9)
/// </summary>
public static class DesignRoleExtensions
{
    /// <summary>
    /// Returns <c>true</c> when <paramref name="role"/> confers at least the capabilities of
    /// <paramref name="required"/> per the Viewer &lt; Commenter &lt; Editor &lt; Admin lattice.
    /// </summary>
    public static bool HasAtLeast(this DesignRole role, DesignRole required) => role >= required;
}
