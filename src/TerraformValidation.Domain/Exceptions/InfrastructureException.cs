namespace TerraformValidation.Domain.Exceptions;

/// <summary>
/// Thrown when an infrastructure-level failure occurs (network, service unavailability).
/// </summary>
public class InfrastructureException : PlatformException
{
    public InfrastructureException(string message, bool retryable = true, Exception? inner = null)
        : base("INFRASTRUCTURE_ERROR", message, retryable, inner) { }
}
