using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class PolicyRuleConfiguration : IEntityTypeConfiguration<PolicyRule>
{
    public void Configure(EntityTypeBuilder<PolicyRule> builder)
    {
        builder.ToTable("policy_rules");

        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).HasColumnName("id");
        builder.Property(r => r.PolicySetId).HasColumnName("policy_set_id").IsRequired();
        builder.Property(r => r.Name).HasColumnName("name").HasMaxLength(256).IsRequired();
        builder.Property(r => r.Description).HasColumnName("description").HasMaxLength(1024);
        builder.Property(r => r.Severity).HasColumnName("severity").HasConversion<string>().HasMaxLength(20);
        builder.Property(r => r.ConditionType).HasColumnName("condition_type").HasMaxLength(50).IsRequired();
        builder.Property(r => r.ConditionParams).HasColumnName("condition_params").HasColumnType("jsonb");
        builder.Property(r => r.SortOrder).HasColumnName("sort_order");
    }
}
