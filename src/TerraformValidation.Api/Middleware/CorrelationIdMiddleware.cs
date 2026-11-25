using TerraformValidation.Infrastructure.Observability;

namespace TerraformValidation.Api.Middleware;

/// <summary>
/// Assigns a <c>Correlation_Id</c> to every inbound request — propagating the caller's value when a
/// valid one is supplied, otherwise minting a fresh one — and publishes it three ways
/// (Requirement 3.2):
///
///   * <c>HttpContext.Items["CorrelationId"]</c> for downstream request handlers.
///   * The <c>X-Correlation-ID</c> response header so callers can join their logs to the platform's.
///   * The ambient <see cref="CorrelationContext"/>, which the Serilog
///     <see cref="CorrelationIdEnricher"/> reads. Because the ambient value is an
///     <see cref="AsyncLocal{T}"/>, it flows into any async continuation started while handling the
///     request, so library code logging without access to <c>HttpContext</c> is still enriched.
///
/// An inbound value is only propagated when it passes <see cref="CorrelationContext.Sanitize"/>;
/// otherwise a fresh identifier is issued, so an untrusted header cannot inject control characters
/// or unbounded content into the log stream or the response header.
/// </summary>
public class CorrelationIdMiddleware
{
    private const string CorrelationIdHeader = CorrelationContext.HeaderName;
    private readonly RequestDelegate _next;

    public CorrelationIdMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        // Header lookup is case-insensitive, so "X-Correlation-Id" and "x-correlation-id" match too.
        var inbound = context.Request.Headers[CorrelationIdHeader].FirstOrDefault();
        var correlationId = CorrelationContext.Sanitize(inbound) ?? CorrelationContext.NewId();

        context.Items[CorrelationContext.HttpContextItemKey] = correlationId;
        context.Response.Headers[CorrelationIdHeader] = correlationId;

        // Ambient scope covers every log event emitted while handling this request — including
        // events from code that never sees HttpContext — and is restored on completion so the value
        // cannot leak to another request on the same thread.
        using (CorrelationContext.BeginScope(correlationId))
        {
            await _next(context);
        }
    }
}
