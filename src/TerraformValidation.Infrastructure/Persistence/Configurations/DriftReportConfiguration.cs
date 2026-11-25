using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class DriftReportConfiguration : IEntityTypeConfiguration<DriftReport>
{
    public void Configure(EntityTypeBuilder<DriftReport> builder)
    {
        builder.ToTable("drift_reports");
        builder.HasKey(dr => dr.Id);
        builder.Property(dr => dr.Id).HasColumnName("id");
        builder.Property(dr => dr.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(dr => dr.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
        builder.Property(dr => dr.TotalResources).HasColumnName("total_resources");
        builder.Property(dr => dr.DriftCount).HasColumnName("drift_count");
        builder.Property(dr => dr.DriftedResourcesJson).HasColumnName("drifted_resources").HasColumnType("jsonb");
        builder.Property(dr => dr.DetectedAt).HasColumnName("detected_at");
        builder.Property(dr => dr.ErrorMessage).HasColumnName("error_message");
        builder.HasIndex(dr => dr.WorkspaceId);
    }
}
