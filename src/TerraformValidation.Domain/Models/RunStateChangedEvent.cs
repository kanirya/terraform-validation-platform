using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Domain.Models;

/// <summary>
/// Payload of a run state-change domain event published through the transactional outbox
/// (Requirements 6.1, 6.2). One record is enqueued in the same transaction as the run row update
/// that produced it, so consumers observe the event if and only if the state change committed.
///
/// <para>
/// The payload intentionally carries only run metadata — never plan JSON, execution logs, or
/// credentials — so outbox rows stay small and free of sensitive material.
/// </para>
/// </summary>
public sealed record RunStateChangedEvent(
    Guid RunId,
    Guid? WorkspaceId,
    Guid CorrelationId,
    string Environment,
    string Status,
    string Stage,
    string ExecutionMode,
    string InitiatedBy,
    int? DurationMs,
    string? ErrorCode,
    string? ErrorStage,
    DateTime OccurredAt)
{
    /// <summary>
    /// Projects the current state of <paramref name="run"/> into an event payload.
    /// </summary>
    public static RunStateChangedEvent From(Run run, RunStatus status, PipelineStage stage, DateTime occurredAt)
    {
        ArgumentNullException.ThrowIfNull(run);

        return new RunStateChangedEvent(
            RunId: run.Id,
            WorkspaceId: run.WorkspaceId,
            CorrelationId: run.CorrelationId,
            Environment: run.Environment?.ToString() ?? string.Empty,
            Status: status.ToString(),
            Stage: stage.ToString(),
            ExecutionMode: run.ExecutionMode.ToString(),
            InitiatedBy: run.InitiatedBy,
            DurationMs: run.DurationMs,
            ErrorCode: run.Error?.Code,
            ErrorStage: run.Error?.Stage,
            OccurredAt: occurredAt);
    }

    /// <summary>
    /// Maps a <see cref="RunStatus"/> to its outbox <c>event_type</c> dispatch key. Terminal
    /// success maps to <c>run.applied</c> per the design's transactional write pattern.
    /// </summary>
    public static string EventTypeFor(RunStatus status) => status switch
    {
        RunStatus.Queued => "run.queued",
        RunStatus.Running => "run.started",
        RunStatus.Success => "run.applied",
        RunStatus.Failed => "run.failed",
        RunStatus.TimedOut => "run.timed_out",
        RunStatus.Cancelled => "run.cancelled",
        RunStatus.PolicyFailed => "run.policy_failed",
        RunStatus.PolicyOverrideRequired => "run.policy_override_required",
        _ => "run.state_changed"
    };
}
