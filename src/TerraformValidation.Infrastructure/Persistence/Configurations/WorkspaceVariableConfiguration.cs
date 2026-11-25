using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class WorkspaceVariableConfiguration : IEntityTypeConfiguration<WorkspaceVariable>
{
    public void Configure(EntityTypeBuilder<WorkspaceVariable> builder)
    {
        builder.ToTable("workspace_variables");
        builder.HasKey(v => v.Id);
        builder.Property(v => v.Id).HasColumnName("id");
        builder.Property(v => v.WorkspaceId).HasColumnName("workspace_id").IsRequired();
        builder.Property(v => v.Key).HasColumnName("key").HasMaxLength(256).IsRequired();
        builder.Property(v => v.Value).HasColumnName("value").IsRequired();
        builder.Property(v => v.Description).HasColumnName("description");
        builder.Property(v => v.Category).HasColumnName("category").HasMaxLength(20).IsRequired();
        builder.Property(v => v.Sensitive).HasColumnName("sensitive");
        builder.Property(v => v.CreatedAt).HasColumnName("created_at");
        builder.Property(v => v.UpdatedAt).HasColumnName("updated_at");
        builder.HasIndex(v => new { v.WorkspaceId, v.Key }).IsUnique();
        // Index for listing all variables by workspace
        builder.HasIndex(v => v.WorkspaceId).HasDatabaseName("ix_workspace_variables_workspace_id");
    }
}
