namespace TerraformValidation.Application.Configuration;

/// <summary>
/// Optional policy-engine selection. When <see cref="Engine"/> is unset, no pluggable
/// policy engine is wired in and evaluation degrades gracefully (records a skipped
/// result rather than failing a run).
/// Bound from the "Policy" configuration section.
/// </summary>
public class Policy
{
    /// <summary>
    /// Selects the policy engine (e.g. "opa"). Null/empty =&gt; disabled.
    /// </summary>
    public string? Engine { get; set; }

    /// <summary>Optional path to the OPA/conftest binary when the shell-out engine is used.</summary>
    public string? OpaPath { get; set; }

    /// <summary>Optional directory or bundle path containing Rego policies.</summary>
    public string? PolicyPath { get; set; }
}
