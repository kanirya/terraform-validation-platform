namespace TerraformValidation.Infrastructure.Observability;

/// <summary>
/// Ambient <c>Correlation_Id</c> accessor backed by <see cref="AsyncLocal{T}"/>.
///
/// The correlation middleware establishes the value for the duration of an HTTP request, and
/// background workers establish it for the duration of a unit of work (adopting the originating
/// <c>Correlation_Id</c> carried on an outbox record). Because the value is ambient rather than
/// tied to <c>HttpContext</c>, log events emitted by worker and library code — outside any request
/// scope and outside any Serilog <c>LogContext</c> push — are still enriched
/// (Requirements 3.2, 3.4).
/// </summary>
public static class CorrelationContext
{
    /// <summary>Structured-log property name carrying the correlation identifier.</summary>
    public const string LogPropertyName = "Correlation_Id";

    /// <summary>Request/response header carrying the correlation identifier.</summary>
    public const string HeaderName = "X-Correlation-ID";

    /// <summary>
    /// <c>HttpContext.Items</c> key used for the correlation identifier. Retained as
    /// <c>CorrelationId</c> for compatibility with existing readers (e.g. the exception handler).
    /// </summary>
    public const string HttpContextItemKey = "CorrelationId";

    /// <summary>Upper bound on an accepted inbound correlation identifier.</summary>
    private const int MaxLength = 128;

    private static readonly AsyncLocal<string?> Ambient = new();

    /// <summary>
    /// The correlation identifier for the current logical operation, or <c>null</c> when none has
    /// been established.
    /// </summary>
    public static string? Current => Ambient.Value;

    /// <summary>Generates a fresh correlation identifier.</summary>
    public static string NewId() => Guid.NewGuid().ToString("D");

    /// <summary>
    /// Establishes <paramref name="correlationId"/> as the ambient correlation identifier until the
    /// returned scope is disposed, at which point the previous value is restored. Passing a null or
    /// blank value clears the ambient value for the scope.
    /// </summary>
    public static IDisposable BeginScope(string? correlationId)
    {
        var previous = Ambient.Value;
        Ambient.Value = Normalize(correlationId);
        return new AmbientScope(previous);
    }

    /// <summary>
    /// Returns <paramref name="candidate"/> when it is an acceptable correlation identifier,
    /// otherwise <c>null</c>. Identifiers are bounded in length and restricted to characters that
    /// are safe to embed in structured logs and response headers, so a hostile inbound header
    /// cannot inject control characters or unbounded content into the log stream.
    /// </summary>
    public static string? Sanitize(string? candidate)
    {
        var value = Normalize(candidate);
        if (value is null || value.Length > MaxLength)
        {
            return null;
        }

        foreach (var c in value)
        {
            var allowed = char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':';
            if (!allowed)
            {
                return null;
            }
        }

        return value;
    }

    private static string? Normalize(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed class AmbientScope(string? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Ambient.Value = previous;
        }
    }
}
