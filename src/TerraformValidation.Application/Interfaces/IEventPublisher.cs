using TerraformValidation.Application.DTOs;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Application.Interfaces;

public interface IEventPublisher
{
    Task PublishRunStatusAsync(Guid runId, PipelineStage stage, RunStatus status, CancellationToken ct = default);
    IAsyncEnumerable<RunStatusEvent> SubscribeAsync(Guid runId, CancellationToken ct = default);
}
