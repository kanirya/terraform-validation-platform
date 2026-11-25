namespace TerraformValidation.Tests.Property;

/// <summary>
/// Shared tag convention for platform-hardening property tests.
///
/// Every property test in this feature is tagged with the human-readable
/// label <c>Feature: platform-hardening, Property {N}: {title}</c> (matching
/// the design's Testing Strategy). Apply it with an xUnit trait, e.g.:
///
/// <code>
/// [PlatformHardeningProperty]
/// [Trait(PlatformHardeningTags.TraitName, "Property 1")]
/// public Property OutboxTransactionalAtomicity() { ... }
/// </code>
///
/// Use <see cref="For(int, string)"/> to build the canonical label for a
/// given property number and title.
/// </summary>
public static class PlatformHardeningTags
{
    /// <summary>The feature name shared across all platform-hardening tests.</summary>
    public const string Feature = "platform-hardening";

    /// <summary>The xUnit trait name used to categorize platform-hardening properties.</summary>
    public const string TraitName = "Property";

    /// <summary>
    /// Builds the canonical tag label:
    /// <c>Feature: platform-hardening, Property {number}: {title}</c>.
    /// </summary>
    public static string For(int number, string title)
        => $"Feature: {Feature}, Property {number}: {title}";
}
