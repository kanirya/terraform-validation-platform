namespace TerraformValidation.Domain.Exceptions;

/// <summary>
/// Thrown when an operation conflicts with existing state (e.g., duplicate name).
/// </summary>
public class ConflictException : PlatformException
{
    public ConflictException(string message) : base("CONFLICT", message) { }
}
