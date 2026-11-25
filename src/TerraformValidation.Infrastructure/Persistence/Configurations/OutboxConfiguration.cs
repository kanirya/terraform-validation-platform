using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

/// <summary>
/// Model configuration for the transactional outbox (<c>outbox_messages</c>). The row is written in
/// the same EF Core transaction as the state change it accompanies and drained asynchronously
/// (Requirements 6, 7, 8). <see cref="OutboxMessage.Sequence"/> is a database-assigned identity
/// column giving a monotonic persisted order, and <c>ix_outbox_pending</c> supports the drain claim
/// query ordered by <c>(status, next_retry_at, aggregate_id, sequence)</c>.
/// </summary>
public class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable("outbox_messages");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.AggregateId).HasColumnName("aggregate_id").IsRequired();

        // Monotonic persisted order assigned by the database (GENERATED ALWAYS AS IDENTITY).
        builder.Property(e => e.Sequence)
            .HasColumnName("sequence")
            .ValueGeneratedOnAdd()
            .UseIdentityAlwaysColumn();

        builder.Property(e => e.EventType).HasColumnName("event_type").IsRequired();
        builder.Property(e => e.Payload).HasColumnName("payload").HasColumnType("jsonb").IsRequired();
        builder.Property(e => e.CorrelationId).HasColumnName("correlation_id");
        builder.Property(e => e.TraceContext).HasColumnName("trace_context");
        builder.Property(e => e.Status).HasColumnName("status").HasDefaultValue(OutboxMessage.StatusPending).IsRequired();
        builder.Property(e => e.RetryCount).HasColumnName("retry_count").HasDefaultValue(0).IsRequired();
        builder.Property(e => e.NextRetryAt).HasColumnName("next_retry_at");
        builder.Property(e => e.LastError).HasColumnName("last_error");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("now()");
        builder.Property(e => e.DeliveredAt).HasColumnName("delivered_at");

        // Drain claim index: pending messages, respecting backoff, ordered per aggregate by sequence.
        builder.HasIndex(e => new { e.Status, e.NextRetryAt, e.AggregateId, e.Sequence })
            .HasDatabaseName("ix_outbox_pending");
    }
}
