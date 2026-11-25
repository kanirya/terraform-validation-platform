using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class PolicySetWorkspaceConfiguration : IEntityTypeConfiguration<PolicySetWorkspace>
{
    public void Configure(EntityTypeBuilder<PolicySetWorkspace> builder)
    {
        builder.ToTable("policy_set_workspaces");

        builder.HasKey(pw => new { pw.PolicySetId, pw.WorkspaceId });
        builder.Property(pw => pw.PolicySetId).HasColumnName("policy_set_id");
        builder.Property(pw => pw.WorkspaceId).HasColumnName("workspace_id");
    }
}
