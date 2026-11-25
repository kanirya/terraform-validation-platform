namespace TerraformValidation.Application.Configuration;

/// <summary>
/// Optional cost-estimation engine selection. When <see cref="Engine"/> is unset,
/// no pluggable estimator is wired in and cost estimation degrades gracefully
/// (returns an unavailable result rather than failing a run).
/// Bound from the "CostEstimation" configuration section.
/// </summary>
public class CostEstimation
{
    /// <summary>
    /// Selects the cost-estimation engine (e.g. "infracost"). Null/empty =&gt; disabled.
    /// </summary>
    public string? Engine { get; set; }

    /// <summary>Optional path to the Infracost binary when the shell-out engine is used.</summary>
    public string? InfracostPath { get; set; }

    /// <summary>Optional Infracost API key. Null =&gt; engine reports unavailable.</summary>
    public string? ApiKey { get; set; }

    /// <summary>Optional reporting currency override.</summary>
    public string? Currency { get; set; }
}
