using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Domain.Exceptions;

/// <summary>
/// Thrown when a pipeline execution stage fails.
/// </summary>
public class ExecutionException : PlatformException
{
    public ExecutionException(string message, string? stage = null, Exception? inner = null)
        : base("EXECUTION_ERROR", message, false, inner)
    {
        if (stage is not null && Enum.TryParse<PipelineStage>(stage, ignoreCase: true, out var parsed))
            Stage = parsed;
    }
}
