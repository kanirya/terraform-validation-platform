using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class CostEstimateConfiguration : IEntityTypeConfiguration<CostEstimate>
{
    public void Configure(EntityTypeBuilder<CostEstimate> builder)
    {
        builder.ToTable("cost_estimates");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.RunId).HasColumnName("run_id");
        builder.Property(e => e.TotalMonthlyCost).HasColumnName("total_monthly_cost").HasPrecision(18, 2);
        builder.Property(e => e.PreviousMonthlyCost).HasColumnName("previous_monthly_cost").HasPrecision(18, 2);
        builder.Property(e => e.DeltaMonthlyCost).HasColumnName("delta_monthly_cost").HasPrecision(18, 2);
        builder.Property(e => e.Status).HasColumnName("status").HasMaxLength(20).HasDefaultValue("available");
        builder.Property(e => e.UnavailableReason).HasColumnName("unavailable_reason");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");

        builder.HasIndex(e => e.RunId).IsUnique().HasDatabaseName("ix_cost_estimates_run_id");
    }
}

public class ResourceCostItemConfiguration : IEntityTypeConfiguration<ResourceCostItem>
{
    public void Configure(EntityTypeBuilder<ResourceCostItem> builder)
    {
        builder.ToTable("resource_cost_items");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.CostEstimateId).HasColumnName("cost_estimate_id");
        builder.Property(e => e.Address).HasColumnName("address").HasMaxLength(512).IsRequired();
        builder.Property(e => e.ResourceType).HasColumnName("resource_type").HasMaxLength(128).IsRequired();
        builder.Property(e => e.MonthlyCost).HasColumnName("monthly_cost").HasPrecision(18, 2);
        builder.Property(e => e.PreviousCost).HasColumnName("previous_cost").HasPrecision(18, 2);
        builder.Property(e => e.DeltaType).HasColumnName("delta_type").HasMaxLength(20).IsRequired();

        builder.HasOne(e => e.CostEstimate).WithMany(c => c.Resources).HasForeignKey(e => e.CostEstimateId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(e => e.CostEstimateId).HasDatabaseName("ix_resource_cost_items_estimate_id");
    }
}
