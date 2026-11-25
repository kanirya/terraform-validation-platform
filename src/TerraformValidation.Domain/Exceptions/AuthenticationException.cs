namespace TerraformValidation.Domain.Exceptions;

/// <summary>
/// Thrown when authentication fails.
/// </summary>
public class AuthenticationException : PlatformException
{
    public AuthenticationException(string message) : base("AUTH_ERROR", message) { }
}
