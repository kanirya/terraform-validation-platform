using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

/// <summary>
/// EF Core mapping for <see cref="DesignVersion"/> using the platform's snake_case
/// column convention. The snapshot is stored as jsonb so the full nodes+edges+canvas
/// state is preserved for high-fidelity restore. (Requirements 14.2–14.6, 23.2)
/// </summary>
public class DesignVersionConfiguration : IEntityTypeConfiguration<DesignVersion>
{
    public void Configure(EntityTypeBuilder<DesignVersion> builder)
    {
        builder.ToTable("design_versions");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id)
            .HasColumnName("id");

        builder.Property(x => x.OrganizationId)
            .HasColumnName("organization_id")
            .IsRequired();

        builder.Property(x => x.DesignId)
            .HasColumnName("design_id")
            .IsRequired();

        builder.Property(x => x.BranchId)
            .HasColumnName("branch_id");

        builder.Property(x => x.Label)
            .HasColumnName("label")
            .HasMaxLength(256);

        builder.Property(x => x.IsAutosave)
            .HasColumnName("is_autosave")
            .HasDefaultValue(false);

        builder.Property(x => x.SnapshotJson)
            .HasColumnName("snapshot_json")
            .HasColumnType("jsonb")
            .HasDefaultValueSql("'{}'::jsonb");

        builder.Property(x => x.CreatedBy)
            .HasColumnName("created_by")
            .IsRequired();

        builder.Property(x => x.CreatedAt)
            .HasColumnName("created_at")
            .IsRequired();

        builder.HasIndex(x => x.OrganizationId)
            .HasDatabaseName("ix_design_versions_org_id");

        // Reverse-chronological history reads are keyed by design and ordered by
        // capture time; a composite index keeps that access path efficient. (AC 14.4)
        builder.HasIndex(x => new { x.DesignId, x.CreatedAt })
            .HasDatabaseName("ix_design_versions_design_id_created_at");

        builder.HasIndex(x => x.BranchId)
            .HasDatabaseName("ix_design_versions_branch_id");

        // A Design's deletion cascades to its versions in one transaction (AC 23.6). The branch
        // cross-reference (branch_id) is intentionally left without an FK constraint to avoid a
        // cascade cycle between design_versions and design_branches.
        builder.HasOne<InfraDesign>()
            .WithMany()
            .HasForeignKey(x => x.DesignId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
