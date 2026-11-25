using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class PolicyRuleResultConfiguration : IEntityTypeConfiguration<PolicyRuleResult>
{
    public void Configure(EntityTypeBuilder<PolicyRuleResult> builder)
    {
        builder.ToTable("policy_rule_results");

        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).HasColumnName("id");
        builder.Property(r => r.PolicyEvaluationId).HasColumnName("policy_evaluation_id").IsRequired();
        builder.Property(r => r.PolicyRuleId).HasColumnName("policy_rule_id");
        builder.Property(r => r.PolicySetId).HasColumnName("policy_set_id");
        builder.Property(r => r.PolicySetName).HasColumnName("policy_set_name").HasMaxLength(256).IsRequired();
        builder.Property(r => r.RuleName).HasColumnName("rule_name").HasMaxLength(256).IsRequired();
        builder.Property(r => r.ConditionType).HasColumnName("condition_type").HasMaxLength(50).IsRequired();
        builder.Property(r => r.Severity).HasColumnName("severity").HasMaxLength(20).IsRequired();
        builder.Property(r => r.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
        builder.Property(r => r.ViolationDetails).HasColumnName("violation_details").HasColumnType("jsonb");
    }
}
