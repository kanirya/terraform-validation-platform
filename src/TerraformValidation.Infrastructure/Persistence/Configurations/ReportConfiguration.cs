using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Models;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class ReportConfiguration : IEntityTypeConfiguration<Report>
{
    public void Configure(EntityTypeBuilder<Report> builder)
    {
        builder.ToTable("reports");

        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).HasColumnName("id");
        builder.Property(r => r.RunId).HasColumnName("run_id");
        builder.Property(r => r.MarkdownContent).HasColumnName("markdown_content");
        builder.Property(r => r.CreatedAt).HasColumnName("created_at");

        builder.HasIndex(r => r.RunId).IsUnique().HasDatabaseName("ix_reports_run_id");

        // JSONB columns
        builder.Property(r => r.PlanSummary)
            .HasColumnName("plan_summary")
            .HasColumnType("jsonb")
            .HasConversion(
                v => v == null ? null : JsonSerializer.Serialize(v, JsonSerializerOptions.Default),
                v => v == null ? null : JsonSerializer.Deserialize<PlanSummary>(v, JsonSerializerOptions.Default));

        builder.Property(r => r.RiskClassifications)
            .HasColumnName("risk_classifications")
            .HasColumnType("jsonb")
            .HasConversion(
                v => v == null ? null : JsonSerializer.Serialize(v, JsonSerializerOptions.Default),
                v => v == null ? null : JsonSerializer.Deserialize<List<RiskClassification>>(v, JsonSerializerOptions.Default));

        builder.Property(r => r.PolicyViolations)
            .HasColumnName("policy_violations")
            .HasColumnType("jsonb")
            .HasConversion(
                v => v == null ? null : JsonSerializer.Serialize(v, JsonSerializerOptions.Default),
                v => v == null ? null : JsonSerializer.Deserialize<List<PolicyViolationData>>(v, JsonSerializerOptions.Default));

        builder.Property(r => r.CostEstimation)
            .HasColumnName("cost_estimation")
            .HasColumnType("jsonb")
            .HasConversion(
                v => v == null ? null : JsonSerializer.Serialize(v, JsonSerializerOptions.Default),
                v => v == null ? null : JsonSerializer.Deserialize<CostEstimateData>(v, JsonSerializerOptions.Default));

        builder.Property(r => r.StaticAnalysis)
            .HasColumnName("static_analysis")
            .HasColumnType("jsonb")
            .HasConversion(
                v => JsonSerializer.Serialize(v, JsonSerializerOptions.Default),
                v => JsonSerializer.Deserialize<StaticAnalysisData>(v, JsonSerializerOptions.Default)!);

        builder.Property(r => r.ExecutionLogs)
            .HasColumnName("execution_logs")
            .HasColumnType("jsonb")
            .HasConversion(
                v => JsonSerializer.Serialize(v, JsonSerializerOptions.Default),
                v => JsonSerializer.Deserialize<List<ExecutionLogEntry>>(v, JsonSerializerOptions.Default)!);
    }
}
