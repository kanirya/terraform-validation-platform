using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class AccessAuditLogConfiguration : IEntityTypeConfiguration<AccessAuditLog>
{
    public void Configure(EntityTypeBuilder<AccessAuditLog> b)
    {
        b.ToTable("access_audit_logs"); b.HasKey(e => e.Id);
        b.Property(e => e.Id).HasColumnName("id");
        b.Property(e => e.OrganizationId).HasColumnName("organization_id");
        b.Property(e => e.Action).HasColumnName("action").HasMaxLength(50).IsRequired();
        b.Property(e => e.ActorId).HasColumnName("actor_id");
        b.Property(e => e.TargetUserId).HasColumnName("target_user_id");
        b.Property(e => e.TeamId).HasColumnName("team_id");
        b.Property(e => e.WorkspaceId).HasColumnName("workspace_id");
        b.Property(e => e.Details).HasColumnName("details");
        b.Property(e => e.Timestamp).HasColumnName("timestamp");

        b.HasIndex(e => new { e.OrganizationId, e.Timestamp }).IsDescending(false, true);
        b.HasIndex(e => e.ActorId);
        b.HasIndex(e => e.TargetUserId);

        b.HasOne(e => e.Organization).WithMany().HasForeignKey(e => e.OrganizationId);
        b.HasOne(e => e.Actor).WithMany().HasForeignKey(e => e.ActorId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne(e => e.TargetUser).WithMany().HasForeignKey(e => e.TargetUserId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne(e => e.Team).WithMany().HasForeignKey(e => e.TeamId).OnDelete(DeleteBehavior.SetNull);
        b.HasOne(e => e.Workspace).WithMany().HasForeignKey(e => e.WorkspaceId).OnDelete(DeleteBehavior.SetNull);
    }
}
