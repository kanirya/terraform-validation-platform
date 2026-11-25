using FsCheck.Xunit;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Shared FsCheck property attribute for the <c>platform-hardening</c> feature.
///
/// Applies the design's Testing Strategy default of a minimum of
/// <see cref="DefaultMaxTest"/> (100) iterations per property so individual
/// property tests do not need to repeat the configuration.
///
/// Every property test in this feature MUST also carry a
/// <see cref="Xunit.TraitAttribute"/> using <see cref="PlatformHardeningTags"/>
/// so the shared tag convention
/// <c>Feature: platform-hardening, Property {N}: {title}</c> is discoverable.
/// </summary>
public sealed class PlatformHardeningPropertyAttribute : PropertyAttribute
{
    /// <summary>
    /// Minimum number of iterations run per property, per the design's
    /// Testing Strategy ("minimum 100 iterations per property").
    /// </summary>
    public const int DefaultMaxTest = 100;

    public PlatformHardeningPropertyAttribute()
    {
        MaxTest = DefaultMaxTest;
    }
}
