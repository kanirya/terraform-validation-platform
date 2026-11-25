namespace TerraformValidation.Domain.Exceptions;

/// <summary>
/// Thrown when a requested resource cannot be found.
/// </summary>
public class NotFoundException : PlatformException
{
    public NotFoundException(string resource, object id)
        : base("NOT_FOUND", $"{resource} '{id}' not found") { }
}
