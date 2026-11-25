using TerraformValidation.Application.DTOs;

namespace TerraformValidation.Application.Interfaces;

public interface IWorkspaceValidator
{
    Task<List<ValidationErrorDto>> ValidateAsync(CreateWorkspaceRequest request, CancellationToken ct = default);
}
