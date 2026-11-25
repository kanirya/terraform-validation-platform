namespace TerraformValidation.Application.DTOs;

public record PlatformMetric(
    string Name,
    double Value,
    string Unit,
    Dictionary<string, string> Tags,
    DateTime Timestamp);

public record TraceSpan(
    string TraceId,
    string SpanId,
    string? ParentSpanId,
    string Name,
    Guid CorrelationId,
    DateTime StartTime,
    DateTime? EndTime,
    Dictionary<string, string> Attributes);
