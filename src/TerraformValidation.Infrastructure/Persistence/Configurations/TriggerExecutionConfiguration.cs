using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class TriggerExecutionConfiguration : IEntityTypeConfiguration<TriggerExecution>
{
    public void Configure(EntityTypeBuilder<TriggerExecution> builder)
    {
        builder.ToTable("trigger_executions");
        builder.HasKey(te => te.Id);
        builder.Property(te => te.Id).HasColumnName("id");
        builder.Property(te => te.TriggerId).HasColumnName("trigger_id");
        builder.Property(te => te.SourceRunId).HasColumnName("source_run_id");
        builder.Property(te => te.DestinationRunId).HasColumnName("destination_run_id");
        builder.Property(te => te.TriggeredAt).HasColumnName("triggered_at");
        builder.Property(te => te.Status).HasColumnName("status").HasMaxLength(20);
        builder.HasIndex(te => te.TriggerId);
    }
}
