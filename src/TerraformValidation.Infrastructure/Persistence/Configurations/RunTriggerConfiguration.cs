using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class RunTriggerConfiguration : IEntityTypeConfiguration<RunTrigger>
{
    public void Configure(EntityTypeBuilder<RunTrigger> builder)
    {
        builder.ToTable("run_triggers");
        builder.HasKey(rt => rt.Id);
        builder.Property(rt => rt.Id).HasColumnName("id");
        builder.Property(rt => rt.SourceWorkspaceId).HasColumnName("source_workspace_id");
        builder.Property(rt => rt.DestinationWorkspaceId).HasColumnName("destination_workspace_id");
        builder.Property(rt => rt.OrganizationId).HasColumnName("organization_id");
        builder.Property(rt => rt.CreatedBy).HasColumnName("created_by").HasMaxLength(200);
        builder.Property(rt => rt.CreatedAt).HasColumnName("created_at");
        builder.HasIndex(rt => new { rt.SourceWorkspaceId, rt.DestinationWorkspaceId }).IsUnique();
        builder.HasIndex(rt => rt.SourceWorkspaceId);
        builder.HasIndex(rt => rt.DestinationWorkspaceId);
    }
}
