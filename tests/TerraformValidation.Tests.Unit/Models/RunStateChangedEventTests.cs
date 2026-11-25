using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Models;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Tests.Unit.Models;

/// <summary>
/// Unit tests for the run state-change domain event enqueued by the orchestrator's transactional
/// outbox writes (Requirements 6.1, 6.2). These pin the dispatch key mapping consumers subscribe to
/// and the payload projection, including the guarantee that no plan JSON, logs, or credentials leak
/// into an outbox row.
/// </summary>
public class RunStateChangedEventTests
{
    private static Run NewRun() => new()
    {
        Id = Guid.NewGuid(),
        WorkspaceId = Guid.NewGuid(),
        CorrelationId = Guid.NewGuid(),
        Environment = EnvironmentName.Prod,
        Status = RunStatus.Running,
        CurrentStage = PipelineStage.Plan,
        ExecutionMode = ExecutionMode.PlanOnly,
        InitiatedBy = "user-1",
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow
    };

    [Theory]
    [InlineData(RunStatus.Queued, "run.queued")]
    [InlineData(RunStatus.Running, "run.started")]
    [InlineData(RunStatus.Success, "run.applied")]
    [InlineData(RunStatus.Failed, "run.failed")]
    [InlineData(RunStatus.TimedOut, "run.timed_out")]
    [InlineData(RunStatus.Cancelled, "run.cancelled")]
    [InlineData(RunStatus.PolicyFailed, "run.policy_failed")]
    [InlineData(RunStatus.PolicyOverrideRequired, "run.policy_override_required")]
    public void EventTypeFor_MapsEachRunStatus_ToItsDispatchKey(RunStatus status, string expected)
    {
        Assert.Equal(expected, RunStateChangedEvent.EventTypeFor(status));
    }

    [Fact]
    public void From_ProjectsRunMetadata_ForTheSuppliedTransition()
    {
        var run = NewRun();
        run.DurationMs = 4210;
        var occurredAt = new DateTime(2026, 3, 7, 9, 42, 11, DateTimeKind.Utc);

        var evt = RunStateChangedEvent.From(run, RunStatus.Success, PipelineStage.Complete, occurredAt);

        Assert.Equal(run.Id, evt.RunId);
        Assert.Equal(run.WorkspaceId, evt.WorkspaceId);
        Assert.Equal(run.CorrelationId, evt.CorrelationId);
        Assert.Equal("prod", evt.Environment);
        // The transition being committed wins over whatever the entity currently holds.
        Assert.Equal(nameof(RunStatus.Success), evt.Status);
        Assert.Equal(nameof(PipelineStage.Complete), evt.Stage);
        Assert.Equal("user-1", evt.InitiatedBy);
        Assert.Equal(4210, evt.DurationMs);
        Assert.Equal(occurredAt, evt.OccurredAt);
        Assert.Null(evt.ErrorCode);
        Assert.Null(evt.ErrorStage);
    }

    [Fact]
    public void From_CarriesErrorCodeAndStage_ForFailedTransitions()
    {
        var run = NewRun();
        run.Error = new ExecutionError("PIPELINE_HALTED", "Critical static analysis findings", "StaticAnalysis", null);

        var evt = RunStateChangedEvent.From(run, RunStatus.Failed, PipelineStage.StaticAnalysis, DateTime.UtcNow);

        Assert.Equal("PIPELINE_HALTED", evt.ErrorCode);
        Assert.Equal("StaticAnalysis", evt.ErrorStage);
    }

    [Fact]
    public void For_SerializesPayload_WithoutPlanJsonOrLogs()
    {
        var run = NewRun();
        run.PlanJson = "{\"secret_plan\":true}";
        run.ExecutionLogs = new List<ExecutionLogEntry>
        {
            new("plan", DateTime.UtcNow, "aws_secret_access_key=AKIAEXAMPLE", "info", run.CorrelationId)
        };

        var message = OutboxMessage.For(
            aggregateId: run.WorkspaceId!.Value,
            eventType: RunStateChangedEvent.EventTypeFor(RunStatus.Success),
            payload: RunStateChangedEvent.From(run, RunStatus.Success, PipelineStage.Complete, DateTime.UtcNow),
            correlationId: run.CorrelationId.ToString());

        // Aggregate id is the workspace so per-workspace ordering is preserved by the drainer.
        Assert.Equal(run.WorkspaceId!.Value, message.AggregateId);
        Assert.Equal("run.applied", message.EventType);
        Assert.DoesNotContain("secret_plan", message.Payload);
        Assert.DoesNotContain("AKIAEXAMPLE", message.Payload);
        Assert.Contains(run.Id.ToString(), message.Payload);
    }

    [Fact]
    public void From_UsesRunId_AsOrderingKeyFallback_WhenRunHasNoWorkspace()
    {
        var run = NewRun();
        run.WorkspaceId = null;

        var evt = RunStateChangedEvent.From(run, RunStatus.Queued, PipelineStage.Queued, DateTime.UtcNow);

        Assert.Null(evt.WorkspaceId);
        Assert.Equal(run.Id, evt.RunId);
    }
}
