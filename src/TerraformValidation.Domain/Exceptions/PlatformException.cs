using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Domain.Exceptions;

/// <summary>
/// Abstract base class for all platform exceptions.
/// </summary>
public abstract class PlatformException : Exception
{
    public string Code { get; }
    public string? CorrelationId { get; set; }
    public PipelineStage? Stage { get; set; }
    public bool Retryable { get; }

    protected PlatformException(string code, string message, bool retryable = false, Exception? inner = null)
        : base(message, inner)
    {
        Code = code;
        Retryable = retryable;
    }
}
