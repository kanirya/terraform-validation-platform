namespace TerraformValidation.Domain.Entities;

/// <summary>
/// Canonical values for <see cref="DesignEdge.EdgeType"/>. The existing designer
/// stored free-form edge types (e.g. "reference", "network", "iam", "data_flow");
/// Studio adds an additive distinction between edges that generate a Terraform
/// interpolation (<see cref="Reference"/>) and edges that generate a
/// <c>depends_on</c> entry (<see cref="Dependency"/>). This is additive: existing
/// designs keep their stored values and are treated as references by default.
/// (Requirements 5.7, 7.3, 7.4)
/// </summary>
public static class DesignEdgeType
{
    /// <summary>An attribute reference; emits a Terraform interpolation.</summary>
    public const string Reference = "reference";

    /// <summary>An explicit ordering dependency; emits a <c>depends_on</c> entry.</summary>
    public const string Dependency = "dependency";

    /// <summary>
    /// Returns true when the given edge type denotes a <c>depends_on</c> dependency.
    /// Any value other than <see cref="Dependency"/> is treated as a reference,
    /// preserving backward compatibility with legacy edge types.
    /// </summary>
    public static bool IsDependency(string? edgeType) =>
        string.Equals(edgeType, Dependency, System.StringComparison.OrdinalIgnoreCase);
}
