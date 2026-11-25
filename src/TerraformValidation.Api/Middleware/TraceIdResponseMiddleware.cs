using System.Diagnostics;
using Serilog.Context;

namespace TerraformValidation.Api.Middleware;

/// <summary>
/// Attaches the current distributed-tracing <c>Trace_Id</c> to the response context for each
/// inbound HTTP request (Requirement 1.1). The trace span itself is created by the OpenTelemetry
/// ASP.NET Core instrumentation registered in <c>AddPlatformObservability</c>; this middleware
/// surfaces that span's Trace_Id to callers (via the <c>X-Trace-Id</c> response header) and to
/// downstream logging (via <c>HttpContext.Items</c> and the Serilog log context).
///
/// When no telemetry exporter is configured the ambient <see cref="Activity"/> may be null; in
/// that case the middleware is a no-op and never fails the request (Requirements 1.4, 1.5).
/// </summary>
public class TraceIdResponseMiddleware
{
    private const string TraceIdHeader = "X-Trace-Id";
    private readonly RequestDelegate _next;

    public TraceIdResponseMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var traceId = Activity.Current?.TraceId.ToString();

        if (!string.IsNullOrEmpty(traceId))
        {
            // Expose to callers and downstream handlers.
            context.Items["TraceId"] = traceId;

            // Response headers must be set before the response body starts streaming.
            context.Response.OnStarting(() =>
            {
                if (!context.Response.Headers.ContainsKey(TraceIdHeader))
                {
                    context.Response.Headers[TraceIdHeader] = traceId;
                }
                return Task.CompletedTask;
            });

            using (LogContext.PushProperty("TraceId", traceId))
            {
                await _next(context);
            }
            return;
        }

        await _next(context);
    }
}
