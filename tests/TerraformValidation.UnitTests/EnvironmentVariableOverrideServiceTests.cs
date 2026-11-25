using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for the pure decision logic behind the environment variable override endpoints:
/// tier validation for override creation (Requirement 9.4) and sensitive-value masking in API
/// responses (Requirement 9.6). The DbContext-backed CRUD wrappers delegate to this logic.
/// </summary>
public class EnvironmentVariableOverrideServiceTests
{
    // --- Requirement 9.4: an override tier must be the workspace tier or a linked promotion tier ---

    [Fact]
    public void ValidateTier_returns_normalized_tier_when_allowed()
    {
        var allowed = new HashSet<string> { "staging" };
        var result = EnvironmentVariableOverrideService.ValidateTier(Guid.NewGuid(), "  Staging ", allowed);
        Assert.Equal("staging", result);
    }

    [Fact]
    public void ValidateTier_allows_tier_from_linked_promotion_chain()
    {
        // A development workspace linked (via promotion) to a production workspace may define a
        // production-tier override even though production is not its own tier.
        var allowed = new HashSet<string> { "development", "production" };
        var result = EnvironmentVariableOverrideService.ValidateTier(Guid.NewGuid(), "production", allowed);
        Assert.Equal("production", result);
    }

    [Fact]
    public void ValidateTier_rejects_tier_not_in_allowed_set()
    {
        var allowed = new HashSet<string> { "development" };
        Assert.Throws<InvalidOperationException>(
            () => EnvironmentVariableOverrideService.ValidateTier(Guid.NewGuid(), "production", allowed));
    }

    [Theory]
    [InlineData("qa")]
    [InlineData("prod")]
    [InlineData("uat")]
    public void ValidateTier_rejects_unsupported_tier_values(string tier)
    {
        // Even if somehow present in the allowed set, an unsupported tier value is rejected first.
        var allowed = new HashSet<string> { tier, "development", "staging", "production" };
        Assert.Throws<InvalidOperationException>(
            () => EnvironmentVariableOverrideService.ValidateTier(Guid.NewGuid(), tier, allowed));
    }

    // --- Requirement 9.6: sensitive override values are masked in API projections ---

    private static EnvironmentVariableOverride Override(Guid variableId, string tier, string value, bool sensitive) => new()
    {
        Id = Guid.NewGuid(),
        WorkspaceVariableId = variableId,
        EnvironmentTier = tier,
        Value = value,
        IsSensitive = sensitive
    };

    [Fact]
    public void BuildOverrideViews_masks_override_when_override_itself_is_sensitive()
    {
        var varId = Guid.NewGuid();
        var overrides = new[] { Override(varId, "staging", "secret", sensitive: true) };
        var sensitiveByVar = new Dictionary<Guid, bool> { [varId] = false };

        var views = EnvironmentVariableOverrideService.BuildOverrideViews(overrides, sensitiveByVar);

        var view = Assert.Single(views);
        Assert.True(view.Sensitive);
        Assert.Equal(EnvironmentVariableOverrideService.MaskedValue, view.Value);
    }

    [Fact]
    public void BuildOverrideViews_masks_override_when_base_variable_is_sensitive()
    {
        var varId = Guid.NewGuid();
        var overrides = new[] { Override(varId, "production", "plain", sensitive: false) };
        // The base workspace variable is flagged sensitive, so its overrides are masked too.
        var sensitiveByVar = new Dictionary<Guid, bool> { [varId] = true };

        var views = EnvironmentVariableOverrideService.BuildOverrideViews(overrides, sensitiveByVar);

        var view = Assert.Single(views);
        Assert.True(view.Sensitive);
        Assert.Equal(EnvironmentVariableOverrideService.MaskedValue, view.Value);
    }

    [Fact]
    public void BuildOverrideViews_exposes_non_sensitive_values()
    {
        var varId = Guid.NewGuid();
        var overrides = new[] { Override(varId, "development", "t3.small", sensitive: false) };
        var sensitiveByVar = new Dictionary<Guid, bool> { [varId] = false };

        var views = EnvironmentVariableOverrideService.BuildOverrideViews(overrides, sensitiveByVar);

        var view = Assert.Single(views);
        Assert.False(view.Sensitive);
        Assert.Equal("t3.small", view.Value);
    }

    // --- Requirement 9.2: tier override replaces base value; missing override falls back ---

    [Fact]
    public void ApplyTierOverrides_replaces_matching_variable_and_falls_back_otherwise()
    {
        var overridden = new WorkspaceVariable { Id = Guid.NewGuid(), Key = "size", Value = "base", Sensitive = false };
        var untouched = new WorkspaceVariable { Id = Guid.NewGuid(), Key = "region", Value = "us-east-1", Sensitive = false };
        var vars = new List<WorkspaceVariable> { overridden, untouched };

        var tierOverrides = new[] { Override(overridden.Id, "staging", "large", sensitive: false) };
        EnvironmentVariableOverrideService.ApplyTierOverrides(vars, tierOverrides);

        Assert.Equal("large", overridden.Value);       // replaced by tier override
        Assert.Equal("us-east-1", untouched.Value);     // fell back to base value
    }

    [Fact]
    public void ApplyTierOverrides_marks_variable_sensitive_when_override_is_sensitive()
    {
        var variable = new WorkspaceVariable { Id = Guid.NewGuid(), Key = "token", Value = "base", Sensitive = false };
        var vars = new List<WorkspaceVariable> { variable };

        EnvironmentVariableOverrideService.ApplyTierOverrides(vars, new[] { Override(variable.Id, "production", "s3cr3t", sensitive: true) });

        Assert.True(variable.Sensitive);
        Assert.Equal("s3cr3t", variable.Value);
    }
}
