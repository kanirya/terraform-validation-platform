using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class PlanArtifactConfiguration : IEntityTypeConfiguration<PlanArtifact>
{
    // Converts the JsonDocument property to/from its raw JSON text. The column type remains "jsonb"
    // so production (Npgsql) persistence is unchanged — the same JSON is stored in the same jsonb
    // column. The explicit converter also lets providers that cannot natively map JsonDocument
    // (e.g. the EF Core in-memory provider used by tests) build the model successfully.
    private static readonly ValueConverter<JsonDocument?, string?> PlanJsonConverter = new(
        doc => doc == null ? null : doc.RootElement.GetRawText(),
        text => string.IsNullOrEmpty(text) ? null : JsonDocument.Parse(text, default));

    // JsonDocument is a mutable reference type, so EF needs an explicit comparer to snapshot/compare
    // values. Comparison and hashing are based on the serialized JSON text.
    private static readonly ValueComparer<JsonDocument?> PlanJsonComparer = new(
        (a, b) => (a == null && b == null) ||
                  (a != null && b != null && a.RootElement.GetRawText() == b.RootElement.GetRawText()),
        doc => doc == null ? 0 : doc.RootElement.GetRawText().GetHashCode(),
        doc => doc == null ? null : JsonDocument.Parse(doc.RootElement.GetRawText(), default));

    public void Configure(EntityTypeBuilder<PlanArtifact> builder)
    {
        builder.ToTable("plan_artifacts");

        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).HasColumnName("id");
        builder.Property(p => p.RunId).HasColumnName("run_id");
        builder.Property(p => p.StorageBackend).HasColumnName("storage_backend").HasMaxLength(20);
        builder.Property(p => p.S3Key).HasColumnName("s3_key").HasMaxLength(500);
        builder.Property(p => p.S3Bucket).HasColumnName("s3_bucket").HasMaxLength(200);

        var planJson = builder.Property(p => p.PlanJson)
            .HasColumnName("plan_json")
            .HasColumnType("jsonb")
            .HasConversion(PlanJsonConverter);
        planJson.Metadata.SetValueComparer(PlanJsonComparer);

        builder.Property(p => p.SizeBytes).HasColumnName("size_bytes");
        builder.Property(p => p.CreatedAt).HasColumnName("created_at");

        builder.HasIndex(p => p.RunId).IsUnique().HasDatabaseName("ix_plan_artifacts_run_id");
    }
}
