using TerraformValidation.Application.DTOs;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Application.Interfaces;

public interface IQueueManager
{
    Task<QueuePosition> EnqueueAsync(QueuedExecution request, CancellationToken ct = default);
    Task<QueuedExecution?> DequeueAsync(CancellationToken ct = default);

    /// <summary>Puts a dequeued job back at the head of the queue (it keeps its FIFO position).</summary>
    Task RequeueAtHeadAsync(QueuedExecution request, CancellationToken ct = default);

    Task<QueueStatus> GetQueueStatusAsync(CancellationToken ct = default);
    Task<bool> AcquireSlotAsync(EnvironmentName environment, CancellationToken ct = default);
    Task ReleaseSlotAsync(EnvironmentName environment, CancellationToken ct = default);
    Task UpdateConcurrencyLimitsAsync(ConcurrencyLimits limits, CancellationToken ct = default);
}
