namespace TerraformValidation.Domain.Exceptions;

/// <summary>
/// Thrown when credential operations fail.
/// </summary>
public class CredentialException : PlatformException
{
    public CredentialException(string message) : base("CREDENTIAL_ERROR", message) { }
}
