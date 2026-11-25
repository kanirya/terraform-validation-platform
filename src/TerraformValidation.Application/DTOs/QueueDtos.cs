using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Application.DTOs;

public record QueuedExecution(Guid RunId, EnvironmentName Environment, DateTime EnqueuedAt, ExecutionRequest Request);

public record QueuePosition(int Position, int EstimatedWaitMs);

public record QueueStatus(
    int QueueLength,
    int EstimatedWaitMs,
    int ActiveExecutions,
    int GlobalLimit,
    Dictionary<string, int> PerEnvironmentLimits);

public record ConcurrencyLimits(int Global, Dictionary<string, int> PerEnvironment);
