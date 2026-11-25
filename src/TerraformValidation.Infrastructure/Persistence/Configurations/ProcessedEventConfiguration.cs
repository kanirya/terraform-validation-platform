using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

/// <summary>
/// Model configuration for the consumer idempotency ledger (<c>processed_events</c>), keyed on the
/// composite primary key <c>(event_id, consumer)</c> so a duplicate delivery is detected per
/// consumer (Requirement 7.1).
/// </summary>
public class ProcessedEventConfiguration : IEntityTypeConfiguration<ProcessedEvent>
{
    public void Configure(EntityTypeBuilder<ProcessedEvent> builder)
    {
        builder.ToTable("processed_events");

        builder.HasKey(e => new { e.EventId, e.Consumer });
        builder.Property(e => e.EventId).HasColumnName("event_id");
        builder.Property(e => e.Consumer).HasColumnName("consumer");
        builder.Property(e => e.ProcessedAt).HasColumnName("processed_at").HasDefaultValueSql("now()").IsRequired();
    }
}
