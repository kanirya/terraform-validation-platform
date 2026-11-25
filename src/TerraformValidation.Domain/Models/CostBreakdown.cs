namespace TerraformValidation.Domain.Models;

/// <summary>
/// A cost breakdown for a plan run. Resources are grouped by resource type and all
/// monetary values are expressed in USD with two decimal precision (Requirement 16).
/// </summary>
public record CostBreakdown(
    Guid EstimateId,
    Guid RunId,
    decimal TotalMonthlyCost,
    decimal PreviousMonthlyCost,
    decimal DeltaMonthlyCost,
    string Currency,
    string Status,
    string? UnavailableReason,
    IReadOnlyList<ResourceTypeGroup> Groups,
    DateTime CreatedAt)
{
    public const string CurrencyUsd = "USD";
    public const string StatusAvailable = "available";
    public const string StatusUnavailable = "unavailable";

    /// <summary>
    /// Creates an <see cref="StatusUnavailable"/> breakdown for a run when cost estimation could
    /// not be produced (e.g. the Infracost binary/API key is absent or estimation errored). The
    /// existing <see cref="CostBreakdown"/> contract is preserved: monetary values are zeroed,
    /// currency defaults to USD, groups are empty, and <paramref name="reason"/> is surfaced via
    /// <see cref="UnavailableReason"/>. Returning this instead of throwing keeps the run from
    /// failing solely because cost estimation was unavailable (Requirements 15.3, 15.4).
    /// </summary>
    public static CostBreakdown Unavailable(Guid runId, string reason) =>
        new(
            EstimateId: Guid.NewGuid(),
            RunId: runId,
            TotalMonthlyCost: 0m,
            PreviousMonthlyCost: 0m,
            DeltaMonthlyCost: 0m,
            Currency: CurrencyUsd,
            Status: StatusUnavailable,
            UnavailableReason: reason,
            Groups: Array.Empty<ResourceTypeGroup>(),
            CreatedAt: DateTime.UtcNow);
}

/// <summary>
/// A group of resources that share the same resource type (Requirement 16.3).
/// </summary>
public record ResourceTypeGroup(
    string ResourceType,
    decimal GroupMonthlyCost,
    decimal GroupDelta,
    IReadOnlyList<ResourceCostLine> Resources);

/// <summary>
/// A single resource cost line within a breakdown. <see cref="MonthlyCost"/> is the
/// cost after the change, <see cref="PreviousCost"/> is the cost before the change and
/// <see cref="Delta"/> is the per-resource change (Requirement 16.2, 16.4).
/// </summary>
public record ResourceCostLine(
    string Address,
    string ResourceType,
    decimal MonthlyCost,
    decimal PreviousCost,
    decimal Delta,
    string DeltaType,
    bool PricingAvailable);
