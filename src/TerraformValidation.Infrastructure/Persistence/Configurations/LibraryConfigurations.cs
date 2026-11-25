using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class LibraryConfiguration : IEntityTypeConfiguration<Library>
{
    public void Configure(EntityTypeBuilder<Library> builder)
    {
        builder.ToTable("libraries");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.OrganizationId).HasColumnName("organization_id").IsRequired();

        builder.Property(x => x.Scope)
            .HasColumnName("scope")
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(x => x.TeamId).HasColumnName("team_id");
        builder.Property(x => x.Name).HasColumnName("name").HasMaxLength(256).IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired();

        builder.HasIndex(x => x.OrganizationId).HasDatabaseName("ix_libraries_org_id");

        builder.HasMany(x => x.Versions)
            .WithOne(x => x.Library)
            .HasForeignKey(x => x.LibraryId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class LibraryVersionConfiguration : IEntityTypeConfiguration<LibraryVersion>
{
    public void Configure(EntityTypeBuilder<LibraryVersion> builder)
    {
        builder.ToTable("library_versions");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.OrganizationId).HasColumnName("organization_id").IsRequired();
        builder.Property(x => x.LibraryId).HasColumnName("library_id").IsRequired();
        builder.Property(x => x.ComponentId).HasColumnName("component_id").IsRequired();
        builder.Property(x => x.SemVer).HasColumnName("sem_ver").HasMaxLength(64).IsRequired();

        builder.Property(x => x.SnapshotJson)
            .HasColumnName("snapshot_json")
            .HasColumnType("jsonb")
            .HasDefaultValueSql("'{}'::jsonb");

        builder.Property(x => x.PublishedAt).HasColumnName("published_at").IsRequired();
        builder.Property(x => x.PublishedBy).HasColumnName("published_by").IsRequired();

        builder.HasIndex(x => x.OrganizationId).HasDatabaseName("ix_library_versions_org_id");
        builder.HasIndex(x => x.LibraryId).HasDatabaseName("ix_library_versions_library_id");
        builder.HasIndex(x => new { x.LibraryId, x.SemVer })
            .IsUnique()
            .HasDatabaseName("ux_library_versions_library_semver");
    }
}
