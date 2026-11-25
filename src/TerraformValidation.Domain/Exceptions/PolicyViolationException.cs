using TerraformValidation.Domain.Models;

namespace TerraformValidation.Domain.Exceptions;

/// <summary>
/// Thrown when one or more policy violations are detected.
/// </summary>
public class PolicyViolationException : PlatformException
{
    public List<PolicyViolationData> Violations { get; }

    public PolicyViolationException(List<PolicyViolationData> violations)
        : base("POLICY_VIOLATION", $"{violations.Count} policy violations detected")
    {
        Violations = violations;
    }
}
