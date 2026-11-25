using Microsoft.Extensions.Logging;

namespace TerraformValidation.Application.Services;

public static class RetryHelper
{
    public static async Task<T> WithRetryAsync<T>(
        Func<Task<T>> operation,
        int maxAttempts,
        int backoffMs,
        string stage,
        Guid correlationId,
        ILogger logger,
        CancellationToken ct = default)
    {
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                return await operation();
            }
            catch (Exception ex) when (IsTransient(ex) && attempt < maxAttempts)
            {
                var delay = backoffMs * (int)Math.Pow(2, attempt - 1);
                logger.LogWarning(
                    "Retrying {Stage} after transient failure (attempt {Attempt}/{Max}, CorrelationId: {CorrelationId}): {Error}",
                    stage, attempt, maxAttempts, correlationId, ex.Message);
                await Task.Delay(delay, ct);
            }
        }
        // This line is unreachable because the last attempt will throw
        throw new InvalidOperationException("Unreachable");
    }

    public static bool IsTransient(Exception ex)
    {
        return ex is HttpRequestException
            or TimeoutException
            or IOException
            or OperationCanceledException;
    }
}
