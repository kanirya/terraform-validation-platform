using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class PolicySetConfiguration : IEntityTypeConfiguration<PolicySet>
{
    public void Configure(EntityTypeBuilder<PolicySet> builder)
    {
        builder.ToTable("policy_sets");

        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).HasColumnName("id");
        builder.Property(p => p.OrganizationId).HasColumnName("organization_id").IsRequired();
        builder.Property(p => p.Name).HasColumnName("name").HasMaxLength(256).IsRequired();
        builder.Property(p => p.Description).HasColumnName("description").HasMaxLength(1024);
        builder.Property(p => p.IsEnabled).HasColumnName("is_enabled").HasDefaultValue(true);
        builder.Property(p => p.ScopeType).HasColumnName("scope_type").HasConversion<string>().HasMaxLength(20);
        builder.Property(p => p.CreatedAt).HasColumnName("created_at");
        builder.Property(p => p.UpdatedAt).HasColumnName("updated_at");

        builder.HasMany(p => p.Rules)
            .WithOne(r => r.PolicySet)
            .HasForeignKey(r => r.PolicySetId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(p => p.WorkspaceAssignments)
            .WithOne(w => w.PolicySet)
            .HasForeignKey(w => w.PolicySetId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(p => new { p.OrganizationId, p.Name }).IsUnique();
    }
}
