using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class VcsConnectionConfiguration : IEntityTypeConfiguration<VcsConnection>
{
    public void Configure(EntityTypeBuilder<VcsConnection> builder)
    {
        builder.ToTable("vcs_connections");

        builder.HasKey(v => v.Id);
        builder.Property(v => v.Id).HasColumnName("id");

        builder.Property(v => v.WorkspaceId)
            .HasColumnName("workspace_id")
            .IsRequired();

        builder.Property(v => v.Provider)
            .HasColumnName("provider")
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(v => v.RepositoryUrl)
            .HasColumnName("repository_url")
            .IsRequired();

        builder.Property(v => v.Branch)
            .HasColumnName("branch")
            .HasMaxLength(200)
            .HasDefaultValue("main");

        builder.Property(v => v.TerraformDirectory)
            .HasColumnName("terraform_directory");

        builder.Property(v => v.TfvarsPath)
            .HasColumnName("tfvars_path");

        builder.Property(v => v.PersonalAccessToken)
            .HasColumnName("personal_access_token")
            .IsRequired();

        builder.Property(v => v.OrganizationName)
            .HasColumnName("organization_name")
            .HasMaxLength(200);

        builder.Property(v => v.ProjectName)
            .HasColumnName("project_name")
            .HasMaxLength(200);

        builder.Property(v => v.LastCommitSha)
            .HasColumnName("last_commit_sha")
            .HasMaxLength(40);

        builder.Property(v => v.LastSyncError)
            .HasColumnName("last_sync_error");

        builder.Property(v => v.LastSyncedAt)
            .HasColumnName("last_synced_at");

        builder.Property(v => v.CreatedAt)
            .HasColumnName("created_at");

        builder.Property(v => v.UpdatedAt)
            .HasColumnName("updated_at");

        // One-to-one relationship with WorkspaceEntity
        builder.HasOne(v => v.Workspace)
            .WithOne(w => w.VcsConnection)
            .HasForeignKey<VcsConnection>(v => v.WorkspaceId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(v => v.WorkspaceId)
            .IsUnique()
            .HasDatabaseName("ix_vcs_connections_workspace_id");
    }
}
