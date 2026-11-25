using FsCheck;
using FsCheck.Fluent;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Sanity checks for the platform-hardening test scaffolding itself: confirms
/// the FsCheck + xUnit wiring runs, the shared 100-iteration default is applied,
/// and the tag convention renders as documented in the design.
/// </summary>
public class ScaffoldingSanityTests
{
    [Fact]
    public void DefaultMaxTest_IsOneHundred()
    {
        Assert.Equal(100, PlatformHardeningPropertyAttribute.DefaultMaxTest);
    }

    [Theory]
    [InlineData(1, "Outbox transactional atomicity", "Feature: platform-hardening, Property 1: Outbox transactional atomicity")]
    [InlineData(27, "Readiness aggregation correctness", "Feature: platform-hardening, Property 27: Readiness aggregation correctness")]
    public void Tag_RendersCanonicalConvention(int number, string title, string expected)
    {
        Assert.Equal(expected, PlatformHardeningTags.For(number, title));
    }

    // Confirms the shared property attribute drives FsCheck through xUnit.
    [PlatformHardeningProperty]
    [Trait(PlatformHardeningTags.TraitName, "Scaffolding")]
    public FsCheck.Property Reversing_A_List_Twice_Yields_The_Original(int[] xs)
    {
        var roundTripped = xs.Reverse().Reverse().ToArray();
        return (roundTripped.SequenceEqual(xs)).ToProperty();
    }
}
