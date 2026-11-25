using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class PolicyEvaluationConfiguration : IEntityTypeConfiguration<PolicyEvaluation>
{
    public void Configure(EntityTypeBuilder<PolicyEvaluation> builder)
    {
        builder.ToTable("policy_evaluations");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.RunId).HasColumnName("run_id").IsRequired();
        builder.Property(e => e.OverallStatus).HasColumnName("overall_status").HasMaxLength(50).IsRequired();
        builder.Property(e => e.EvaluatedAt).HasColumnName("evaluated_at");
        builder.Property(e => e.OverrideBy).HasColumnName("override_by").HasMaxLength(200);
        builder.Property(e => e.OverrideAt).HasColumnName("override_at");

        builder.HasMany(e => e.RuleResults)
            .WithOne(r => r.PolicyEvaluation)
            .HasForeignKey(r => r.PolicyEvaluationId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(e => e.RunId);
    }
}
