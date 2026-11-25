using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Models;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class RunConfiguration : IEntityTypeConfiguration<Run>
{
    public void Configure(EntityTypeBuilder<Run> builder)
    {
        builder.ToTable("runs");

        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).HasColumnName("id");
        builder.Property(r => r.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(r => r.CorrelationId).HasColumnName("correlation_id");

        builder.Property(r => r.Environment)
            .HasColumnName("environment")
            .HasConversion(
                e => e.Value,
                v => EnvironmentName.Parse(v))
            .HasMaxLength(20);

        builder.Property(r => r.Status)
            .HasColumnName("status")
            .HasConversion<string>()
            .HasMaxLength(20);

        builder.Property(r => r.CurrentStage)
            .HasColumnName("current_stage")
            .HasConversion<string>()
            .HasMaxLength(30);

        builder.Property(r => r.ExecutionMode)
            .HasColumnName("execution_mode")
            .HasConversion<string>()
            .HasMaxLength(20);

        builder.Property(r => r.TerraformVersion).HasColumnName("terraform_version").HasMaxLength(20);
        builder.Property(r => r.InitiatedBy).HasColumnName("initiated_by").HasMaxLength(200);
        builder.Property(r => r.CreatedAt).HasColumnName("created_at");
        builder.Property(r => r.UpdatedAt).HasColumnName("updated_at");
        builder.Property(r => r.CompletedAt).HasColumnName("completed_at");
        builder.Property(r => r.DurationMs).HasColumnName("duration_ms");

        // JSONB columns
        builder.Property(r => r.SourceRef)
            .HasColumnName("source_ref")
            .HasColumnType("jsonb")
            .HasConversion(
                v => v == null ? null : JsonSerializer.Serialize(v, JsonSerializerOptions.Default),
                v => v == null ? null : JsonSerializer.Deserialize<SourceReference>(v, JsonSerializerOptions.Default));

        builder.Property(r => r.Error)
            .HasColumnName("error")
            .HasColumnType("jsonb")
            .HasConversion(
                v => v == null ? null : JsonSerializer.Serialize(v, JsonSerializerOptions.Default),
                v => v == null ? null : JsonSerializer.Deserialize<ExecutionError>(v, JsonSerializerOptions.Default));

        builder.Property(r => r.ProviderVersions)
            .HasColumnName("provider_versions")
            .HasColumnType("jsonb")
            .HasConversion(
                v => v == null ? null : JsonSerializer.Serialize(v, JsonSerializerOptions.Default),
                v => v == null ? null : JsonSerializer.Deserialize<Dictionary<string, string>>(v, JsonSerializerOptions.Default));

        builder.Property(r => r.PlanJson)
            .HasColumnName("plan_json")
            .HasColumnType("text");

        builder.Property(r => r.ExecutionLogs)
            .HasColumnName("execution_logs")
            .HasColumnType("jsonb")
            .HasConversion(
                v => v == null ? null : JsonSerializer.Serialize(v, JsonSerializerOptions.Default),
                v => v == null ? null : JsonSerializer.Deserialize<List<ExecutionLogEntry>>(v, JsonSerializerOptions.Default));

        builder.Property(r => r.ApplyStatus).HasColumnName("apply_status").HasMaxLength(20);
        builder.Property(r => r.ApplyOutput).HasColumnName("apply_output").HasColumnType("text");
        builder.Property(r => r.ApplyError).HasColumnName("apply_error").HasColumnType("text");
        builder.Property(r => r.ApplyStartedAt).HasColumnName("apply_started_at");
        builder.Property(r => r.ApplyCompletedAt).HasColumnName("apply_completed_at");

        builder.Property(r => r.Version).IsRowVersion();

        // Indexes
        builder.HasIndex(r => r.Environment).HasDatabaseName("ix_runs_environment");
        builder.HasIndex(r => r.Status).HasDatabaseName("ix_runs_status");
        builder.HasIndex(r => r.CreatedAt).IsDescending().HasDatabaseName("ix_runs_created_at");
        builder.HasIndex(r => r.InitiatedBy).HasDatabaseName("ix_runs_initiated_by");
        builder.HasIndex(r => new { r.Environment, r.Status, r.CreatedAt })
            .HasDatabaseName("ix_runs_environment_status_created_at");
        // Composite index for status-filtered queries with time ordering
        builder.HasIndex(r => new { r.Status, r.CreatedAt })
            .IsDescending(false, true)
            .HasDatabaseName("ix_runs_status_created_at");

        // Navigation
        builder.HasOne(r => r.PlanArtifact)
            .WithOne(p => p.Run)
            .HasForeignKey<PlanArtifact>(p => p.RunId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(r => r.Report)
            .WithOne(rp => rp.Run)
            .HasForeignKey<Report>(rp => rp.RunId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
