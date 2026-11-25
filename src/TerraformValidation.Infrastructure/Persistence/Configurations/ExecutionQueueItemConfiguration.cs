using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class ExecutionQueueItemConfiguration : IEntityTypeConfiguration<ExecutionQueueItem>
{
    public void Configure(EntityTypeBuilder<ExecutionQueueItem> builder)
    {
        builder.ToTable("execution_queue");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.RunId).HasColumnName("run_id");
        builder.Property(e => e.Environment).HasColumnName("environment").HasMaxLength(20);
        builder.Property(e => e.EnqueuedAt).HasColumnName("enqueued_at");
        builder.Property(e => e.Status).HasColumnName("status").HasMaxLength(20);

        builder.HasIndex(e => e.RunId).IsUnique().HasDatabaseName("ix_execution_queue_run_id");
        builder.HasIndex(e => new { e.Status, e.EnqueuedAt })
            .HasDatabaseName("ix_execution_queue_status_enqueued_at");
    }
}
