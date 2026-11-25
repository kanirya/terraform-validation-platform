using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class CacheEntryConfiguration : IEntityTypeConfiguration<CacheEntry>
{
    public void Configure(EntityTypeBuilder<CacheEntry> builder)
    {
        builder.ToTable("cache_entries");

        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).HasColumnName("id");
        builder.Property(c => c.CacheKey).HasColumnName("cache_key").HasMaxLength(500);
        builder.Property(c => c.RunId).HasColumnName("run_id");
        builder.Property(c => c.ReportId).HasColumnName("report_id");
        builder.Property(c => c.ArtifactRef).HasColumnName("artifact_ref").HasColumnType("jsonb");
        builder.Property(c => c.CachedAt).HasColumnName("cached_at");
        builder.Property(c => c.ExpiresAt).HasColumnName("expires_at");
        builder.Property(c => c.HitCount).HasColumnName("hit_count");

        builder.HasIndex(c => c.CacheKey).IsUnique().HasDatabaseName("ix_cache_entries_cache_key");
    }
}
