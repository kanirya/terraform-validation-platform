using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class WebhookDeliveryConfiguration : IEntityTypeConfiguration<WebhookDelivery>
{
    public void Configure(EntityTypeBuilder<WebhookDelivery> builder)
    {
        builder.ToTable("webhook_deliveries");

        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).HasColumnName("id");
        builder.Property(d => d.WebhookId).HasColumnName("webhook_id");
        builder.Property(d => d.EventId).HasColumnName("event_id");
        builder.Property(d => d.EventType).HasColumnName("event_type").HasMaxLength(100);
        builder.Property(d => d.Attempt).HasColumnName("attempt");
        builder.Property(d => d.Status).HasColumnName("status").HasMaxLength(20);
        builder.Property(d => d.HttpStatus).HasColumnName("http_status");
        builder.Property(d => d.NextRetryAt).HasColumnName("next_retry_at");
        builder.Property(d => d.Error).HasColumnName("error");
        builder.Property(d => d.RequestPayload).HasColumnName("request_payload");
        builder.Property(d => d.CreatedAt).HasColumnName("created_at");

        builder.HasIndex(d => new { d.Status, d.NextRetryAt })
            .HasDatabaseName("ix_webhook_deliveries_status_next_retry_at");
        builder.HasIndex(d => d.WebhookId)
            .HasDatabaseName("ix_webhook_deliveries_webhook_id");
    }
}
