using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for the shared environment tier rules that back workspace create/edit tier selection
/// (Requirement 6.1, 6.4) and the production downgrade confirmation guard (Requirement 6.6).
/// </summary>
public class EnvironmentTierRulesTests
{
    [Theory]
    [InlineData("development")]
    [InlineData("staging")]
    [InlineData("production")]
    [InlineData("Development")]
    [InlineData("  STAGING  ")]
    public void IsValid_accepts_the_three_supported_tiers_case_insensitively(string tier)
    {
        Assert.True(EnvironmentTiers.IsValid(tier));
    }

    [Theory]
    [InlineData("prod")]
    [InlineData("qa")]
    [InlineData("dev")]
    [InlineData("test")]
    public void IsValid_rejects_unsupported_tiers(string tier)
    {
        Assert.False(EnvironmentTiers.IsValid(tier));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Normalize_defaults_blank_input_to_development(string? tier)
    {
        Assert.Equal("development", EnvironmentTiers.Normalize(tier));
        // Requirement 6.4: an unassigned tier is treated as development, which is a valid tier.
        Assert.True(EnvironmentTiers.IsValid(tier));
    }

    [Fact]
    public void Normalize_lowercases_and_trims()
    {
        Assert.Equal("production", EnvironmentTiers.Normalize("  Production "));
    }

    [Theory]
    [InlineData("production", "staging")]
    [InlineData("production", "development")]
    [InlineData("Production", "Development")]
    public void IsDowngradeFromProduction_true_when_moving_down_from_production(string current, string target)
    {
        Assert.True(EnvironmentTiers.IsDowngradeFromProduction(current, target));
    }

    [Theory]
    [InlineData("production", "production")] // no change
    [InlineData("staging", "development")]   // downgrade but not from production
    [InlineData("development", "production")] // upgrade
    [InlineData("staging", "production")]     // upgrade
    public void IsDowngradeFromProduction_false_otherwise(string current, string target)
    {
        Assert.False(EnvironmentTiers.IsDowngradeFromProduction(current, target));
    }
}
