using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

// DesignVersion is mapped in the dedicated DesignVersionConfiguration.cs file (which also wires the
// cascade delete from InfraDesign). This file maps DesignBranch alongside it.

public class DesignBranchConfiguration : IEntityTypeConfiguration<DesignBranch>
{
    public void Configure(EntityTypeBuilder<DesignBranch> builder)
    {
        builder.ToTable("design_branches");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.OrganizationId).HasColumnName("organization_id").IsRequired();
        builder.Property(x => x.DesignId).HasColumnName("design_id").IsRequired();
        builder.Property(x => x.Name).HasColumnName("name").HasMaxLength(256).IsRequired();
        builder.Property(x => x.SourceVersionId).HasColumnName("source_version_id").IsRequired();
        builder.Property(x => x.HeadVersionId).HasColumnName("head_version_id").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();

        builder.HasIndex(x => x.OrganizationId).HasDatabaseName("ix_design_branches_org_id");
        builder.HasIndex(x => x.DesignId).HasDatabaseName("ix_design_branches_design_id");

        // A Design's deletion cascades to its branches (AC 23.6). The branch/version
        // cross-references (source_version_id, head_version_id) are intentionally left without
        // FK constraints to avoid a cascade cycle between design_branches and design_versions.
        builder.HasOne<InfraDesign>()
            .WithMany()
            .HasForeignKey(x => x.DesignId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
