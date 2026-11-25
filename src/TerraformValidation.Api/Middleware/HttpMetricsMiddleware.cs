using System.Diagnostics;
using TerraformValidation.Infrastructure.Observability;

namespace TerraformValidation.Api.Middleware;

/// <summary>
/// Records the platform HTTP metric instruments for each inbound request: request count, latency,
/// and error count, tagged by the matched route template (Requirement 2.2).
///
/// Placed outside <see cref="ExceptionHandlingMiddleware"/> so that requests terminating in an
/// unhandled exception are still counted (and counted as errors) with their full wall-clock
/// duration. The route template is read after the downstream pipeline completes, at which point
/// endpoint routing has resolved the matched endpoint; unmatched requests are tagged
/// <c>unknown</c> so tag cardinality stays bounded rather than growing with raw paths.
///
/// Recording never fails a request: the meter is a no-op sink when no exporter/listener is
/// attached, so metrics stay graceful when telemetry is unconfigured (Requirement 2.5).
/// </summary>
public class HttpMetricsMiddleware
{
    private readonly RequestDelegate _next;
    private readonly PlatformMetrics _metrics;

    public HttpMetricsMiddleware(RequestDelegate next, PlatformMetrics metrics)
    {
        _next = next;
        _metrics = metrics;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var start = Stopwatch.GetTimestamp();
        var faulted = false;

        try
        {
            await _next(context);
        }
        catch
        {
            faulted = true;
            throw;
        }
        finally
        {
            var elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

            _metrics.RecordHttpRequest(
                route: ResolveRoute(context),
                method: context.Request.Method,
                statusCode: context.Response.StatusCode,
                durationMs: elapsedMs,
                unhandledException: faulted);
        }
    }

    /// <summary>
    /// Resolves the low-cardinality route tag: the matched endpoint's route template when routing
    /// matched, otherwise null (recorded as <c>unknown</c>).
    /// </summary>
    private static string? ResolveRoute(HttpContext context)
    {
        var endpoint = context.GetEndpoint();

        return endpoint switch
        {
            RouteEndpoint routeEndpoint => routeEndpoint.RoutePattern.RawText,
            not null => endpoint.DisplayName,
            _ => null
        };
    }
}
