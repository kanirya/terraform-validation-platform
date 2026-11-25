using TerraformValidation.Application.DTOs;

namespace TerraformValidation.Application.Interfaces;

public interface IExecutionEngine
{
    Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken ct = default);
    Task CancelExecutionAsync(string runId, CancellationToken ct = default);
}
