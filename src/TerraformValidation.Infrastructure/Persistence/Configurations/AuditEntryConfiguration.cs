using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> builder)
    {
        builder.ToTable("audit_logs");

        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).HasColumnName("id");
        builder.Property(a => a.Timestamp).HasColumnName("timestamp");
        builder.Property(a => a.UserId).HasColumnName("user_id").HasMaxLength(200);
        builder.Property(a => a.Operation).HasColumnName("operation").HasMaxLength(100);
        builder.Property(a => a.TargetEnvironment).HasColumnName("target_environment").HasMaxLength(20);
        builder.Property(a => a.TargetRunId).HasColumnName("target_run_id");
        builder.Property(a => a.Outcome).HasColumnName("outcome").HasMaxLength(20);
        builder.Property(a => a.CorrelationId).HasColumnName("correlation_id");

        // Enterprise audit fields
        builder.Property(a => a.OrganizationId).HasColumnName("organization_id");
        builder.Property(a => a.IpAddress).HasColumnName("ip_address").HasMaxLength(50);
        builder.Property(a => a.ResourceType).HasColumnName("resource_type").HasMaxLength(128);
        builder.Property(a => a.ResourceId).HasColumnName("resource_id").HasMaxLength(256);
        builder.Property(a => a.ActorEmail).HasColumnName("actor_email").HasMaxLength(256);

        builder.Property(a => a.Details)
            .HasColumnName("details")
            .HasColumnType("jsonb")
            .HasConversion(
                v => v == null ? null : JsonSerializer.Serialize(v, JsonSerializerOptions.Default),
                v => v == null ? null : JsonSerializer.Deserialize<Dictionary<string, object>>(v, JsonSerializerOptions.Default));

        builder.HasIndex(a => a.UserId).HasDatabaseName("ix_audit_logs_user_id");
        builder.HasIndex(a => a.Timestamp).IsDescending().HasDatabaseName("ix_audit_logs_timestamp");
        builder.HasIndex(a => a.CorrelationId).HasDatabaseName("ix_audit_logs_correlation_id");
        // Composite index for filtered audit queries by organization + time range
        builder.HasIndex(a => new { a.OrganizationId, a.Timestamp })
            .IsDescending(false, true)
            .HasDatabaseName("ix_audit_logs_org_timestamp");
    }
}
