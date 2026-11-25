using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class ExportDestinationConfiguration : IEntityTypeConfiguration<ExportDestination>
{
    public void Configure(EntityTypeBuilder<ExportDestination> builder)
    {
        builder.ToTable("export_destinations");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.OrganizationId).HasColumnName("organization_id");
        builder.Property(e => e.DestinationType).HasColumnName("destination_type").HasMaxLength(20).IsRequired();
        builder.Property(e => e.Name).HasColumnName("name").HasMaxLength(128).IsRequired();

        // S3 config
        builder.Property(e => e.S3BucketName).HasColumnName("s3_bucket_name").HasMaxLength(256);
        builder.Property(e => e.S3Prefix).HasColumnName("s3_prefix").HasMaxLength(256);
        builder.Property(e => e.S3Region).HasColumnName("s3_region").HasMaxLength(50);
        builder.Property(e => e.S3RoleArn).HasColumnName("s3_role_arn").HasMaxLength(256);

        // CloudWatch config
        builder.Property(e => e.CwLogGroupName).HasColumnName("cw_log_group_name").HasMaxLength(256);
        builder.Property(e => e.CwRegion).HasColumnName("cw_region").HasMaxLength(50);
        builder.Property(e => e.CwRoleArn).HasColumnName("cw_role_arn").HasMaxLength(256);

        // SIEM config
        builder.Property(e => e.SiemWebhookUrl).HasColumnName("siem_webhook_url").HasMaxLength(1024);
        builder.Property(e => e.SiemAuthHeader).HasColumnName("siem_auth_header").HasMaxLength(512);
        builder.Property(e => e.SiemPayloadFormat).HasColumnName("siem_payload_format").HasMaxLength(20);

        // Envelope encryption columns (Requirements 12.5, 14.2) - coexist with legacy siem_auth_header
        builder.Property(e => e.SecretCiphertext).HasColumnName("secret_ciphertext").HasColumnType("bytea");
        builder.Property(e => e.SecretNonce).HasColumnName("secret_nonce").HasColumnType("bytea");
        builder.Property(e => e.SecretAuthTag).HasColumnName("secret_auth_tag").HasColumnType("bytea");
        builder.Property(e => e.DekWrapped).HasColumnName("dek_wrapped").HasColumnType("bytea");
        builder.Property(e => e.KekKeyId).HasColumnName("kek_key_id").HasColumnType("text");
        builder.Property(e => e.KekVersion).HasColumnName("kek_version");
        builder.Property(e => e.SecretMigrated).HasColumnName("secret_migrated").HasDefaultValue(false);

        builder.Property(e => e.IsActive).HasColumnName("is_active");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");

        builder.HasIndex(e => e.OrganizationId).HasDatabaseName("ix_export_destinations_org_id");
    }
}

public class RetentionPolicyConfiguration : IEntityTypeConfiguration<RetentionPolicy>
{
    public void Configure(EntityTypeBuilder<RetentionPolicy> builder)
    {
        builder.ToTable("retention_policies");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.OrganizationId).HasColumnName("organization_id");
        builder.Property(e => e.RetentionDays).HasColumnName("retention_days").HasDefaultValue(90);
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");

        builder.HasIndex(e => e.OrganizationId).IsUnique().HasDatabaseName("ix_retention_policies_org_id");
    }
}

public class AuditExportBatchConfiguration : IEntityTypeConfiguration<AuditExportBatch>
{
    public void Configure(EntityTypeBuilder<AuditExportBatch> builder)
    {
        builder.ToTable("audit_export_batches");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.DestinationId).HasColumnName("destination_id");
        builder.Property(e => e.Status).HasColumnName("status").HasMaxLength(20).HasDefaultValue("pending");
        builder.Property(e => e.EventCount).HasColumnName("event_count");
        builder.Property(e => e.RetryCount).HasColumnName("retry_count").HasDefaultValue(0);
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.DeliveredAt).HasColumnName("delivered_at");
        builder.Property(e => e.ErrorMessage).HasColumnName("error_message");
        builder.Property(e => e.NextRetryAt).HasColumnName("next_retry_at");

        builder.HasOne(e => e.Destination).WithMany().HasForeignKey(e => e.DestinationId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(e => e.DestinationId).HasDatabaseName("ix_audit_export_batches_destination_id");
        builder.HasIndex(e => e.Status).HasDatabaseName("ix_audit_export_batches_status");
    }
}
