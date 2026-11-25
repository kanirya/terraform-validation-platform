using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class ComponentConfiguration : IEntityTypeConfiguration<Component>
{
    public void Configure(EntityTypeBuilder<Component> builder)
    {
        builder.ToTable("components");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.OrganizationId).HasColumnName("organization_id").IsRequired();
        builder.Property(x => x.SourceDesignId).HasColumnName("source_design_id");
        builder.Property(x => x.Name).HasColumnName("name").HasMaxLength(256).IsRequired();

        builder.Property(x => x.DefinitionJson)
            .HasColumnName("definition_json")
            .HasColumnType("jsonb")
            .HasDefaultValueSql("'{}'::jsonb");

        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired();

        builder.HasIndex(x => x.OrganizationId).HasDatabaseName("ix_components_org_id");

        builder.HasMany(x => x.Variants)
            .WithOne(x => x.Component)
            .HasForeignKey(x => x.ComponentId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class ComponentInstanceConfiguration : IEntityTypeConfiguration<ComponentInstance>
{
    public void Configure(EntityTypeBuilder<ComponentInstance> builder)
    {
        builder.ToTable("component_instances");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.OrganizationId).HasColumnName("organization_id").IsRequired();
        builder.Property(x => x.DesignId).HasColumnName("design_id").IsRequired();
        builder.Property(x => x.ComponentId).HasColumnName("component_id").IsRequired();
        builder.Property(x => x.LibraryVersionId).HasColumnName("library_version_id");

        builder.Property(x => x.OverridesJson)
            .HasColumnName("overrides_json")
            .HasColumnType("jsonb")
            .HasDefaultValueSql("'{}'::jsonb");

        builder.Property(x => x.SelectedVariant).HasColumnName("selected_variant").HasMaxLength(256);
        builder.Property(x => x.PositionX).HasColumnName("position_x").IsRequired();
        builder.Property(x => x.PositionY).HasColumnName("position_y").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired();

        builder.HasIndex(x => x.OrganizationId).HasDatabaseName("ix_component_instances_org_id");
        builder.HasIndex(x => x.DesignId).HasDatabaseName("ix_component_instances_design_id");
        builder.HasIndex(x => x.ComponentId).HasDatabaseName("ix_component_instances_component_id");

        // A Design's deletion cascades to the instances placed on it (AC 23.6).
        builder.HasOne<InfraDesign>()
            .WithMany()
            .HasForeignKey(x => x.DesignId)
            .OnDelete(DeleteBehavior.Cascade);

        // Removing the component definition removes its placed instances too.
        builder.HasOne<Component>()
            .WithMany()
            .HasForeignKey(x => x.ComponentId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class ComponentVariantConfiguration : IEntityTypeConfiguration<ComponentVariant>
{
    public void Configure(EntityTypeBuilder<ComponentVariant> builder)
    {
        builder.ToTable("component_variants");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.OrganizationId).HasColumnName("organization_id").IsRequired();
        builder.Property(x => x.ComponentId).HasColumnName("component_id").IsRequired();
        builder.Property(x => x.Name).HasColumnName("name").HasMaxLength(256).IsRequired();

        builder.Property(x => x.ConfigJson)
            .HasColumnName("config_json")
            .HasColumnType("jsonb")
            .HasDefaultValueSql("'{}'::jsonb");

        builder.HasIndex(x => x.OrganizationId).HasDatabaseName("ix_component_variants_org_id");
        builder.HasIndex(x => x.ComponentId).HasDatabaseName("ix_component_variants_component_id");
    }
}
