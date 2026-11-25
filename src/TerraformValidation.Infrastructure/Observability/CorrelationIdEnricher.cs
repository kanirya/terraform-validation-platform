using Microsoft.AspNetCore.Http;
using Serilog.Core;
using Serilog.Events;

namespace TerraformValidation.Infrastructure.Observability;

/// <summary>
/// Serilog enricher that attaches the <c>Correlation_Id</c> to every log event
/// (Requirement 3.2, 3.4).
///
/// Resolution order:
///   1. <see cref="CorrelationContext.Current"/> — the ambient <see cref="AsyncLocal{T}"/> value set
///      by the correlation middleware (API path) or by a worker adopting an outbox record's
///      originating correlation identifier (background path). This covers log events emitted outside
///      any <c>HttpContext</c> and outside any Serilog <c>LogContext</c> push.
///   2. <c>HttpContext.Items</c> — a fallback for code paths that set the request item without
///      establishing the ambient scope.
///
/// When no correlation identifier can be resolved, the property is omitted rather than emitted with
/// a placeholder, so queries on <c>Correlation_Id</c> never match unrelated entries.
/// </summary>
public sealed class CorrelationIdEnricher : ILogEventEnricher
{
    private readonly IHttpContextAccessor? _httpContextAccessor;

    public CorrelationIdEnricher()
        : this(null)
    {
    }

    public CorrelationIdEnricher(IHttpContextAccessor? httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        ArgumentNullException.ThrowIfNull(propertyFactory);

        var correlationId = CorrelationContext.Current ?? FromHttpContext();
        if (string.IsNullOrEmpty(correlationId))
        {
            return;
        }

        logEvent.AddPropertyIfAbsent(
            propertyFactory.CreateProperty(CorrelationContext.LogPropertyName, correlationId));
    }

    private string? FromHttpContext()
    {
        // Accessing HttpContext outside a request returns null; never throws.
        var items = _httpContextAccessor?.HttpContext?.Items;
        if (items is null)
        {
            return null;
        }

        return items.TryGetValue(CorrelationContext.HttpContextItemKey, out var value)
            ? value?.ToString()
            : null;
    }
}
