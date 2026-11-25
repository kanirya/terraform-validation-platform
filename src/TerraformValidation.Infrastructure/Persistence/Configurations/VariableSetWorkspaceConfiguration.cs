using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class VariableSetWorkspaceConfiguration : IEntityTypeConfiguration<VariableSetWorkspace>
{
    public void Configure(EntityTypeBuilder<VariableSetWorkspace> builder)
    {
        builder.ToTable("variable_set_workspaces");
        builder.HasKey(vsw => new { vsw.VariableSetId, vsw.WorkspaceId });
        builder.Property(vsw => vsw.VariableSetId).HasColumnName("variable_set_id");
        builder.Property(vsw => vsw.WorkspaceId).HasColumnName("workspace_id");
    }
}
