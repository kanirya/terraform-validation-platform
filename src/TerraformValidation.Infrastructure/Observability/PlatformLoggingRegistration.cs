using Microsoft.AspNetCore.Http;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;

namespace TerraformValidation.Infrastructure.Observability;

/// <summary>
/// Single definition of the platform's structured-logging pipeline (Requirements 3.1, 3.2, 3.3):
/// compact JSON output on the console, enriched with <c>Correlation_Id</c> and <c>Trace_Id</c>.
///
/// Applied twice by the host: once to the bootstrap logger (before the DI container exists) and once
/// to the runtime logger (with <see cref="IHttpContextAccessor"/> available), so log entries emitted
/// during startup are shaped and enriched identically to those emitted while serving traffic.
///
/// Enrichment is applied by enricher instances rather than by <c>LogContext</c> pushes, so every log
/// event is covered — including events emitted by background workers and library code that never
/// enter a request scope.
/// </summary>
public static class PlatformLoggingRegistration
{
    /// <summary>
    /// Configures JSON output, minimum levels, and the platform enrichers.
    /// </summary>
    /// <param name="configuration">The Serilog configuration to mutate.</param>
    /// <param name="httpContextAccessor">
    /// Optional accessor used as a fallback source for the <c>Correlation_Id</c> when the ambient
    /// <see cref="CorrelationContext"/> value has not been established. Null during bootstrap.
    /// </param>
    public static LoggerConfiguration ConfigurePlatformLogging(
        this LoggerConfiguration configuration,
        IHttpContextAccessor? httpContextAccessor = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        return configuration
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .Enrich.With(new CorrelationIdEnricher(httpContextAccessor))
            .Enrich.With(new TraceIdEnricher())
            // Structured JSON output (Requirement 3.1).
            .WriteTo.Console(new CompactJsonFormatter());
    }
}
