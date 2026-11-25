using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class RegistryModuleConfiguration : IEntityTypeConfiguration<RegistryModule>
{
    public void Configure(EntityTypeBuilder<RegistryModule> builder)
    {
        builder.ToTable("registry_modules");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.OrganizationId).HasColumnName("organization_id");
        builder.Property(e => e.Name).HasColumnName("name").HasMaxLength(128).IsRequired();
        builder.Property(e => e.Namespace).HasColumnName("namespace").HasMaxLength(128).IsRequired();
        builder.Property(e => e.Provider).HasColumnName("provider").HasMaxLength(64).IsRequired();
        builder.Property(e => e.Description).HasColumnName("description").HasMaxLength(512);
        builder.Property(e => e.SourceUrl).HasColumnName("source_url").HasMaxLength(1024);
        builder.Property(e => e.DownloadCount).HasColumnName("download_count").HasDefaultValue(0);
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");

        builder.HasIndex(e => new { e.OrganizationId, e.Namespace, e.Name, e.Provider })
            .IsUnique()
            .HasDatabaseName("ix_registry_modules_org_name");
    }
}

public class RegistryModuleVersionConfiguration : IEntityTypeConfiguration<RegistryModuleVersion>
{
    public void Configure(EntityTypeBuilder<RegistryModuleVersion> builder)
    {
        builder.ToTable("registry_module_versions");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.ModuleId).HasColumnName("module_id");
        builder.Property(e => e.Version).HasColumnName("version").HasMaxLength(50).IsRequired();
        builder.Property(e => e.ArchivePath).HasColumnName("archive_path").HasMaxLength(1024).IsRequired();
        builder.Property(e => e.ArchiveSize).HasColumnName("archive_size");
        builder.Property(e => e.Changelog).HasColumnName("changelog");
        builder.Property(e => e.Readme).HasColumnName("readme");
        builder.Property(e => e.DownloadCount).HasColumnName("download_count").HasDefaultValue(0);
        builder.Property(e => e.InputVariablesJson).HasColumnName("input_variables_json").HasColumnType("jsonb");
        builder.Property(e => e.OutputsJson).HasColumnName("outputs_json").HasColumnType("jsonb");
        builder.Property(e => e.RequiredProvidersJson).HasColumnName("required_providers_json").HasColumnType("jsonb");
        builder.Property(e => e.ResourceTypesJson).HasColumnName("resource_types_json").HasColumnType("jsonb");
        builder.Property(e => e.PublishedAt).HasColumnName("published_at");

        builder.HasOne(e => e.Module).WithMany(m => m.Versions).HasForeignKey(e => e.ModuleId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(e => new { e.ModuleId, e.Version })
            .IsUnique()
            .HasDatabaseName("ix_registry_module_versions_module_version");
    }
}
