using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class PluginInstallationConfiguration : IEntityTypeConfiguration<PluginInstallation>
{
    public void Configure(EntityTypeBuilder<PluginInstallation> builder)
    {
        builder.ToTable("plugin_installations");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.OrganizationId).HasColumnName("organization_id").IsRequired();
        builder.Property(x => x.MarketplaceId).HasColumnName("marketplace_id").HasMaxLength(256).IsRequired();
        builder.Property(x => x.Name).HasColumnName("name").HasMaxLength(256).IsRequired();

        builder.Property(x => x.GrantedCapabilitiesJson)
            .HasColumnName("granted_capabilities_json")
            .HasColumnType("jsonb")
            .HasDefaultValueSql("'[]'::jsonb");

        builder.Property(x => x.InstalledAt).HasColumnName("installed_at").IsRequired();

        builder.HasIndex(x => x.OrganizationId).HasDatabaseName("ix_plugin_installations_org_id");
        // A plugin is installed at most once per organization.
        builder.HasIndex(x => new { x.OrganizationId, x.MarketplaceId })
            .IsUnique()
            .HasDatabaseName("ux_plugin_installations_org_marketplace");
    }
}

public class PlanQuotaConfiguration : IEntityTypeConfiguration<PlanQuota>
{
    public void Configure(EntityTypeBuilder<PlanQuota> builder)
    {
        builder.ToTable("plan_quotas");

        // One quota row per organization; the organization id is the natural key.
        builder.HasKey(x => x.OrganizationId);

        builder.Property(x => x.OrganizationId).HasColumnName("organization_id");
        builder.Property(x => x.MaxDesigns).HasColumnName("max_designs");
        builder.Property(x => x.MaxCollaboratorsPerDesign).HasColumnName("max_collaborators_per_design");
        builder.Property(x => x.MaxPlugins).HasColumnName("max_plugins");
        builder.Property(x => x.MaxLibraryVersions).HasColumnName("max_library_versions");
        builder.Property(x => x.MaxNodesPerDesign).HasColumnName("max_nodes_per_design");
    }
}
