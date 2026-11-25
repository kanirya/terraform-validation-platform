namespace TerraformValidation.Domain.ValueObjects;

/// <summary>
/// Centralizes the rules for workspace environment tiers (Requirement 6.1): exactly three tiers
/// — "development", "staging", and "production". A workspace with no tier assigned is treated as
/// "development" (Requirement 6.4).
/// </summary>
public static class EnvironmentTiers
{
    public const string Development = "development";
    public const string Staging = "staging";
    public const string Production = "production";

    /// <summary>The default tier applied when none is specified.</summary>
    public const string Default = Development;

    /// <summary>The three supported tiers, ordered from lowest to highest protection.</summary>
    public static readonly IReadOnlyList<string> All = new[] { Development, Staging, Production };

    /// <summary>
    /// Normalizes user-supplied tier input to canonical lower-case form. Null/blank input maps to
    /// the default tier ("development").
    /// </summary>
    public static string Normalize(string? tier) =>
        string.IsNullOrWhiteSpace(tier) ? Default : tier.Trim().ToLowerInvariant();

    /// <summary>Returns true when the (normalized) tier is one of the three supported tiers.</summary>
    public static bool IsValid(string? tier) => All.Contains(Normalize(tier));

    /// <summary>
    /// Relative protection rank of a tier. Higher numbers indicate stronger protections.
    /// Unknown tiers rank as the default (development).
    /// </summary>
    public static int Rank(string? tier) => Normalize(tier) switch
    {
        Production => 2,
        Staging => 1,
        _ => 0
    };

    /// <summary>
    /// Returns true when moving from <paramref name="current"/> to <paramref name="target"/> is a
    /// downgrade away from production — i.e. the current tier is "production" and the target tier is a
    /// lower tier. Such a change reduces protections and requires explicit confirmation (Requirement 6.6).
    /// </summary>
    public static bool IsDowngradeFromProduction(string? current, string? target) =>
        Normalize(current) == Production && Rank(target) < Rank(Production);
}
