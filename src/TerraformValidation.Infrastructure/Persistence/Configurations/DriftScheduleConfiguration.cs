using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class DriftScheduleConfiguration : IEntityTypeConfiguration<DriftSchedule>
{
    public void Configure(EntityTypeBuilder<DriftSchedule> builder)
    {
        builder.ToTable("drift_schedules");
        builder.HasKey(ds => ds.WorkspaceId);
        builder.Property(ds => ds.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(ds => ds.Enabled).HasColumnName("enabled").HasDefaultValue(false);
        builder.Property(ds => ds.IntervalHours).HasColumnName("interval_hours").HasDefaultValue(24);
        builder.Property(ds => ds.LastRunAt).HasColumnName("last_run_at");
        builder.Property(ds => ds.NextRunAt).HasColumnName("next_run_at");
    }
}
