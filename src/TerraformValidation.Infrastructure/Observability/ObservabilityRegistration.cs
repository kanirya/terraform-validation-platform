using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using TerraformValidation.Application.Configuration;

namespace TerraformValidation.Infrastructure.Observability;

/// <summary>
/// Registers OpenTelemetry tracing and metrics for the platform.
///
/// Design principle — graceful degradation:
///   * ASP.NET Core + Npgsql instrumentation is registered unconditionally so spans/metrics
///     are always produced in-process.
///   * The OTLP exporter is added ONLY when <see cref="ObservabilityOptions.OtlpEndpoint"/> is set.
///     When unset, telemetry is simply not exported and no request is failed (Requirement 1.4).
///   * When an OTLP collector is configured but unreachable, the SDK's batching exporter swallows
///     the failure on a background thread; the request path is never affected (Requirement 1.5).
///   * The Prometheus scrape endpoint (/metrics) is mapped ONLY when
///     <see cref="ObservabilityOptions.MetricsEnabled"/> is true (Requirements 2.1, 2.5).
/// </summary>
public static class ObservabilityRegistration
{
    /// <summary>
    /// ActivitySource name used by application/background code to create spans that participate
    /// in the same tracing pipeline registered here (Requirement 1.2).
    /// </summary>
    public const string ActivitySourceName = "TerraformValidation.Platform";

    /// <summary>Meter name for platform-defined instruments (HTTP/worker metrics added in later tasks).</summary>
    public const string MeterName = "TerraformValidation.Platform";

    /// <summary>Meter name exposed by the Npgsql provider for connection/command metrics.</summary>
    private const string NpgsqlMeterName = "Npgsql";

    /// <summary>ActivitySource name emitted by the Npgsql ADO.NET provider for command spans.</summary>
    private const string NpgsqlActivitySourceName = "Npgsql";

    /// <summary>
    /// Registers OpenTelemetry tracing + metrics. Instrumentation is always on; exporters are
    /// conditional on configuration. Safe to call when <paramref name="options"/> is unconfigured.
    /// </summary>
    public static IServiceCollection AddPlatformObservability(
        this IServiceCollection services, ObservabilityOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var serviceName = string.IsNullOrWhiteSpace(options.ServiceName)
            ? "terraform-validation-api"
            : options.ServiceName;

        var hasOtlp = !string.IsNullOrWhiteSpace(options.OtlpEndpoint)
                      && Uri.TryCreate(options.OtlpEndpoint, UriKind.Absolute, out _);

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName))
            .WithTracing(tracing =>
            {
                // Always-on instrumentation.
                tracing
                    .AddSource(ActivitySourceName)
                    .AddAspNetCoreInstrumentation()
                    // Npgsql emits command/connection spans on the "Npgsql" ActivitySource.
                    .AddSource(NpgsqlActivitySourceName);

                // Export only when an OTLP endpoint is configured (graceful degradation).
                if (hasOtlp)
                {
                    tracing.AddOtlpExporter(exporter =>
                        exporter.Endpoint = new Uri(options.OtlpEndpoint!));
                }
            })
            .WithMetrics(metrics =>
            {
                metrics
                    .AddMeter(MeterName)
                    .AddMeter(NpgsqlMeterName)
                    .AddAspNetCoreInstrumentation();

                // Prometheus scrape surface is only meaningful when metrics are enabled.
                if (options.MetricsEnabled)
                {
                    metrics.AddPrometheusExporter();
                }

                // Additionally push metrics to an OTLP collector when configured.
                if (hasOtlp)
                {
                    metrics.AddOtlpExporter(exporter =>
                        exporter.Endpoint = new Uri(options.OtlpEndpoint!));
                }
            });

        return services;
    }

    /// <summary>
    /// Maps the Prometheus scraping endpoint at <c>/metrics</c> only when metrics are enabled.
    /// When disabled, the endpoint is never mapped and the platform continues serving requests
    /// (Requirement 2.5).
    /// </summary>
    public static WebApplication MapPlatformObservability(
        this WebApplication app, ObservabilityOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.MetricsEnabled)
        {
            // Provided by OpenTelemetry.Exporter.Prometheus.AspNetCore; defaults to "/metrics".
            app.UseOpenTelemetryPrometheusScrapingEndpoint();
        }

        return app;
    }
}
