using TerraformValidation.Domain.Models;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Domain.Entities;

public class Run
{
    public Guid Id { get; set; }
    public Guid? WorkspaceId { get; set; }
    public Guid CorrelationId { get; set; }
    public EnvironmentName Environment { get; set; } = null!;
    public RunStatus Status { get; set; } = RunStatus.Queued;
    public PipelineStage CurrentStage { get; set; } = PipelineStage.Queued;
    public ExecutionMode ExecutionMode { get; set; } = ExecutionMode.PlanOnly;
    public string? TerraformVersion { get; set; }
    public Dictionary<string, string>? ProviderVersions { get; set; }
    public SourceReference? SourceRef { get; set; }
    public string InitiatedBy { get; set; } = null!;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public int? DurationMs { get; set; }
    public ExecutionError? Error { get; set; }

    // Plan output data
    public string? PlanJson { get; set; }
    public List<ExecutionLogEntry>? ExecutionLogs { get; set; }

    // Apply data
    public string? ApplyStatus { get; set; } // "pending", "running", "success", "failed"
    public string? ApplyOutput { get; set; }
    public string? ApplyError { get; set; }
    public DateTime? ApplyStartedAt { get; set; }
    public DateTime? ApplyCompletedAt { get; set; }

    public uint Version { get; set; } // Optimistic concurrency token

    // Navigation properties
    public PlanArtifact? PlanArtifact { get; set; }
    public Report? Report { get; set; }
}
