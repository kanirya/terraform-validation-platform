namespace TerraformValidation.Domain.ValueObjects;

/// <summary>
/// Per-Design access role. Ordered as a capability lattice where later members
/// subsume the capabilities of earlier ones: Viewer &lt; Commenter &lt; Editor &lt; Admin.
/// (Requirements 21.3–21.7)
/// </summary>
public enum DesignRole
{
    Viewer,
    Commenter,
    Editor,
    Admin
}
