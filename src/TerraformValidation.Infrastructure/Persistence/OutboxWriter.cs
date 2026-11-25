using Microsoft.EntityFrameworkCore;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Observability;

namespace TerraformValidation.Infrastructure.Persistence;

/// <summary>
/// EF Core-backed transactional outbox writer (Requirements 6.1, 6.2).
/// <para>
/// <see cref="Enqueue"/> only enlists the row in the change-tracker of the scoped
/// <see cref="PlatformDbContext"/> — it deliberately never calls <c>SaveChanges</c> and never opens
/// its own transaction. The insert is therefore flushed by whichever <c>SaveChanges</c> the caller
/// already performs for the accompanying state change, so the event lands in the same PostgreSQL
/// transaction as that state change (Requirement 6.1) and is absent entirely if the enclosing
/// transaction rolls back (Requirement 6.2).
/// </para>
/// <para>
/// Because the writer shares the caller's scoped context, callers must resolve it from the same DI
/// scope as the context they save. <see cref="OutboxMessage.Sequence"/> is left unset so the
/// database identity column assigns the monotonic per-aggregate order at insert time.
/// </para>
/// <para>
/// The writer also stamps the record with the originating <c>Correlation_Id</c> and W3C
/// <c>traceparent</c> when the caller did not supply them, so the drain worker can adopt the
/// correlation id in its logs and join its span to the originating trace
/// (Requirements 1.3, 3.4).
/// </para>
/// </summary>
public sealed class OutboxWriter : IOutboxWriter
{
    private readonly PlatformDbContext _db;

    public OutboxWriter(PlatformDbContext db)
    {
        _db = db;
    }

    /// <inheritdoc />
    public void Enqueue(OutboxMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        // Defensive defaults so an enqueued row is always drainable even if a caller hand-built the
        // message instead of using OutboxMessage.For(...).
        if (message.Id == Guid.Empty)
        {
            message.Id = Guid.NewGuid();
        }

        if (string.IsNullOrWhiteSpace(message.Status))
        {
            message.Status = OutboxMessage.StatusPending;
        }

        if (message.CreatedAt == default)
        {
            message.CreatedAt = DateTime.UtcNow;
        }

        // Trace/correlation propagation (Requirements 1.3, 3.4). A caller that knows the
        // originating identifiers (e.g. the pipeline orchestrator, which uses the run's
        // correlation id) wins; otherwise the ambient context of the enqueueing request is
        // captured so the drain worker can adopt it. Never overwrite a supplied value.
        if (string.IsNullOrWhiteSpace(message.CorrelationId))
        {
            message.CorrelationId = CorrelationContext.Current;
        }

        if (string.IsNullOrWhiteSpace(message.TraceContext))
        {
            message.TraceContext = PlatformTracing.CurrentTraceParent();
        }

        // Track as an insert only. No SaveChanges, no transaction: atomicity comes from the
        // enclosing unit of work.
        if (_db.Entry(message).State == EntityState.Detached)
        {
            _db.OutboxMessages.Add(message);
        }
    }
}
