namespace TerraformValidation.Domain.Exceptions;

/// <summary>
/// Thrown when domain validation fails (e.g., invalid environment name, bad input).
/// </summary>
public class DomainValidationException : PlatformException
{
    public DomainValidationException(string message) : base("VALIDATION_ERROR", message) { }
}
