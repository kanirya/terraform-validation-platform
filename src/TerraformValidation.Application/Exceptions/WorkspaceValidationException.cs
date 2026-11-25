using TerraformValidation.Application.DTOs;

namespace TerraformValidation.Application.Exceptions;

/// <summary>
/// Thrown when workspace validation fails with one or more errors.
/// </summary>
public class WorkspaceValidationException : Exception
{
    public List<ValidationErrorDto> Errors { get; }

    public WorkspaceValidationException(List<ValidationErrorDto> errors)
        : base("One or more validation errors occurred.")
    {
        Errors = errors;
    }
}
