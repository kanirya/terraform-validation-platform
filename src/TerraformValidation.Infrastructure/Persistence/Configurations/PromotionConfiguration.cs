using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class PromotionConfiguration : IEntityTypeConfiguration<Promotion>
{
    public void Configure(EntityTypeBuilder<Promotion> builder)
    {
        builder.ToTable("promotions");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.SourceRunId).HasColumnName("source_run_id");
        builder.Property(e => e.TargetRunId).HasColumnName("target_run_id");
        builder.Property(e => e.SourceWorkspaceId).HasColumnName("source_workspace_id");
        builder.Property(e => e.TargetWorkspaceId).HasColumnName("target_workspace_id");
        builder.Property(e => e.SourceEnvironment).HasColumnName("source_environment").HasMaxLength(50).IsRequired();
        builder.Property(e => e.TargetEnvironment).HasColumnName("target_environment").HasMaxLength(50).IsRequired();
        builder.Property(e => e.Status).HasColumnName("status").HasMaxLength(20).HasDefaultValue("pending");
        builder.Property(e => e.InitiatedBy).HasColumnName("initiated_by");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");

        builder.HasIndex(e => e.SourceWorkspaceId).HasDatabaseName("ix_promotions_source_workspace");
        builder.HasIndex(e => e.TargetWorkspaceId).HasDatabaseName("ix_promotions_target_workspace");
    }
}

public class PromotionApprovalConfiguration : IEntityTypeConfiguration<PromotionApproval>
{
    public void Configure(EntityTypeBuilder<PromotionApproval> builder)
    {
        builder.ToTable("promotion_approvals");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.PromotionId).HasColumnName("promotion_id");
        builder.Property(e => e.ReviewerId).HasColumnName("reviewer_id");
        builder.Property(e => e.Decision).HasColumnName("decision").HasMaxLength(20).IsRequired();
        builder.Property(e => e.Reason).HasColumnName("reason").HasMaxLength(512);
        builder.Property(e => e.Timestamp).HasColumnName("timestamp");

        builder.HasOne(e => e.Promotion).WithMany(p => p.Approvals).HasForeignKey(e => e.PromotionId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(e => e.PromotionId).HasDatabaseName("ix_promotion_approvals_promotion_id");
    }
}

public class EnvironmentConfigConfiguration : IEntityTypeConfiguration<EnvironmentConfig>
{
    public void Configure(EntityTypeBuilder<EnvironmentConfig> builder)
    {
        builder.ToTable("environment_configs");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.OrganizationId).HasColumnName("organization_id");
        builder.Property(e => e.DevAutoCleanupDays).HasColumnName("dev_auto_cleanup_days").HasDefaultValue(30);
        builder.Property(e => e.StagingRequiredApprovers).HasColumnName("staging_required_approvers").HasDefaultValue(1);
        builder.Property(e => e.ProductionRequiredApprovers).HasColumnName("production_required_approvers").HasDefaultValue(2);
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");

        builder.HasIndex(e => e.OrganizationId).IsUnique().HasDatabaseName("ix_environment_configs_org_id");
    }
}

public class EnvironmentVariableOverrideConfiguration : IEntityTypeConfiguration<EnvironmentVariableOverride>
{
    public void Configure(EntityTypeBuilder<EnvironmentVariableOverride> builder)
    {
        builder.ToTable("environment_variable_overrides");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.WorkspaceVariableId).HasColumnName("workspace_variable_id");
        builder.Property(e => e.EnvironmentTier).HasColumnName("environment_tier").HasMaxLength(50).IsRequired();
        builder.Property(e => e.Value).HasColumnName("value").IsRequired();
        builder.Property(e => e.IsSensitive).HasColumnName("is_sensitive").HasDefaultValue(false);
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");

        builder.HasOne(e => e.WorkspaceVariable).WithMany().HasForeignKey(e => e.WorkspaceVariableId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(e => e.WorkspaceVariableId).HasDatabaseName("ix_env_var_overrides_variable_id");
    }
}
