using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class WorkspaceEntityConfiguration : IEntityTypeConfiguration<WorkspaceEntity>
{
    public void Configure(EntityTypeBuilder<WorkspaceEntity> builder)
    {
        builder.ToTable("workspaces");

        builder.HasKey(w => w.Id);
        builder.Property(w => w.Id).HasColumnName("id");

        builder.Property(w => w.Name)
            .HasColumnName("name")
            .HasMaxLength(128)
            .IsRequired();

        builder.Property(w => w.TerraformDirectoryPath)
            .HasColumnName("terraform_directory_path")
            .HasMaxLength(1024)
            .IsRequired();

        builder.Property(w => w.TfvarsFilePath)
            .HasColumnName("tfvars_file_path")
            .HasMaxLength(1024)
            .IsRequired();

        builder.Property(w => w.EnvironmentName)
            .HasColumnName("environment_name")
            .HasMaxLength(64)
            .IsRequired();

        builder.Property(w => w.SourceType)
            .HasColumnName("source_type")
            .HasMaxLength(20)
            .HasDefaultValue("local");

        builder.Property(w => w.OrganizationId).HasColumnName("organization_id");
        builder.Property(w => w.TeamId).HasColumnName("team_id");

        builder.Property(w => w.EnvironmentTier)
            .HasColumnName("environment_tier")
            .HasMaxLength(20)
            .HasDefaultValue("development");

        builder.Property(w => w.PromotionTargetWorkspaceId)
            .HasColumnName("promotion_target_workspace_id");

        builder.Property(w => w.IsLocked).HasColumnName("is_locked").HasDefaultValue(false);
        builder.Property(w => w.LockedBy).HasColumnName("locked_by").HasMaxLength(40);
        builder.Property(w => w.LockedAt).HasColumnName("locked_at");

        builder.Property(w => w.IsArchived).HasColumnName("is_archived").HasDefaultValue(false);
        builder.Property(w => w.ArchivedAt).HasColumnName("archived_at");
        builder.Property(w => w.ArchivalNotifiedAt).HasColumnName("archival_notified_at");

        builder.Property(w => w.CreatedAt).HasColumnName("created_at");
        builder.Property(w => w.UpdatedAt).HasColumnName("updated_at");

        builder.Property(w => w.Tags)
            .HasColumnName("tags")
            .HasColumnType("jsonb")
            .HasDefaultValueSql("'[]'::jsonb");

        // Unique index on Name
        builder.HasIndex(w => w.Name)
            .IsUnique()
            .HasDatabaseName("ix_workspaces_name");
    }
}
