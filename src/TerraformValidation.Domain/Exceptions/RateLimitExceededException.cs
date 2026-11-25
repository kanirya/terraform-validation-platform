namespace TerraformValidation.Domain.Exceptions;

/// <summary>
/// Thrown when a rate limit is exceeded.
/// </summary>
public class RateLimitExceededException : PlatformException
{
    public int RetryAfterSeconds { get; }

    public RateLimitExceededException(int retryAfterSeconds)
        : base("RATE_LIMIT_EXCEEDED", "Rate limit exceeded", false)
    {
        RetryAfterSeconds = retryAfterSeconds;
    }
}
