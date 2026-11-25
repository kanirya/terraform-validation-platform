namespace TerraformValidation.Application.Configuration;

/// <summary>
/// Optional observability configuration for tracing, metrics, and error tracking.
/// Every field is optional: when unset, the corresponding integration is disabled
/// and the platform degrades gracefully (no request or run is failed as a result).
/// Bound from the "Observability" configuration section.
/// </summary>
public class ObservabilityOptions
{
    /// <summary>OTLP collector endpoint. Null =&gt; trace/metric export disabled.</summary>
    public string? OtlpEndpoint { get; set; }

    /// <summary>Toggles the Prometheus scrape endpoint (/metrics).</summary>
    public bool MetricsEnabled { get; set; } = true;

    /// <summary>Sentry DSN. Null =&gt; error tracking disabled.</summary>
    public string? SentryDsn { get; set; }

    /// <summary>Service name reported to telemetry backends.</summary>
    public string ServiceName { get; set; } = "terraform-validation-api";
}
