using Microsoft.Extensions.Logging;
using Prometheus;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

public class ObservabilityService : IObservabilityService
{
    private readonly ILogger<ObservabilityService> _logger;

    // Histograms
    private static readonly Histogram ExecutionDuration = Metrics.CreateHistogram(
        "terraform_execution_duration_ms",
        "Execution duration in milliseconds",
        new HistogramConfiguration
        {
            LabelNames = new[] { "environment", "correlation_id" },
            Buckets = Histogram.ExponentialBuckets(100, 2, 12)
        });

    private static readonly Histogram QueueLatency = Metrics.CreateHistogram(
        "terraform_execution_queue_latency_ms",
        "Queue latency in milliseconds",
        new HistogramConfiguration
        {
            LabelNames = new[] { "environment", "correlation_id" },
            Buckets = Histogram.ExponentialBuckets(50, 2, 10)
        });

    // Gauges
    private static readonly Gauge WorkerUtilization = Metrics.CreateGauge(
        "terraform_worker_utilization_percent",
        "Worker utilization percentage",
        new GaugeConfiguration { LabelNames = new[] { "environment", "correlation_id" } });

    private static readonly Gauge WorkerActiveCount = Metrics.CreateGauge(
        "terraform_worker_active_count",
        "Number of active workers",
        new GaugeConfiguration { LabelNames = new[] { "environment", "correlation_id" } });

    private static readonly Gauge QueueLength = Metrics.CreateGauge(
        "terraform_queue_length",
        "Current queue length",
        new GaugeConfiguration { LabelNames = new[] { "environment", "correlation_id" } });

    // Counters
    private static readonly Counter CacheHitCount = Metrics.CreateCounter(
        "terraform_cache_hit_count",
        "Number of cache hits",
        new CounterConfiguration { LabelNames = new[] { "environment", "correlation_id" } });

    private static readonly Counter CacheMissCount = Metrics.CreateCounter(
        "terraform_cache_miss_count",
        "Number of cache misses",
        new CounterConfiguration { LabelNames = new[] { "environment", "correlation_id" } });

    private static readonly Counter RateLimitViolationCount = Metrics.CreateCounter(
        "terraform_rate_limit_violation_count",
        "Number of rate limit violations",
        new CounterConfiguration { LabelNames = new[] { "environment", "correlation_id" } });

    public ObservabilityService(ILogger<ObservabilityService> logger)
    {
        _logger = logger;
    }

    public void EmitMetric(PlatformMetric metric)
    {
        var labelValues = ExtractLabelValues(metric.Tags);

        switch (metric.Name)
        {
            case "execution.duration_ms":
                ExecutionDuration.WithLabels(labelValues).Observe(metric.Value);
                break;
            case "execution.queue_latency_ms":
                QueueLatency.WithLabels(labelValues).Observe(metric.Value);
                break;
            case "worker.utilization_percent":
                WorkerUtilization.WithLabels(labelValues).Set(metric.Value);
                break;
            case "worker.active_count":
                WorkerActiveCount.WithLabels(labelValues).Set(metric.Value);
                break;
            case "queue.length":
                QueueLength.WithLabels(labelValues).Set(metric.Value);
                break;
            case "cache.hit_count":
                CacheHitCount.WithLabels(labelValues).Inc(metric.Value);
                break;
            case "cache.miss_count":
                CacheMissCount.WithLabels(labelValues).Inc(metric.Value);
                break;
            case "rate_limit.violation_count":
                RateLimitViolationCount.WithLabels(labelValues).Inc(metric.Value);
                break;
            default:
                _logger.LogWarning("Unknown metric name: {MetricName}", metric.Name);
                break;
        }

        _logger.LogDebug("Metric emitted: {MetricName} = {Value} {Unit}",
            metric.Name, metric.Value, metric.Unit);
    }

    public TraceSpan StartSpan(string name, Guid correlationId)
    {
        var span = new TraceSpan(
            TraceId: Guid.NewGuid().ToString("N"),
            SpanId: Guid.NewGuid().ToString("N"),
            ParentSpanId: null,
            Name: name,
            CorrelationId: correlationId,
            StartTime: DateTime.UtcNow,
            EndTime: null,
            Attributes: new Dictionary<string, string>());

        _logger.LogInformation(
            "Span started: {SpanName} TraceId={TraceId} SpanId={SpanId} CorrelationId={CorrelationId}",
            span.Name, span.TraceId, span.SpanId, span.CorrelationId);

        return span;
    }

    public void EndSpan(TraceSpan span)
    {
        var endTime = DateTime.UtcNow;
        var duration = endTime - span.StartTime;

        _logger.LogInformation(
            "Span completed: {SpanName} TraceId={TraceId} SpanId={SpanId} CorrelationId={CorrelationId} DurationMs={DurationMs}",
            span.Name, span.TraceId, span.SpanId, span.CorrelationId, duration.TotalMilliseconds);
    }

    private static string[] ExtractLabelValues(Dictionary<string, string> tags)
    {
        tags.TryGetValue("environment", out var environment);
        tags.TryGetValue("correlation_id", out var correlationId);
        return new[] { environment ?? "", correlationId ?? "" };
    }
}
